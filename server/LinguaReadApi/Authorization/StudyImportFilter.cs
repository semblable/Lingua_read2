using LinguaReadApi.Data;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Authorization;

// The pilot runs one API process. Keep expensive imports out of the request
// queue so a second reader can still save progress or review a card.
public sealed class StudyImportSlots
{
    private readonly HashSet<Guid> _active = [];

    internal bool TryEnter(Guid owner)
    {
        lock (_active) return _active.Count < 2 && _active.Add(owner);
    }

    internal void Leave(Guid owner)
    {
        lock (_active) _active.Remove(owner);
    }
}

public sealed class StudyImportFilter(StudyImportSlots slots, AccountThrottles throttles,
    IWebHostEnvironment host, AppDbContext db) : IAsyncResourceFilter
{
    private const long MiB = 1024 * 1024;

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var http = context.HttpContext;
        var session = VerifiedAccountSession.Get(http);
        var route = context.ActionDescriptor.AttributeRouteInfo?.Template?.Trim('/').ToLowerInvariant();
        if (session == null || !(HttpMethods.IsPost(http.Request.Method) || HttpMethods.IsPut(http.Request.Method)) ||
            route is not ("api/books" or "api/books/upload" or "api/books/preview-split" or
                "api/books/preview-split-manual" or "api/books/{id}/re-split" or "api/books/{id}/preview-re-split" or
                "api/texts" or "api/texts/{id}" or "api/words/batch" or "api/words/import/preview" or "api/words/import/commit"))
        {
            await next();
            return;
        }

        // Resource filters run after MVC's legacy upload-size authorization
        // filter, before model binding and multipart buffering.
        var limit = route is "api/books/upload" or "api/books/preview-split" ? 33 * MiB : 10 * MiB;
        if (http.Request.ContentLength > limit)
        {
            context.Result = Failure(413, "File exceeds the study import limit.");
            return;
        }
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
            feature.MaxRequestBodySize = limit;

        var owner = session.User.Id;
        if (!throttles.Admit(http, "study-import", owner.ToString("N"), 240, 60) || !slots.TryEnter(owner))
        {
            context.Result = Failure(429, "Too many imports. Wait for the current import to finish and retry.");
            return;
        }
        try
        {
            var ct = http.RequestAborted;
            var terms = route.StartsWith("api/words/", StringComparison.Ordinal);
            var databaseFull = db.Database.IsNpgsql() && await db.Database.SqlQueryRaw<long>(
                "SELECT pg_database_size(current_database()) AS \"Value\"").SingleAsync(ct) >= 10 * 1024 * MiB;
            var userFull = terms
                ? await db.Words.CountAsync(w => w.UserId == owner, ct) >= 500_000
                : await db.Texts.Where(t => t.UserId == owner).SumAsync(t => (long)t.Content.Length, ct) >= 100_000_000 ||
                  MediaFull(owner);
            if (databaseFull || userFull)
            {
                context.Result = Failure(409, "Study storage limit reached. Contact the host before importing more.");
                return;
            }
            await next();
        }
        finally { slots.Leave(owner); }
    }

    private bool MediaFull(Guid owner)
    {
        var webRoot = !string.IsNullOrEmpty(host.WebRootPath)
            ? host.WebRootPath
            : Path.Combine(host.ContentRootPath, "wwwroot");
        var root = Path.Combine(webRoot, "epub_assets", owner.ToString());
        if (!Directory.Exists(root)) return false;
        long bytes = 0;
        var fileOptions = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        var dirOptions = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            try
            {
                foreach (var file in dir.EnumerateFiles("*", fileOptions))
                {
                    try
                    {
                        if ((bytes += file.Length) >= 512 * MiB) return true;
                    }
                    catch (FileNotFoundException)
                    {
                        // File vanished during concurrent book deletion; skip it.
                    }
                }
                foreach (var sub in dir.EnumerateDirectories("*", dirOptions))
                    pending.Push(sub);
            }
            catch (DirectoryNotFoundException)
            {
                // Directory vanished during concurrent book deletion; skip it.
            }
        }
        return false;
    }

    private static ObjectResult Failure(int status, string message) => new(new { message }) { StatusCode = status };
}
