using LinguaReadApi.Controllers;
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
    IWebHostEnvironment host, AppDbContext db) : IAsyncResourceFilter, IAsyncActionFilter
{
    private const long MiB = 1024 * 1024;
    private static bool IsAudioImportRoute(string? route) =>
        route is "api/books/{bookid}/audiobook" or "api/texts/audio" or "api/texts/audio/batch";

    private static bool IsStudyImportRoute(HttpContext http, string? route) =>
        (HttpMethods.IsPost(http.Request.Method) || HttpMethods.IsPut(http.Request.Method)) &&
        (IsAudioImportRoute(route) || route is ("api/books" or "api/books/upload" or "api/books/preview-split" or
            "api/books/preview-split-manual" or "api/books/{id}/re-split" or "api/books/{id}/preview-re-split" or
            "api/texts" or "api/texts/{id}" or "api/words/batch" or "api/words/import/preview" or "api/words/import/commit" or
            "api/srs/decks/{languageid}/import" or "api/srs/decks/{languageid}/import/preview"));

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var http = context.HttpContext;
        var session = VerifiedAccountSession.Get(http);
        var route = context.ActionDescriptor.AttributeRouteInfo?.Template?.Trim('/').ToLowerInvariant();
        if (session == null || !IsStudyImportRoute(http, route))
        {
            await next();
            return;
        }

        // Resource filters run after MVC's legacy upload-size authorization
        // filter, before model binding and multipart buffering.
        var audioImport = IsAudioImportRoute(route);
        var limit = audioImport ? AudioImportLimits.RequestBytes
            : route is "api/books/upload" or "api/books/preview-split" ? 33 * MiB : 10 * MiB;
        if (http.Request.ContentLength > limit)
        {
            context.Result = Failure(413, "File exceeds the study import limit.");
            return;
        }
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
            feature.MaxRequestBodySize = limit;
        if (audioImport)
        {
            http.Features.Set<IFormFeature>(new FormFeature(http.Request, new FormOptions
            {
                MultipartBodyLengthLimit = limit,
                ValueLengthLimit = 64 * 1024
            }));
        }

        var owner = session.User.Id;
        // Acquire the global concurrency slot before model binding/buffering and before
        // throttle accounting so invalid payloads cannot bypass limits and slot contention
        // never burns throttle budget.
        if (!slots.TryEnter(owner))
        {
            context.Result = Failure(429, "Too many imports. Wait for the current import to finish and retry.");
            return;
        }
        try
        {
            if (!throttles.Admit(http, "study-import", owner.ToString("N"), 240, 60))
            {
                context.Result = Failure(429, "Too many imports. Wait for the current import to finish and retry.");
                return;
            }

            var ct = http.RequestAborted;
            if (route == "api/books/{bookid}/audiobook" &&
                (!int.TryParse(http.Request.RouteValues["bookId"]?.ToString(), out var bookId) ||
                 !await db.Books.AnyAsync(book => book.BookId == bookId && book.UserId == owner, ct)))
            {
                context.Result = new NotFoundResult();
                return;
            }
            var terms = route!.StartsWith("api/words/", StringComparison.Ordinal) ||
                route.StartsWith("api/srs/decks/", StringComparison.Ordinal);
            var isTextPut = route == "api/texts/{id}" && HttpMethods.IsPut(http.Request.Method);
            var databaseFull = db.Database.IsNpgsql() && await db.Database.SqlQueryRaw<long>(
                "SELECT pg_database_size(current_database()) AS \"Value\"").SingleAsync(ct) >= 10 * 1024 * MiB;
            var userFull = audioImport
                ? (route != "api/books/{bookid}/audiobook" && await db.Texts.Where(t => t.UserId == owner)
                    .SumAsync(t => (long)t.Content.Length, ct) >= 100_000_000)
                : terms
                ? await db.Words.CountAsync(w => w.UserId == owner, ct) >= 500_000
                : (!isTextPut && await db.Texts.Where(t => t.UserId == owner).SumAsync(t => (long)t.Content.Length, ct) >= 100_000_000) ||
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

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        var session = VerifiedAccountSession.Get(http);
        var route = context.ActionDescriptor.AttributeRouteInfo?.Template?.Trim('/').ToLowerInvariant();
        if (session == null || route != "api/texts/{id}" || !HttpMethods.IsPut(http.Request.Method))
        {
            await next();
            return;
        }

        // Defer only the 100M text-character quota check for PUT /api/texts/{id} so
        // shrinking or same-length edits remain possible while at the quota ceiling.
        var owner = session.User.Id;
        var ct = http.RequestAborted;
        var skipTextQuota = false;
        if (context.ActionArguments.TryGetValue("id", out var rawId) && rawId is int textId &&
            context.ActionArguments.Values.OfType<UpdateTextDto>().FirstOrDefault() is { Content: { } nextContent })
        {
            var existingLength = await db.Texts.AsNoTracking()
                .Where(t => t.TextId == textId && t.UserId == owner)
                .Select(t => (int?)t.Content.Length)
                .SingleOrDefaultAsync(ct);
            if (existingLength.HasValue && nextContent.Length <= existingLength.Value)
                skipTextQuota = true;
        }
        if (!skipTextQuota && await db.Texts.Where(t => t.UserId == owner).SumAsync(t => (long)t.Content.Length, ct) >= 100_000_000)
        {
            context.Result = Failure(409, "Study storage limit reached. Contact the host before importing more.");
            return;
        }
        await next();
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

public static class AudioImportLimits
{
    public const long RequestBytes = 2L * 1024 * 1024 * 1024;
    internal const int FileCount = 256;
    internal const long SubtitleBytes = 4L * 1024 * 1024;
    internal const long TotalSubtitleBytes = 16L * 1024 * 1024;
}
