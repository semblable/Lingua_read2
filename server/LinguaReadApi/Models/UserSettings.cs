using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using LinguaReadApi.Services.Ai;

namespace LinguaReadApi.Models
{
    public class UserSettings : IValidatableObject
    {
        [Key]
        [ForeignKey("User")]
        public Guid UserId { get; set; }
        
        public const int DefaultTextSize = 19;
        public const int DefaultReaderContentWidth = 680;
        public const double DefaultLineSpacing = 1.75;

        internal static bool IsReaderFont(string key) => key.Trim().ToLowerInvariant() is
            "default" or "inter" or "source-serif-4" or "eb-garamond" or "merriweather" or "serif" or
            "roboto-slab" or "atkinson" or "open-sans" or "lato" or "monospace" or "comic-sans" or "dyslexic";

        // Personal backups can predate the current font list. Bound legacy keys without
        // rejecting older archives solely because a named font is no longer offered.
        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (TextFont is null or { Length: > 32 } || Theme is null or { Length: > 32 })
                yield return new ValidationResult("Invalid font or theme.");
            if (ReaderContentWidth is not (0 or >= 520 and <= 2560))
                yield return new ValidationResult("Invalid reader column width.", [nameof(ReaderContentWidth)]);
        }

        // UI Preferences
        public string Theme { get; set; } = "light"; // light, dark, classic-dark, high-contrast-light, high-contrast-dark, system
        [Range(10, 36)]
        public int TextSize { get; set; } = DefaultTextSize; // font size for reading
        public string TextFont { get; set; } = "default"; // font family for reading
        [StringLength(20)]
        public string ReadingUiMode { get; set; } = "classic"; // classic, modern
        public int ReaderContentWidth { get; set; } = DefaultReaderContentWidth; // max text column width in px, or 0 to fill the reading area
        [StringLength(20)]
        public string ReadingDensity { get; set; } = "balanced"; // compact, balanced, spacious
        [Range(1.0, 3.0)]
        public double LineSpacing { get; set; } = DefaultLineSpacing; // reading line height multiplier
        [Range(0.2, 3.0)]
        public double ParagraphSpacing { get; set; } = 1.0; // gap between paragraphs, in em
        public bool ShowWordInfoPanel { get; set; } = true; // show desktop word info panel by default
        public bool TooltipOnlyForSavedWords { get; set; } = false; // when true, clicking an already-saved single word only shows hover tooltip
        public bool ReaderParagraphIndent { get; set; } // indent body paragraphs in reading mode
        [StringLength(20)]
        public string ReaderTextAlignment { get; set; } = "left"; // left, justify
        [Range(10, 100)]
        public int LeftPanelWidth { get; set; } = 85; // Reading panel width percentage (default 85%)

        // Reading Preferences
        public bool AutoTranslateWords { get; set; } = true; // automatically translate words on click
        public bool AutoTranslateOnOpen { get; set; } = false; // auto-translate all unknown words when opening a text
        [Range(1, 5)]
        public int AutoTranslateWordStatus { get; set; } = 5; // status of new words saved by translating a text's unknown words (1-5)
        public bool PauseOnWordClick { get; set; } = false; // pause lesson audio before opening word details
        public bool HighlightKnownWords { get; set; } = true; // highlight words based on knowledge level
        public bool ReaderCharacterShortcutsEnabled { get; set; } = true;
        // Independent opt-in experiment; never enabled automatically by a theme.
        public bool ReaderStatusMarkersEnabled { get; set; } = false;
        public bool SentenceMode { get; set; } = false; // default reader mode
        public int SentenceAudioRepeats { get; set; } = 1; // play each audio segment N times in sentence mode
        public bool SentenceTtsEnabled { get; set; } = false; // enable browser TTS controls in sentence mode
        public double SentenceTtsRate { get; set; } = 1.0; // browser TTS playback speed
        public int DefaultLanguageId { get; set; } = 0; // default language for new texts
        [StringLength(20)]
        public string TranslationTargetLanguageCode { get; set; } = "EN"; // target language for glossary translations

        // Word translation provider: "deepl" (default) or "wiktionary".
        // Affects only word-level lookups (TranslationController); sentence/full-text
        // translation always uses the AI providers since Wiktionary is a dictionary.
        [StringLength(20)]
        public string WordTranslationProvider { get; set; } = "deepl";

        // When the Wiktionary provider is active, show rich definitions (part of speech +
        // multiple senses) in the Word Info panel instead of just the flattened gloss.
        public bool WiktionaryRichDisplay { get; set; } = false;

        // Optional Wikimedia OAuth 2.0 access token. When set, Wiktionary word lookups are
        // authenticated, raising the rate limit from <5 req/s (anonymous) to 10 req/s. Tokens
        // can be long (JWTs). Null/empty = anonymous (falls back to the server-level
        // Wiktionary:AccessToken config if one is set).
        // Encrypted at rest → stored as unbounded text; input length is capped on the DTO.
        public string? WiktionaryAccessToken { get; set; }

        // Optional per-user credentials for the Azure Translator word provider. Null/empty falls
        // back to the server-level Azure:Translator:* config. Region is only needed for a regional
        // Azure resource (a global resource needs just the key).
        // Encrypted at rest → stored as unbounded text; input length is capped on the DTO.
        public string? AzureTranslatorKey { get; set; }

        // Region is not a secret (e.g. "westeurope"), so it keeps its length cap and is not encrypted.
        [StringLength(64)]
        public string? AzureTranslatorRegion { get; set; }

        // Optional per-user Google Cloud Translation (v2) API key for the Google word provider.
        // Null/empty falls back to the server-level Google:Translate:ApiKey config.
        // Encrypted at rest → stored as unbounded text; input length is capped on the DTO.
        public string? GoogleTranslateApiKey { get; set; }

        public string? DeepLApiKey { get; set; }

        // Navigation Preferences
        public bool AutoAdvanceToNextLesson { get; set; } = false; // automatically go to next lesson after completion
        public bool ShowProgressStats { get; set; } = true; // show progress statistics
        public bool AutoMoveFinishedLessons { get; set; } = false; // automatically move finished lessons to "Finished" folder
        public bool ShowDesktopLessonControls { get; set; } = true; // persist lesson controls panel visibility

        // Audiobook Playback State
        public int? CurrentAudiobookTrackId { get; set; } // FK to AudiobookTrack
        public double? CurrentAudiobookPosition { get; set; } // Position in seconds
        public bool AutoAdvanceAudiobookTracks { get; set; } = true; // play next track automatically when the current one ends

        // Discord reporting
        public bool DiscordWeeklyReportEnabled { get; set; } = false;

        // Encrypted at rest → stored as unbounded text; input length is capped on the DTO.
        public string? DiscordWebhookUrl { get; set; }

        [StringLength(20)]
        public string DiscordWeeklyReportDayOfWeek { get; set; } = "Monday";

        [Range(0, 23)]
        public int DiscordWeeklyReportHourLocal { get; set; } = 8;

        [Range(-840, 840)]
        public int DiscordTimezoneOffsetMinutes { get; set; } = 0;

        public DateTime? DiscordWeeklyReportLastSentAt { get; set; }

        // Hardcover integration
        public bool HardcoverSyncEnabled { get; set; } = false;

        // Encrypted at rest → stored as unbounded text; input length is capped on the DTO.
        public string? HardcoverApiToken { get; set; }

        public DateTime? HardcoverLastSyncAt { get; set; }

        // News feeds (see NewsFeed): import new articles from the user's feeds in the background.
        public bool NewsImportEnabled { get; set; } = false;

        // At most this many articles per feed in any 24 hours.
        [Range(1, 20)]
        public int NewsArticlesPerFeedPerDay { get; set; } = 3;

        // Imported articles never opened are deleted after this many days; 0 keeps them.
        [Range(0, 365)]
        public int NewsDeleteUnreadAfterDays { get; set; } = 14;

        // Selected provider for AI tasks. Keys and model overrides are stored in UserAiProviders.
        [StringLength(32)]
        public string AiProvider { get; set; } = AiProviderCatalog.Google;

        // Reasoning settings for the catalog providers that can switch reasoning on and off
        // (OpenRouter, DeepSeek). The names predate the other providers.
        public bool OpenRouterReasoningEnabled { get; set; } = false;

        [StringLength(20)]
        public string OpenRouterReasoningEffort { get; set; } = "medium";

        // Separate reasoning settings for story generation (translation uses the above)
        public bool OpenRouterStoryReasoningEnabled { get; set; } = false;

        [StringLength(20)]
        public string OpenRouterStoryReasoningEffort { get; set; } = "medium";

        // Per-task custom prompt overrides. Empty/null = use built-in default template.
        [StringLength(8000)]
        public string? CustomTranslationPrompt { get; set; }

        [StringLength(8000)]
        public string? CustomExplanationPrompt { get; set; }

        [StringLength(8000)]
        public string? CustomStoryPrompt { get; set; }

        [StringLength(8000)]
        public string? CustomSummarizationPrompt { get; set; }

        // Shared SRS defaults and account-wide preferences
        public int SrsMaxNewCards { get; set; } = 20;
        public int SrsMaxReviews { get; set; } = 200;
        public string SrsReviewOrder { get; set; } = "mix"; // "mix", "new_first", "reviews_first"

        // Which untouched new cards enter study first: "recent_frequent", "frequent", "newest", "oldest".
        [StringLength(20)]
        public string SrsNewCardOrder { get; set; } = "recent_frequent";

        // Anki's "New cards ignore review limit" (default false): when false, due reviews have first
        // claim on SrsMaxReviews and pause new introductions once the daily review cap is filled.
        public bool SrsNewCardsIgnoreReviewLimit { get; set; } = false;

        // The last study day for the account-wide streak.
        public DateTime? SrsDailyStudyDate { get; set; }

        // Legacy account-wide counters. Decks track their own study usage.
        public int SrsDailyNewCardsStudied { get; set; } = 0;
        public int SrsDailyReviewsStudied { get; set; } = 0;

        // SRS Learning Steps
        public string SrsLearningStepMinutes { get; set; } = "1,10"; // comma-separated step intervals in minutes

        // Steps a forgotten (lapsed) card goes through before returning to review, in minutes.
        [StringLength(100)]
        public string SrsRelearningStepMinutes { get; set; } = "10";

        // SRS Advanced Settings
        public int SrsMaxIntervalDays { get; set; } = 36500; // Maximum review interval in days (Anki default ~100 years)
        public int SrsLapseMinimumIntervalDays { get; set; } = 1; // Minimum interval after lapse re-graduation

        // FSRS: target probability of recalling a card when it comes due (0.70-0.97).
        public double SrsDesiredRetention { get; set; } = 0.9;

        // Local hour at which a new SRS day begins (Anki's "next day starts at").
        public int SrsDayStartHour { get; set; } = 4;

        // Optional custom FSRS weights (21 comma-separated numbers, e.g. from an optimizer).
        // Null or blank uses the FSRS-6 defaults.
        [StringLength(1000)]
        public string? SrsFsrsWeights { get; set; }

        // Word status <-> SRS card sync (see SrsCardLifecycle).
        // When saving a word at status 1-4 creates its card: "always", "with_sentence", "never".
        [StringLength(20)]
        public string SrsAutoCreateCards { get; set; } = "always";

        // Whether reviews change word status: "off", "promote" (only raise), "promote_demote".
        [StringLength(20)]
        public string SrsStatusSyncMode { get; set; } = "promote";

        // Card stability (days) at which the word reaches status 3 and 4.
        public int SrsStatusLevel3Days { get; set; } = 7;
        public int SrsStatusLevel4Days { get; set; } = 21;

        // Card stability (days) at which the word becomes Known (5); 0 = never.
        public int SrsAutoKnownDays { get; set; } = 0;

        // What happens to a card when its word becomes Known: "keep" reviewing or "suspend".
        [StringLength(20)]
        public string SrsKnownCardAction { get; set; } = "keep";

        // Leeches (see SrsLeeches): lapses that make a card a leech (0 = off), and whether
        // a leech is only tagged or also suspended ("tag" | "suspend").
        public int SrsLeechThreshold { get; set; } = 8;

        [StringLength(20)]
        public string SrsLeechAction { get; set; } = "tag";

        // SRS Streak Tracking
        public int SrsCurrentStreak { get; set; } = 0;
        public int SrsLongestStreak { get; set; } = 0;

        // SRS Card Type — "translation" (default; show term, recall translation),
        // "cloze" (show mined sentence with target word masked, recall the word),
        // or "mixed" (per-card alternation between the two styles).
        [StringLength(20)]
        public string SrsCardType { get; set; } = "translation";

        public bool SrsAutoCaptureExampleSentence { get; set; } = true;
        public SrsExampleSentenceDisplay SrsExampleSentenceDisplay { get; set; } = SrsExampleSentenceDisplay.Front;
        
        // Creation timestamps
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }
        
        // Navigation property
        public virtual User User { get; set; } = null!;
    }
}
