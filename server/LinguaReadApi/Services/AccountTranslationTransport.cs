namespace LinguaReadApi.Services;

internal static class AccountTranslationTransport
{
    // The existing provider transport rejects redirects and private/reserved destination addresses.
    internal static HttpClient CreateClient(IHttpClientFactory? clientFactory) =>
        (clientFactory ?? throw new InvalidOperationException("The account provider transport is unavailable."))
        .CreateClient("AiProvider");
}
