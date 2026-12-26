using System.Security.Claims;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Utilities;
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
    IWebHostEnvironment host, AppDbContext db, IConfiguration configuration) : IAsyncResourceFilter, IAsyncActionFilter
{
    private const long MiB = 1024 * 1024;
    private static bool IsAudioImportRoute(string? route) =>
        route is "api/books/{bookid}/audiobook" or "api/texts/audio" or "api/texts/audio/batch";

    private static bool IsMpvSessionImport(HttpContext http, string? route) =>
        HttpMethods.IsPost(http.Request.Method) && route == "api/mpv/session";

    private static bool IsStudyImportRoute(HttpContext http, string? route) =>
        IsMpvSessionImport(http, route) ||
        (HttpMethods.IsGet(http.Request.Method) && route == "api/newsfeeds/{id}/entries") ||
        (HttpMethods.IsPost(http.Request.Method) || HttpMethods.IsPut(http.Request.Method)) &&
        (IsAudioImportRoute(route) || route is ("api/books" or "api/books/upload" or "api/books/preview-split" or
            "api/books/preview-split-manual" or "api/books/{id}/re-split" or "api/books/{id}/preview-re-split" or
            "api/texts" or "api/texts/{id}" or "api/words/batch" or "api/words/import/preview" or "api/words/import/commit" or
            "api/srs/decks/{languageid}/import" or "api/srs/decks/{languageid}/import/preview" or
            "api/newsfeeds" or "api/newsfeeds/{id}/fetch" or "api/newsfeeds/{id}/import"));

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var http = context.HttpContext;
        var route = context.ActionDescriptor.AttributeRouteInfo?.Template?.Trim('/').ToLowerInvariant();
        var mpvSession = IsMpvSessionImport(http, route);
        var accountId = VerifiedAccountSession.Get(http)?.User.Id;
        if (mpvSession && AccountMpv.IsDevice(http.User) &&
            Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var deviceOwner))
            accountId = deviceOwner;

        if (accountId is not Guid owner || !IsStudyImportRoute(http, route))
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
            var databaseFull = await StudyStorageQuotas.DatabaseFullAsync(db, ct);
            var userFull = audioImport
                ? (route != "api/books/{bookid}/audiobook" && await StudyStorageQuotas.TextQuotaExceededAsync(db, owner, 0, ct))
                : terms
                ? await StudyStorageQuotas.WordQuotaExceededAsync(db, owner, ct)
                : (!isTextPut && await StudyStorageQuotas.TextQuotaExceededAsync(db, owner, 0, ct)) ||
                  (!mpvSession && StudyStorageQuotas.MediaQuotaExceeded(host, owner));
            if (databaseFull || userFull ||
                (mpvSession && await StudyStorageQuotas.WordQuotaExceededAsync(db, owner, ct)))
            {
                context.Result = Failure(409, "Study storage limit reached. Contact the host before importing more.");
                return;
            }
            if (audioImport)
            {
                var quotaGiB = configuration.GetValue("AccountMedia:QuotaGiB", 16);
                if (quotaGiB < 1)
                    throw new InvalidOperationException("AccountMedia:QuotaGiB must be a positive whole number.");
                var quota = quotaGiB * 1024L * MiB;
                var remaining = quota - await AudioStorageBytesAsync(owner, quota, ct);
                if (remaining <= 0 || http.Request.ContentLength > remaining)
                {
                    context.Result = Failure(409, "Audio storage limit reached. Free space in your library before importing more.");
                    return;
                }
                limit = Math.Min(limit, remaining);
                http.Features.Set<IFormFeature>(new FormFeature(http.Request, new FormOptions
                {
                    MultipartBodyLengthLimit = limit,
                    ValueLengthLimit = 64 * 1024
                }));
            }
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
                feature.MaxRequestBodySize = limit;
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
        if (!skipTextQuota && await StudyStorageQuotas.TextQuotaExceededAsync(db, owner, 0, ct))
        {
            context.Result = Failure(409, "Study storage limit reached. Contact the host before importing more.");
            return;
        }
        await next();
    }

    private async Task<long> AudioStorageBytesAsync(Guid owner, long quota, CancellationToken cancellationToken)
    {
        var bookIds = await db.Books.AsNoTracking().Where(book => book.UserId == owner)
            .Select(book => book.BookId).ToListAsync(cancellationToken);
        var root = BookAssetStorage.ResolveWebRoot(environment: host);
        var lessonRoot = Path.Combine(root, "audio_lessons");
        var bookRoot = Path.Combine(root, "audiobooks");
        var directories = new List<DirectoryInfo>();
        if (IsLocalDirectory(new DirectoryInfo(lessonRoot)))
            directories.Add(new DirectoryInfo(Path.Combine(lessonRoot, owner.ToString("D"))));
        if (IsLocalDirectory(new DirectoryInfo(bookRoot)))
            directories.AddRange(bookIds.Select(id => new DirectoryInfo(Path.Combine(bookRoot,
                id.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        long bytes = 0;
        foreach (var directory in directories.Where(IsLocalDirectory))
        {
            try
            {
                foreach (var file in directory.EnumerateFiles("*", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        bytes += file.Length;
                        if (bytes >= quota) return bytes;
                    }
                    catch (FileNotFoundException) { }
                }
            }
            catch (DirectoryNotFoundException) { }
        }
        return bytes;

        static bool IsLocalDirectory(DirectoryInfo directory) =>
            directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) == 0;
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

internal static class StudyStorageQuotas
{
    private const long MiB = 1024 * 1024;
    internal const long DatabaseMaxBytes = 10L * 1024 * MiB;
    internal const long AccountTextMaxChars = 100_000_000;
    internal const int AccountWordMaxCount = 500_000;
    internal const long AccountMediaMaxBytes = 512L * MiB;

    internal static async Task<bool> DatabaseFullAsync(AppDbContext db, CancellationToken ct) =>
        db.Database.IsNpgsql() && await db.Database.SqlQueryRaw<long>(
            "SELECT pg_database_size(current_database()) AS \"Value\"").SingleAsync(ct) >= DatabaseMaxBytes;

    internal static Task<long> AccountTextLengthAsync(AppDbContext db, Guid owner, CancellationToken ct) =>
        db.Texts.Where(t => t.UserId == owner).SumAsync(t => (long)t.Content.Length, ct);

    internal static async Task<bool> TextQuotaExceededAsync(AppDbContext db, Guid owner, long additionalChars, CancellationToken ct) =>
        await AccountTextLengthAsync(db, owner, ct) + additionalChars >= AccountTextMaxChars;

    internal static async Task<bool> WordQuotaExceededAsync(AppDbContext db, Guid owner, CancellationToken ct) =>
        await db.Words.CountAsync(w => w.UserId == owner, ct) >= AccountWordMaxCount;

    internal static bool MediaQuotaExceeded(IWebHostEnvironment? host, Guid owner, long additionalBytes = 0) =>
        host != null && MediaQuotaExceeded(
            !string.IsNullOrEmpty(host.WebRootPath) ? host.WebRootPath : Path.Combine(host.ContentRootPath, "wwwroot"),
            owner,
            additionalBytes);

    internal static bool MediaQuotaExceeded(string webRoot, Guid owner, long additionalBytes = 0)
    {
        var root = Path.Combine(webRoot, "epub_assets", owner.ToString());
        if (!Directory.Exists(root)) return additionalBytes >= AccountMediaMaxBytes;
        long bytes = additionalBytes;
        if (bytes >= AccountMediaMaxBytes) return true;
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
                        if ((bytes += file.Length) >= AccountMediaMaxBytes) return true;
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
}
