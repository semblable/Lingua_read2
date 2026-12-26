using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Services.Ai
{
    /// <summary>
    /// Everything a request to one of the user's catalog providers needs: where to send it, the key,
    /// the model per task, and the user's settings (prompts, reasoning). Only built through
    /// <see cref="TryCreate"/>, so it is always usable.
    /// </summary>
    public sealed class AiProviderConnection
    {
        private AiProviderConnection(AiProviderDefinition definition, UserAiProvider config, UserSettings settings, string baseUrl, bool accountScoped)
        {
            Definition = definition;
            Config = config;
            Settings = settings;
            BaseUrl = baseUrl;
            AccountScoped = accountScoped;
        }

        public AiProviderDefinition Definition { get; }
        public UserAiProvider Config { get; }
        public UserSettings Settings { get; }
        public string BaseUrl { get; }
        public bool AccountScoped { get; }

        public string? ApiKey => string.IsNullOrWhiteSpace(Config.ApiKey) ? null : Config.ApiKey.Trim();
        public string ChatCompletionsUrl => BaseUrl + "/chat/completions";
        public string ModelsUrl => BaseUrl + "/models";

        public string ModelFor(AiTask task) => AiTaskConfig.ResolveModel(Config, Definition, task)!;

        /// <summary>
        /// Builds a connection when the provider has what a request needs (a key, a model and, for
        /// the custom provider, a base URL). Otherwise returns null with a message saying what is missing.
        /// </summary>
        /// <param name="requireModel">False for requests that need no model, such as listing the models.</param>
        public static AiProviderConnection? TryCreate(
            AiProviderDefinition definition,
            UserAiProvider? config,
            UserSettings settings,
            out string? problem,
            bool requireModel = true,
            bool accountScoped = false,
            bool isOperator = false)
        {
            if (accountScoped && !AiProviderCatalog.IsAccountProvider(definition, isOperator))
            {
                problem = "Choose a supported AI provider in Settings";
                return null;
            }

            config ??= new UserAiProvider { UserId = settings.UserId, Provider = definition.Id };

            if (!definition.ApiKeyOptional && string.IsNullOrWhiteSpace(config.ApiKey))
            {
                problem = $"{definition.DisplayName} API key not configured";
                return null;
            }

            var baseUrl = definition.BaseUrl ?? config.BaseUrl;
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                problem = $"{definition.DisplayName}: base URL not configured";
                return null;
            }

            if (requireModel && Enum.GetValues<AiTask>().Any(task => string.IsNullOrWhiteSpace(AiTaskConfig.ResolveModel(config, definition, task))))
            {
                problem = $"{definition.DisplayName}: no model selected";
                return null;
            }

            problem = null;
            return new AiProviderConnection(definition, config, settings, baseUrl.TrimEnd('/'), accountScoped);
        }
    }

    public static class AiProviderResolver
    {
        /// <summary>
        /// Resolves the user's selected AI provider from their saved settings.
        /// </summary>
        public static async Task<AiProviderConnection> ResolveActiveAsync(AppDbContext context, Guid userId, CancellationToken ct = default, bool accountScoped = false)
        {
            var settings = await context.UserSettings.FirstOrDefaultAsync(s => s.UserId == userId, ct)
                ?? new UserSettings { UserId = userId };
            var definition = AiProviderCatalog.Find(AiProviderCatalog.NormalizeSelection(settings.AiProvider))
                ?? throw new TranslationProviderNotConfiguredException("AI", "Choose an AI provider in Settings → AI Provider.");

            var config = await FindConfigAsync(context, userId, definition.Id, ct);
            // The resolver is also used outside browser controllers (for example
            // by the mpv companion). Never infer this privilege from the request.
            var isOperator = accountScoped && definition.RequiresBaseUrl &&
                await context.AccountAccess.AsNoTracking().AnyAsync(a => a.UserId == userId &&
                    a.Mode == Authorization.AccountMode.Online && a.Enabled && a.Role == AccountAccess.Operator, ct);
            return AiProviderConnection.TryCreate(definition, config, settings, out var problem,
                accountScoped: accountScoped, isOperator: isOperator)
                ?? throw new TranslationProviderNotConfiguredException(definition.DisplayName,
                    $"{problem}. Update your settings under Settings → AI Provider.");
        }

        public static Task<UserAiProvider?> FindConfigAsync(AppDbContext context, Guid userId, string providerId, CancellationToken ct = default) =>
            context.UserAiProviders.FirstOrDefaultAsync(p => p.UserId == userId && p.Provider == providerId, ct);
    }
}
