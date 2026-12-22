using System.Text.Json;

namespace LinguaReadApi.Controllers;

internal static class StudySettingsFields
{
    // Both projections use this list so a legacy addition needs an explicit
    // review before the profile API can expose or accept it.
    private static readonly string[] Names =
    [
        nameof(UpdateUserSettingsDto.Theme), nameof(UpdateUserSettingsDto.TextSize), nameof(UpdateUserSettingsDto.TextFont),
        nameof(UpdateUserSettingsDto.ReadingUiMode), nameof(UpdateUserSettingsDto.ReaderContentWidth),
        nameof(UpdateUserSettingsDto.ReadingDensity), nameof(UpdateUserSettingsDto.LineSpacing),
        nameof(UpdateUserSettingsDto.ParagraphSpacing), nameof(UpdateUserSettingsDto.ShowWordInfoPanel),
        nameof(UpdateUserSettingsDto.TooltipOnlyForSavedWords), nameof(UpdateUserSettingsDto.ReaderParagraphIndent),
        nameof(UpdateUserSettingsDto.ReaderTextAlignment), nameof(UpdateUserSettingsDto.LeftPanelWidth),
        nameof(UpdateUserSettingsDto.HighlightKnownWords), nameof(UpdateUserSettingsDto.ReaderCharacterShortcutsEnabled),
        nameof(UpdateUserSettingsDto.ReaderStatusMarkersEnabled), nameof(UpdateUserSettingsDto.SentenceMode),
        nameof(UpdateUserSettingsDto.SentenceAudioRepeats), nameof(UpdateUserSettingsDto.SentenceTtsEnabled),
        nameof(UpdateUserSettingsDto.SentenceTtsRate), nameof(UpdateUserSettingsDto.PauseOnWordClick),
        nameof(UpdateUserSettingsDto.DefaultLanguageId), nameof(UpdateUserSettingsDto.TranslationTargetLanguageCode),
        nameof(UpdateUserSettingsDto.AutoAdvanceToNextLesson), nameof(UpdateUserSettingsDto.AutoMoveFinishedLessons),
        nameof(UpdateUserSettingsDto.AutoAdvanceAudiobookTracks),
        nameof(UpdateUserSettingsDto.WordTranslationProvider), nameof(UpdateUserSettingsDto.WiktionaryRichDisplay),
        nameof(UpdateUserSettingsDto.AutoTranslateWords), nameof(UpdateUserSettingsDto.AutoTranslateOnOpen),
        nameof(UpdateUserSettingsDto.AutoTranslateWordStatus), nameof(UpdateUserSettingsDto.AiProvider),
        nameof(UpdateUserSettingsDto.AiProviders), nameof(UpdateUserSettingsDto.OpenRouterReasoningEnabled),
        nameof(UpdateUserSettingsDto.OpenRouterReasoningEffort), nameof(UpdateUserSettingsDto.OpenRouterStoryReasoningEnabled),
        nameof(UpdateUserSettingsDto.OpenRouterStoryReasoningEffort), nameof(UpdateUserSettingsDto.CustomTranslationPrompt),
        nameof(UpdateUserSettingsDto.CustomExplanationPrompt), nameof(UpdateUserSettingsDto.CustomStoryPrompt),
        nameof(UpdateUserSettingsDto.CustomSummarizationPrompt), nameof(UpdateUserSettingsDto.AzureTranslatorRegion),
        nameof(UpdateUserSettingsDto.DiscordWeeklyReportEnabled), nameof(UpdateUserSettingsDto.DiscordWeeklyReportDayOfWeek),
        nameof(UpdateUserSettingsDto.DiscordWeeklyReportHourLocal), nameof(UpdateUserSettingsDto.DiscordTimezoneOffsetMinutes),
        nameof(UpdateUserSettingsDto.HardcoverSyncEnabled), nameof(UpdateUserSettingsDto.NewsImportEnabled),
        nameof(UpdateUserSettingsDto.NewsArticlesPerFeedPerDay), nameof(UpdateUserSettingsDto.NewsDeleteUnreadAfterDays),
        nameof(UpdateUserSettingsDto.ShowProgressStats), nameof(UpdateUserSettingsDto.ShowDesktopLessonControls),
        nameof(UpdateUserSettingsDto.SrsMaxNewCards), nameof(UpdateUserSettingsDto.SrsMaxReviews),
        nameof(UpdateUserSettingsDto.SrsReviewOrder), nameof(UpdateUserSettingsDto.SrsNewCardOrder),
        nameof(UpdateUserSettingsDto.SrsNewCardsIgnoreReviewLimit), nameof(UpdateUserSettingsDto.SrsLearningStepMinutes),
        nameof(UpdateUserSettingsDto.SrsMaxIntervalDays), nameof(UpdateUserSettingsDto.SrsLapseMinimumIntervalDays),
        nameof(UpdateUserSettingsDto.SrsCardType), nameof(UpdateUserSettingsDto.SrsAutoCaptureExampleSentence),
        nameof(UpdateUserSettingsDto.SrsExampleSentenceDisplay), nameof(UpdateUserSettingsDto.SrsRelearningStepMinutes),
        nameof(UpdateUserSettingsDto.SrsDesiredRetention), nameof(UpdateUserSettingsDto.SrsDayStartHour),
        nameof(UpdateUserSettingsDto.SrsFsrsWeights), nameof(UpdateUserSettingsDto.SrsAutoCreateCards),
        nameof(UpdateUserSettingsDto.SrsStatusSyncMode), nameof(UpdateUserSettingsDto.SrsStatusLevel3Days),
        nameof(UpdateUserSettingsDto.SrsStatusLevel4Days), nameof(UpdateUserSettingsDto.SrsAutoKnownDays),
        nameof(UpdateUserSettingsDto.SrsKnownCardAction), nameof(UpdateUserSettingsDto.SrsLeechThreshold),
        nameof(UpdateUserSettingsDto.SrsLeechAction)
    ];

    private static readonly string[] WriteOnlyNames =
    [
        nameof(UpdateUserSettingsDto.DeepLApiKey), nameof(UpdateUserSettingsDto.AzureTranslatorKey),
        nameof(UpdateUserSettingsDto.GoogleTranslateApiKey), nameof(UpdateUserSettingsDto.WiktionaryAccessToken),
        nameof(UpdateUserSettingsDto.AiApiKeys), nameof(UpdateUserSettingsDto.HardcoverApiToken),
        nameof(UpdateUserSettingsDto.ClearHardcoverApiToken), nameof(UpdateUserSettingsDto.DiscordWebhookUrl)
    ];

    private static readonly string[] ReadOnlyNames =
    [
        nameof(UserSettingsDto.HasDeepLApiKey), nameof(UserSettingsDto.HasAzureTranslatorKey),
        nameof(UserSettingsDto.HasGoogleTranslateApiKey), nameof(UserSettingsDto.HasWiktionaryAccessToken),
        nameof(UserSettingsDto.AiProvidersWithApiKey), nameof(UserSettingsDto.DiscordReportsAvailable),
        nameof(UserSettingsDto.HasDiscordWebhookUrl), nameof(UserSettingsDto.HasHardcoverApiToken),
        nameof(UserSettingsDto.HardcoverLastSyncAt), nameof(UserSettingsDto.CurrentAudiobookTrackId),
        nameof(UserSettingsDto.CurrentAudiobookPosition)
    ];

    private static readonly System.Reflection.PropertyInfo[] UpdateFields =
        Names.Concat(WriteOnlyNames).Select(x => typeof(UpdateUserSettingsDto).GetProperty(x)!).ToArray();

    private static readonly System.Reflection.PropertyInfo[] ViewFields =
        Names.Concat(ReadOnlyNames).Select(x => typeof(UserSettingsDto).GetProperty(x)!).ToArray();

    internal static UpdateUserSettingsDto Update(UpdateUserSettingsDto request)
    {
        var result = new UpdateUserSettingsDto();
        foreach (var field in UpdateFields) field.SetValue(result, field.GetValue(request));
        return result;
    }

    internal static Dictionary<string, object?> View(UserSettingsDto source) =>
        ViewFields.ToDictionary(x => JsonNamingPolicy.CamelCase.ConvertName(x.Name), x => x.GetValue(source));
}
