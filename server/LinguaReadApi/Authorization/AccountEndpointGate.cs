using System.Security.Claims;
using Microsoft.AspNetCore.Routing;

namespace LinguaReadApi.Authorization;

internal enum AccountEndpointAccess
{
    Health, Discovery, ProfilePicker, OnlineProof, SessionChange, ProfileOwner, Study, Operator, AudioMedia, Mpv
}

internal static class AccountRouteInventory
{
    private static readonly Dictionary<(string Method, string Route), AccountEndpointAccess> Allowed = Build();

    public static bool TryGet(string method, RouteEndpoint? endpoint, out AccountEndpointAccess access) =>
        Allowed.TryGetValue((method, (endpoint?.RoutePattern.RawText ?? "").Trim('/').ToLowerInvariant()), out access);

    private static Dictionary<(string, string), AccountEndpointAccess> Build()
    {
        var routes = new Dictionary<(string, string), AccountEndpointAccess>();
        void Add(AccountEndpointAccess access, string method, string prefix, params string[] paths)
        {
            foreach (var path in paths) routes.Add((method, path.Length == 0 ? prefix : $"{prefix}/{path}"), access);
        }

        Add(AccountEndpointAccess.Health, "GET", "api/health", "", "ready");
        Add(AccountEndpointAccess.Health, "HEAD", "api/health", "", "ready");
        Add(AccountEndpointAccess.Discovery, "GET", "api/auth", "status");
        Add(AccountEndpointAccess.ProfilePicker, "GET", "api/auth/profiles", "");
        Add(AccountEndpointAccess.ProfilePicker, "POST", "api/auth/profiles", "", "select");
        Add(AccountEndpointAccess.ProfileOwner, "PATCH", "api/auth/profiles", "me");
        Add(AccountEndpointAccess.OnlineProof, "POST", "api/auth", "login");
        Add(AccountEndpointAccess.OnlineProof, "POST", "api/auth/online", "bootstrap", "enroll", "verify", "resend",
            "forgot-password", "reset-password", "verify-email", "preview");
        Add(AccountEndpointAccess.SessionChange, "POST", "api/auth", "logout", "change-password");
        Add(AccountEndpointAccess.SessionChange, "POST", "api/auth/online", "change-email");
        Add(AccountEndpointAccess.Operator, "GET", "api/accounts", "learners", "invites", "controls");
        Add(AccountEndpointAccess.Operator, "POST", "api/accounts", "invites", "invites/{id:guid}/cancel",
            "invites/{id:guid}/reissue", "learners/{id:guid}/suspend", "learners/{id:guid}/reinstate");
        Add(AccountEndpointAccess.Operator, "PUT", "api/accounts", "controls", "shared-deepl");
        Add(AccountEndpointAccess.Study, "GET", "api/accounts", "shared-deepl");
        Add(AccountEndpointAccess.Operator, "POST", "api/languages", "");
        Add(AccountEndpointAccess.Operator, "PUT", "api/languages", "{id}");
        Add(AccountEndpointAccess.Operator, "DELETE", "api/languages", "{id}");

        var study = AccountEndpointAccess.Study;
        Add(study, "GET", "api/languages", "", "{id}");
        Add(study, "GET", "api/segmentation", "jieba-v1/dictionary", "thai-dict-v1/dictionary");
        Add(study, "GET", "api/books", "", "{id}", "{id}/next-lesson");
        Add(study, "POST", "api/books", "", "upload", "preview-split", "preview-split-manual",
            "{id}/preview-re-split", "{id}/re-split");
        Add(study, "PUT", "api/books", "{id}", "{id}/lastread", "{id}/complete-lesson", "{id}/finish",
            "{id}/undo-finish", "{id}/reread");
        Add(study, "DELETE", "api/books", "{id}");
        Add(study, "GET", "api/texts", "", "{id}", "{id}/reader-vocabulary", "{id}/word-linking-status", "recent");
        Add(study, "POST", "api/texts", "");
        Add(study, "PUT", "api/texts", "{id}", "{textid}/complete");
        Add(study, "DELETE", "api/texts", "{id}");
        Add(study, "GET", "api/folders", "", "library", "search");
        Add(study, "POST", "api/folders", "");
        Add(study, "PUT", "api/folders", "{id}", "move-items", "reorder");
        Add(study, "DELETE", "api/folders", "{id}", "delete-items");
        Add(study, "GET", "api/words", "{id}", "language/{languageid}", "language/{languageid}/paginated", "export");
        Add(study, "POST", "api/words", "", "batch", "import/preview", "import/commit");
        Add(study, "PUT", "api/words", "{id}");
        Add(study, "DELETE", "api/words", "{id}");
        Add(study, "GET", "api/bookmarks", "{textid:int}");
        Add(study, "PUT", "api/bookmarks", "{textid:int}/{sentenceindex:int}");
        Add(study, "GET", "api/lesson-study", "{textid}");
        Add(study, "PUT", "api/lesson-study", "{textid}/count");
        Add(study, "GET", "api/activity", "sentenceprogress/{textid}", "reading");
        Add(study, "POST", "api/activity", "logmanual", "logsentenceread");
        Add(study, "GET", "api/users", "statistics", "reading-activity", "known-words-activity", "dashboard");
        Add(study, "GET", "api/goals", "", "{id}", "suggestions");
        Add(study, "POST", "api/goals", "", "{id}/archive", "{id}/restore");
        Add(study, "PUT", "api/goals", "{id}");
        Add(study, "DELETE", "api/goals", "{id}");
        Add(study, "GET", "api/srs", "due", "last-review", "phrases/{wordid}", "forecast", "stats", "suspended",
            "heatmap", "stats/detailed", "cards/{cardid}/info", "words/{wordid}/card-info", "analytics", "decks",
            "decks/{languageid}/settings", "decks/{languageid}/cards", "decks/{languageid}/terms",
            "cards/{cardid}/examples");
        Add(study, "POST", "api/srs", "review", "mine", "undo", "suspend/{cardid}", "unsuspend/{cardid}",
            "bury/{cardid}", "reading-credit/{wordid}", "stats/simulate", "decks/{languageid}/cards",
            "decks/{languageid}/practice");
        Add(study, "PUT", "api/srs", "cards/{cardid}/content", "decks/{languageid}/settings");
        Add(study, "DELETE", "api/srs", "phrases/{phraseid}");
        Add(study, "GET", "api/usersettings", "");
        Add(study, "PUT", "api/usersettings", "");
        Add(study, "POST", "api/internal/upload", "session");
        Add(study, "DELETE", "api/srs", "decks/{languageid}/named/{deckid}",
            "decks/{languageid}/searches/{searchid}");
        Add(study, "GET", "api/srs", "decks/{languageid}/export", "decks/{languageid}/named",
            "decks/{languageid}/searches", "stories");
        Add(study, "PATCH", "api/srs", "cards/{cardid}");
        Add(study, "POST", "api/languages", "{id}/reset-content");
        Add(study, "POST", "api/srs", "cards/{cardid}/preview", "cards/{cardid}/schedule",
            "decks/{languageid}/cards/bulk", "decks/{languageid}/cards/bulk/{operationid}/undo",
            "decks/{languageid}/import", "decks/{languageid}/import/preview", "decks/{languageid}/named",
            "decks/{languageid}/searches");
        Add(study, "POST", "api/users", "reset-statistics");
        Add(study, "PUT", "api/srs", "decks/{languageid}/named/{deckid}", "decks/{languageid}/searches/{searchid}");
        Add(study, "GET", "api/activity", "audiobookprogress/{bookid}", "audiolessonprogress/{textid}", "listening");
        Add(study, "GET", "api/texts", "{id}/srt");
        Add(study, "GET", "api/users", "listening-activity");
        Add(study, "GET", "api/usersettings", "audio-storage-size");
        Add(study, "POST", "api/activity", "loglistening");
        Add(study, "POST", "api/books", "{bookid}/audiobook");
        Add(study, "POST", "api/internal", "upload/audio");
        Add(study, "POST", "api/lesson-study", "{textid}/listen");
        Add(study, "POST", "api/texts", "audio", "audio/batch");
        Add(study, "PUT", "api/activity", "audiobookprogress", "audiolessonprogress");
        Add(study, "PUT", "api/usersettings", "audiobook-progress");
        Add(AccountEndpointAccess.AudioMedia, "GET", "api/media", "audio-lessons/{textid:int}",
            "audiobooks/{bookid:int}/{trackid:int}");
        Add(AccountEndpointAccess.AudioMedia, "HEAD", "api/media", "audio-lessons/{textid:int}",
            "audiobooks/{bookid:int}/{trackid:int}");
        Add(study, "POST", "api/auth", "mpv-token", "mpv-token/revoke");
        Add(AccountEndpointAccess.Mpv, "GET", "api/mpv", "languages");
        Add(AccountEndpointAccess.Mpv, "POST", "api/mpv", "auto-translate", "lookup", "session");
        Add(study, "GET", "api/aiproviders", "", "prompt-defaults", "{provider}/models");
        Add(study, "GET", "api/translation", "define", "languages");
        Add(study, "POST", "api/aiproviders", "{provider}/test");
        Add(study, "POST", "api/sentencetranslation", "", "explain", "full-text", "selection");
        Add(study, "POST", "api/srs", "cards/{cardid}/examples/generate", "cards/{cardid}/translations/generate",
            "story-generate");
        Add(study, "POST", "api/storygeneration", "");
        Add(study, "POST", "api/summarization", "");
        Add(study, "POST", "api/translation", "", "batch");
        Add(study, "DELETE", "api/hardcover", "link/{bookid:int}");
        Add(study, "DELETE", "api/newsfeeds", "{id}");
        Add(study, "GET", "api/hardcover", "status");
        Add(study, "GET", "api/newsfeeds", "", "{id}/entries");
        Add(study, "POST", "api/hardcover", "import-metadata/{bookid:int}", "match/{bookid:int}", "sync-all",
            "sync-progress/{bookid:int}");
        Add(study, "POST", "api/newsfeeds", "", "{id}/fetch", "{id}/import");
        Add(study, "POST", "api/usersettings", "discord/report");
        Add(study, "PUT", "api/newsfeeds", "{id}");
        Add(study, "POST", "api/internal/upload", "personal-backup");
        Add(study, "GET", "api/personal-backup", "");
        Add(study, "POST", "api/personal-backup", "preview", "restore");
        // LEGACY-BACKUP-IMPORT
        Add(study, "POST", "api/legacy-backup-import", "preview", "commit");
        Add(study, "GET", "api/legacy-backup-import", "jobs/{jobid:guid}");
        return routes;
    }
}

public sealed class AccountEndpointGate(RequestDelegate next, AccountRuntime runtime)
{
    public async Task InvokeAsync(HttpContext context, AccountSessions sessions)
    {
        if (!runtime.IsNewMode)
        {
            await next(context);
            return;
        }

        var request = context.Request;
        var endpoint = context.GetEndpoint() as RouteEndpoint;
        var media = (request.Path.StartsWithSegments("/epub_assets") || request.Path.StartsWithSegments("/hardcover-covers")) &&
            (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method));
        if (media && endpoint == null)
        {
            var verifiedMedia = VerifiedAccountSession.Get(context);
            if (verifiedMedia != null &&
                request.Headers[AccountSessions.ProtocolHeader] != AccountSessions.ProtocolVersion)
            {
                await Reject(context, StatusCodes.Status409Conflict, "obsolete_client");
                return;
            }
            if (await CheckSessionAsync(context, verified: verifiedMedia))
                await next(context);
            return;
        }

        if (!AccountRouteInventory.TryGet(request.Method, endpoint, out var access))
        {
            if (endpoint != null || request.Path.StartsWithSegments("/api") ||
                request.Path.StartsWithSegments("/audio_lessons") || request.Path.StartsWithSegments("/audiobooks") ||
                request.Path.StartsWithSegments("/hardcover-covers"))
                await Reject(context, StatusCodes.Status403Forbidden, "capability_unavailable");
            else
                context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // The companion sends an installation-bound token instead of browser state.
        // Match the exact routed action before allowing the legacy script protocol.
        if (request.Headers.ContainsKey("Authorization") || access == AccountEndpointAccess.Mpv)
        {
            if (!AccountMpv.Allows(request.Method, endpoint) || !context.User.HasClaim("scope", "mpv"))
                await Reject(context, StatusCodes.Status401Unauthorized, "mpv_token_required");
            else
                await next(context);
            return;
        }
        // Native media requests cannot send custom headers. The context binds the
        // URL to one live session. It cannot authenticate a request by itself.
        if (access == AccountEndpointAccess.AudioMedia)
        {
            var owner = VerifiedAccountSession.Get(context);
            if (owner == null)
                await Reject(context, StatusCodes.Status401Unauthorized, "session_required");
            else if (!request.Query.TryGetValue("protocol", out var protocol) || protocol.Count != 1 ||
                     protocol[0] != AccountSessions.ProtocolVersion)
                await Reject(context, StatusCodes.Status409Conflict, "obsolete_client");
            else if (!request.Query.TryGetValue("context", out var id) || id.Count != 1 ||
                     !Guid.TryParseExact(id[0], "D", out var value) || value != owner.Session.Context)
                await Reject(context, StatusCodes.Status409Conflict, "stale_context");
            else
                await next(context);
            return;
        }
        if (access == AccountEndpointAccess.Health)
        {
            await next(context);
            return;
        }
        if (request.Headers[AccountSessions.ProtocolHeader] != AccountSessions.ProtocolVersion)
        {
            await Reject(context, StatusCodes.Status409Conflict, "obsolete_client");
            return;
        }
        if ((access is AccountEndpointAccess.ProfilePicker or AccountEndpointAccess.ProfileOwner &&
                runtime.Mode != AccountMode.SharedLocal) ||
            (access is AccountEndpointAccess.OnlineProof or AccountEndpointAccess.Operator &&
                runtime.Mode != AccountMode.Online) ||
            (request.Path.StartsWithSegments("/api/auth/online") && runtime.Mode != AccountMode.Online))
        {
            await Reject(context, StatusCodes.Status403Forbidden, "capability_unavailable");
            return;
        }

        var verified = VerifiedAccountSession.Get(context);
        if (access is AccountEndpointAccess.Study or AccountEndpointAccess.Operator or
            AccountEndpointAccess.ProfileOwner or AccountEndpointAccess.SessionChange)
        {
            if (!await CheckSessionAsync(context, verified)) return;
            if (access == AccountEndpointAccess.Operator && !verified!.IsOperator)
            {
                await Reject(context, StatusCodes.Status403Forbidden, "capability_unavailable");
                return;
            }
            // LEGACY-BACKUP-IMPORT
            if (request.Path.StartsWithSegments("/api/legacy-backup-import") && !runtime.LegacyBackupImportEnabled)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            if (access is AccountEndpointAccess.Study or AccountEndpointAccess.Operator or AccountEndpointAccess.ProfileOwner &&
                request.Headers[AccountSessions.ActivityHeader] == "1" &&
                !request.Path.StartsWithSegments("/api/internal") &&
                !await sessions.TouchAsync(verified!, context.RequestAborted))
            {
                await Reject(context, StatusCodes.Status401Unauthorized, "session_required");
                return;
            }
        }
        await next(context);
    }

    internal static async Task<bool> CheckSessionAsync(HttpContext context, VerifiedAccountSession? verified)
    {
        if (verified == null)
        {
            await Reject(context, StatusCodes.Status401Unauthorized, "session_required");
            return false;
        }
        if (!Matches(context, verified))
        {
            await Reject(context, StatusCodes.Status409Conflict, "stale_context");
            return false;
        }
        return true;
    }

    internal static bool Matches(HttpContext context, VerifiedAccountSession verified) =>
        context.Request.Headers.TryGetValue(AccountSessions.ContextHeader, out var supplied) && supplied.Count == 1 &&
        Guid.TryParseExact(supplied[0], "D", out var contextId) && contextId == verified.Session.Context;

    internal static Task Reject(HttpContext context, int status, string code)
    {
        if (status == StatusCodes.Status409Conflict && context.Request.Path.StartsWithSegments("/api/internal/upload"))
            status = StatusCodes.Status403Forbidden;
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new { code }, cancellationToken: context.RequestAborted);
    }
}
