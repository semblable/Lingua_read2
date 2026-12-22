using System.Net;

namespace LinguaReadApi.Authorization;

internal sealed class AccountRequestBoundary(RequestDelegate next, AccountRuntime runtime)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!runtime.IsNewMode)
        {
            await next(context);
            return;
        }

        var request = context.Request;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return Task.CompletedTask;
        });
        if (request.Headers.ContainsKey("Authorization") &&
            (request.Headers.ContainsKey("Cookie") || request.Headers.Authorization.Count != 1 ||
             !request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)))
        {
            await AccountEndpointGate.Reject(context, StatusCodes.Status401Unauthorized, "bearer_unavailable");
            return;
        }

        var remote = context.Connection.RemoteIpAddress;
        var loopback = remote != null && IsLoopback(remote);
        var safeMethod = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
        // The container readiness probe stays on its private API socket.
        if (IsSocketProbe(context))
        {
            await next(context);
            return;
        }

        var localClient = loopback || runtime.UseTrustedProxy && remote != null &&
            runtime.LoopbackProxyClientNetworks.Any(x => x.Contains(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote));
        var missingProxyOriginals = runtime.UseTrustedProxy &&
            (string.IsNullOrWhiteSpace(request.Headers["X-Original-For"]) ||
             string.IsNullOrWhiteSpace(request.Headers["X-Original-Proto"]));
        var invalidForwarded = !runtime.UseTrustedProxy && runtime.Mode == AccountMode.SharedLocal &&
            !AllLoopbackForwarded(request);
        if ((runtime.Mode == AccountMode.SharedLocal && !localClient) || missingProxyOriginals || invalidForwarded ||
            !MatchesOrigin($"{request.Scheme}://{request.Host.Value}") ||
            (request.Headers.TryGetValue("Origin", out var origin) &&
                (origin.Count != 1 || !MatchesOrigin(origin[0]))) ||
            (request.Headers.TryGetValue("Sec-Fetch-Site", out var fetchSite) &&
                fetchSite != "same-origin" && fetchSite != "none") ||
            (!safeMethod && !HttpMethods.IsOptions(request.Method) &&
                request.Headers["X-Requested-With"] != "XMLHttpRequest"))
        {
            await AccountEndpointGate.Reject(context, StatusCodes.Status403Forbidden, "request_boundary");
            return;
        }
        context.Request.Headers.Remove("X-Original-For");
        context.Request.Headers.Remove("X-Original-Proto");
        await next(context);

        bool MatchesOrigin(string? input) => Uri.TryCreate(input, UriKind.Absolute, out var actual) &&
            actual.Scheme == runtime.PublicOrigin!.Scheme && actual.IdnHost == runtime.PublicOrigin.IdnHost &&
            actual.Port == runtime.PublicOrigin.Port && actual.AbsolutePath == "/" && actual.Query.Length == 0 &&
            actual.Fragment.Length == 0 && actual.UserInfo.Length == 0;
    }

    internal static bool IsLoopback(IPAddress address) =>
        IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);

    internal static bool IsSocketProbe(HttpContext context) =>
        (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) &&
        context.Connection.RemoteIpAddress is { } address && IsLoopback(address) &&
        LocalMode.IsLoopbackHost(context.Request.Host.Host) && !context.Request.Headers.ContainsKey("Origin") &&
        context.Request.Path == "/api/health/ready";

    private static bool AllLoopbackForwarded(HttpRequest request)
    {
        foreach (var forwarded in request.Headers["X-Forwarded-For"])
            foreach (var hop in (forwarded ?? "").Split(','))
                if (!IPAddress.TryParse(hop.Trim(), out var address) || !IsLoopback(address))
                    return false;
        return true;
    }
}

internal sealed class AccountProxyBoundary(RequestDelegate next, AccountRuntime runtime, IConfiguration configuration)
{
    private readonly ForwardedHeadersOptions _proxy = ProxyTrust.CreateOptions(configuration);

    public async Task InvokeAsync(HttpContext context)
    {
        if (!runtime.IsNewMode || !runtime.UseTrustedProxy || AccountRequestBoundary.IsSocketProbe(context))
        {
            await next(context);
            return;
        }

        var peer = context.Connection.RemoteIpAddress;
        var mapped = peer?.IsIPv4MappedToIPv6 == true ? peer.MapToIPv4() : peer;
        if (peer == null || mapped == null || !(_proxy.KnownProxies.Contains(peer) || _proxy.KnownProxies.Contains(mapped) ||
            _proxy.KnownIPNetworks.Any(network => network.Contains(peer) || network.Contains(mapped))) ||
            string.IsNullOrWhiteSpace(context.Request.Headers["X-Forwarded-For"]) ||
            string.IsNullOrWhiteSpace(context.Request.Headers["X-Forwarded-Proto"]))
        {
            context.Response.Headers.CacheControl = "private, no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            await AccountEndpointGate.Reject(context, StatusCodes.Status403Forbidden, "request_boundary");
            return;
        }
        context.Request.Headers.Remove("X-Original-For");
        context.Request.Headers.Remove("X-Original-Proto");
        await next(context);
    }
}
