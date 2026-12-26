import { privateStorage, isMultiUser } from '../utils/accountSession';
import { createContext } from 'react';
import type { SrsExampleSentenceDisplay } from '../utils/api/settings';
import { normalizeTheme, readCachedTheme } from '../utils/theme';
import { DEFAULT_READER_APPEARANCE, DEFAULT_READER_UI_MODE } from '../utils/readerAppearance';

const DEFAULT_AI_PROVIDER = 'google';
export const DISABLED_AI_PROVIDER = 'none';

export const normalizeAiProvider = (provider?: string | null): string =>
  provider === 'gemini' ? DISABLED_AI_PROVIDER : provider || DEFAULT_AI_PROVIDER;

// One AI provider's settings (never its key). Empty model fields fall back to the provider's
// model, then to the provider's default model.
export type AiProviderConfig = {
  baseUrl?: string | null;
  model?: string | null;
  translationModel?: string | null;
  explanationModel?: string | null;
  storyModel?: string | null;
  summarizationModel?: string | null;
};

// User-facing settings shape. Keys here MUST stay in sync with the
// /api/UserSettings response and with mergeSettings() below — those are
// the seams where new settings land.
export type Settings = {
  theme: string;
  textSize: number;
  textFont: string;
  readingUiMode: string;
  readerContentWidth: number;
  readingDensity: string;
  showWordInfoPanel: boolean;
  readerParagraphIndent: boolean;
  readerTextAlignment: string;
  leftPanelWidth: number;
  autoTranslateWords: boolean;
  autoTranslateOnOpen: boolean;
  // Status (1-5) of new words saved by translating a text's unknown words.
  autoTranslateWordStatus: number;
  pauseOnWordClick: boolean;
  highlightKnownWords: boolean;
  readerCharacterShortcutsEnabled: boolean;
  readerStatusMarkersEnabled: boolean;
  tooltipOnlyForSavedWords: boolean;
  sentenceMode: boolean;
  sentenceAudioRepeats: number;
  sentenceTtsEnabled: boolean;
  sentenceTtsRate: number;
  defaultLanguageId: number;
  translationTargetLanguageCode: string;
  wordTranslationProvider: string;
  wiktionaryRichDisplay: boolean;
  // Secrets are write-only: the server returns only whether one is configured, never the value.
  hasWiktionaryAccessToken: boolean;
  hasDeepLApiKey: boolean;
  hasAzureTranslatorKey: boolean;
  azureTranslatorRegion: string;
  hasGoogleTranslateApiKey: boolean;
  autoAdvanceToNextLesson: boolean;
  autoAdvanceAudiobookTracks: boolean;
  autoMoveFinishedLessons: boolean;
  showProgressStats: boolean;
  showDesktopLessonControls: boolean;
  lineSpacing: number;
  paragraphSpacing: number;
  discordReportsAvailable: boolean;
  discordWeeklyReportEnabled: boolean;
  // Write-only secret: server returns only whether a webhook is configured, never the URL.
  hasDiscordWebhookUrl: boolean;
  discordWeeklyReportDayOfWeek: string;
  discordWeeklyReportHourLocal: number;
  discordTimezoneOffsetMinutes: number;
  hardcoverSyncEnabled: boolean;
  hasHardcoverApiToken: boolean;
  hardcoverLastSyncAt: string | null;
  // Import articles from the user's news feeds in the background (feeds are managed separately).
  newsImportEnabled: boolean;
  // At most this many articles per feed in any 24 hours (1-20).
  newsArticlesPerFeedPerDay: number;
  // Imported articles never opened are deleted after this many days; 0 keeps them.
  newsDeleteUnreadAfterDays: number;
  // Provider id from GET /api/aiproviders.
  aiProvider: string;
  // Per-provider settings by provider id.
  aiProviders: Record<string, AiProviderConfig>;
  // Write-only secrets: which providers have a key saved.
  aiProvidersWithApiKey: string[];
  openRouterReasoningEnabled: boolean;
  openRouterReasoningEffort: string;
  openRouterStoryReasoningEnabled: boolean;
  openRouterStoryReasoningEffort: string;
  customTranslationPrompt: string;
  customExplanationPrompt: string;
  customStoryPrompt: string;
  customSummarizationPrompt: string;
  srsMaxNewCards: number;
  srsMaxReviews: number;
  srsReviewOrder: string;
  srsNewCardOrder: string;
  srsNewCardsIgnoreReviewLimit: boolean;
  srsMaxIntervalDays: number;
  srsLapseMinimumIntervalDays: number;
  srsLearningStepMinutes: string;
  srsCardType: string;
  srsAutoCaptureExampleSentence: boolean;
  srsExampleSentenceDisplay: SrsExampleSentenceDisplay;
  srsRelearningStepMinutes: string;
  srsDesiredRetention: number;
  srsDayStartHour: number;
  srsFsrsWeights: string | null;
  srsAutoCreateCards: string;
  srsStatusSyncMode: string;
  srsStatusLevel3Days: number;
  srsStatusLevel4Days: number;
  srsAutoKnownDays: number;
  srsKnownCardAction: string;
  srsLeechThreshold: number;
  srsLeechAction: string;
  minimalHome: boolean;
};

export type SettingKey = keyof Settings;
export type SettingValue = Settings[SettingKey];

export type SettingsContextValue = {
  settings: Settings;
  loadingSettings: boolean;
  errorSettings: string | null;
  updateSetting: <K extends SettingKey>(key: K, value: Settings[K]) => void;
  refetchSettings: () => Promise<void>;
};

// Default settings structure
const defaultSettings: Settings = {
  theme: 'dark',
  readingUiMode: DEFAULT_READER_UI_MODE,
  ...DEFAULT_READER_APPEARANCE,
  showWordInfoPanel: true,
  autoTranslateWords: true,
  autoTranslateOnOpen: false,
  autoTranslateWordStatus: 5,
  pauseOnWordClick: false,
  highlightKnownWords: true,
  readerCharacterShortcutsEnabled: true,
  readerStatusMarkersEnabled: false,
  tooltipOnlyForSavedWords: false,
  sentenceMode: false,
  sentenceAudioRepeats: 1,
  sentenceTtsEnabled: false,
  sentenceTtsRate: 1,
  defaultLanguageId: 0,
  translationTargetLanguageCode: 'EN',
  wordTranslationProvider: 'deepl',
  wiktionaryRichDisplay: false,
  hasWiktionaryAccessToken: false,
  hasDeepLApiKey: false,
  hasAzureTranslatorKey: false,
  azureTranslatorRegion: '',
  hasGoogleTranslateApiKey: false,
  autoAdvanceToNextLesson: false,
  autoAdvanceAudiobookTracks: true,
  autoMoveFinishedLessons: false,
  showProgressStats: true,
  showDesktopLessonControls: true,
  discordReportsAvailable: false,
  discordWeeklyReportEnabled: false,
  hasDiscordWebhookUrl: false,
  discordWeeklyReportDayOfWeek: 'Monday',
  discordWeeklyReportHourLocal: 8,
  discordTimezoneOffsetMinutes: 0,
  hardcoverSyncEnabled: false,
  hasHardcoverApiToken: false,
  hardcoverLastSyncAt: null,
  newsImportEnabled: false,
  newsArticlesPerFeedPerDay: 3,
  newsDeleteUnreadAfterDays: 14,
  aiProvider: DEFAULT_AI_PROVIDER,
  aiProviders: {},
  aiProvidersWithApiKey: [],
  openRouterReasoningEnabled: false,
  openRouterReasoningEffort: 'medium',
  openRouterStoryReasoningEnabled: false,
  openRouterStoryReasoningEffort: 'medium',
  customTranslationPrompt: '',
  customExplanationPrompt: '',
  customStoryPrompt: '',
  customSummarizationPrompt: '',
  srsMaxNewCards: 20,
  srsMaxReviews: 200,
  srsReviewOrder: 'mix',
  srsNewCardOrder: 'recent_frequent',
  srsNewCardsIgnoreReviewLimit: false,
  srsMaxIntervalDays: 36500,
  srsLapseMinimumIntervalDays: 1,
  srsLearningStepMinutes: '1,10',
  srsCardType: 'translation',
  srsAutoCaptureExampleSentence: true,
  srsExampleSentenceDisplay: 'front',
  srsRelearningStepMinutes: '10',
  srsDesiredRetention: 0.9,
  srsDayStartHour: 4,
  srsFsrsWeights: null,
  srsAutoCreateCards: 'always',
  srsStatusSyncMode: 'promote',
  srsStatusLevel3Days: 7,
  srsStatusLevel4Days: 21,
  srsAutoKnownDays: 0,
  srsKnownCardAction: 'keep',
  srsLeechThreshold: 8,
  srsLeechAction: 'tag',
  minimalHome: false
};

// Create the context
export const SettingsContext = createContext<SettingsContextValue>({
  settings: defaultSettings,
  loadingSettings: true,
  errorSettings: null,
  updateSetting: () => {},
  refetchSettings: async () => {}
});

// Load cached settings from localStorage, merging with defaults for forward-compat
export const getInitialSettings = (): Settings => {
  if (isMultiUser()) return { ...defaultSettings, autoTranslateWords: false, autoTranslateOnOpen: false };
  try {
    const cached = privateStorage.getItem('cachedSettings');
    if (cached) {
      const parsed = JSON.parse(cached) as Partial<Settings>;
      return mergeSettings(parsed, { ...defaultSettings, theme: readCachedTheme() });
    }
  } catch {
    // Ignore parse errors, fall through to defaults
  }
  return { ...defaultSettings, theme: readCachedTheme() };
};

// Server response is permissive; coerce each field to the typed shape using
// the default as the fallback when the server omits a key or sends null/undefined.
export const mergeSettings = (
  data: Partial<Settings> | null | undefined,
  currentSettings?: Settings
): Settings => {
  const d = (data || {}) as Partial<Settings>;
  const base = currentSettings || defaultSettings;
  return {
    theme: normalizeTheme(d.theme, normalizeTheme(base.theme)),
    textSize: d.textSize || base.textSize,
    textFont: d.textFont || base.textFont,
    readingUiMode: d.readingUiMode || base.readingUiMode,
    readerContentWidth: d.readerContentWidth ?? base.readerContentWidth,
    readingDensity: d.readingDensity || base.readingDensity,
    showWordInfoPanel: d.showWordInfoPanel ?? base.showWordInfoPanel,
    readerParagraphIndent: d.readerParagraphIndent ?? base.readerParagraphIndent,
    readerTextAlignment: d.readerTextAlignment || base.readerTextAlignment,
    leftPanelWidth: d.leftPanelWidth || base.leftPanelWidth,
    autoTranslateWords: d.autoTranslateWords ?? base.autoTranslateWords,
    autoTranslateOnOpen: d.autoTranslateOnOpen ?? base.autoTranslateOnOpen,
    autoTranslateWordStatus: d.autoTranslateWordStatus || base.autoTranslateWordStatus,
    pauseOnWordClick: d.pauseOnWordClick ?? base.pauseOnWordClick,
    highlightKnownWords: d.highlightKnownWords ?? base.highlightKnownWords,
    readerCharacterShortcutsEnabled: typeof d.readerCharacterShortcutsEnabled === 'boolean'
      ? d.readerCharacterShortcutsEnabled : base.readerCharacterShortcutsEnabled,
    readerStatusMarkersEnabled: typeof d.readerStatusMarkersEnabled === 'boolean'
      ? d.readerStatusMarkersEnabled : base.readerStatusMarkersEnabled,
    tooltipOnlyForSavedWords: d.tooltipOnlyForSavedWords ?? base.tooltipOnlyForSavedWords,
    sentenceMode: d.sentenceMode ?? base.sentenceMode,
    sentenceAudioRepeats: d.sentenceAudioRepeats ?? base.sentenceAudioRepeats,
    sentenceTtsEnabled: d.sentenceTtsEnabled ?? base.sentenceTtsEnabled,
    sentenceTtsRate: d.sentenceTtsRate ?? base.sentenceTtsRate,
    defaultLanguageId: d.defaultLanguageId || base.defaultLanguageId,
    translationTargetLanguageCode:
      d.translationTargetLanguageCode || base.translationTargetLanguageCode,
    wordTranslationProvider:
      d.wordTranslationProvider || base.wordTranslationProvider,
    wiktionaryRichDisplay: d.wiktionaryRichDisplay ?? base.wiktionaryRichDisplay,
    hasWiktionaryAccessToken: d.hasWiktionaryAccessToken ?? base.hasWiktionaryAccessToken,
    hasDeepLApiKey: d.hasDeepLApiKey ?? base.hasDeepLApiKey,
    hasAzureTranslatorKey: d.hasAzureTranslatorKey ?? base.hasAzureTranslatorKey,
    azureTranslatorRegion: d.azureTranslatorRegion ?? base.azureTranslatorRegion,
    hasGoogleTranslateApiKey: d.hasGoogleTranslateApiKey ?? base.hasGoogleTranslateApiKey,
    autoAdvanceToNextLesson: d.autoAdvanceToNextLesson ?? base.autoAdvanceToNextLesson,
    autoAdvanceAudiobookTracks:
      d.autoAdvanceAudiobookTracks ?? base.autoAdvanceAudiobookTracks,
    autoMoveFinishedLessons: d.autoMoveFinishedLessons ?? base.autoMoveFinishedLessons,
    showProgressStats: d.showProgressStats ?? base.showProgressStats,
    showDesktopLessonControls:
      d.showDesktopLessonControls ?? base.showDesktopLessonControls,
    lineSpacing: d.lineSpacing || base.lineSpacing,
    paragraphSpacing: d.paragraphSpacing || base.paragraphSpacing,
    discordReportsAvailable:
      d.discordReportsAvailable ?? base.discordReportsAvailable,
    discordWeeklyReportEnabled:
      d.discordWeeklyReportEnabled ?? base.discordWeeklyReportEnabled,
    hasDiscordWebhookUrl: d.hasDiscordWebhookUrl ?? base.hasDiscordWebhookUrl,
    discordWeeklyReportDayOfWeek:
      d.discordWeeklyReportDayOfWeek || base.discordWeeklyReportDayOfWeek,
    discordWeeklyReportHourLocal:
      d.discordWeeklyReportHourLocal ?? base.discordWeeklyReportHourLocal,
    discordTimezoneOffsetMinutes:
      d.discordTimezoneOffsetMinutes ?? base.discordTimezoneOffsetMinutes,
    hardcoverSyncEnabled: d.hardcoverSyncEnabled ?? base.hardcoverSyncEnabled,
    hasHardcoverApiToken: d.hasHardcoverApiToken ?? base.hasHardcoverApiToken,
    hardcoverLastSyncAt: d.hardcoverLastSyncAt ?? base.hardcoverLastSyncAt,
    newsImportEnabled: d.newsImportEnabled ?? base.newsImportEnabled,
    newsArticlesPerFeedPerDay: d.newsArticlesPerFeedPerDay || base.newsArticlesPerFeedPerDay,
    newsDeleteUnreadAfterDays: d.newsDeleteUnreadAfterDays ?? base.newsDeleteUnreadAfterDays,
    aiProvider: normalizeAiProvider(d.aiProvider || base.aiProvider),
    aiProviders: d.aiProviders ?? base.aiProviders,
    aiProvidersWithApiKey: d.aiProvidersWithApiKey ?? base.aiProvidersWithApiKey,
    openRouterReasoningEnabled:
      d.openRouterReasoningEnabled ?? base.openRouterReasoningEnabled,
    openRouterReasoningEffort:
      d.openRouterReasoningEffort || base.openRouterReasoningEffort,
    openRouterStoryReasoningEnabled:
      d.openRouterStoryReasoningEnabled ?? base.openRouterStoryReasoningEnabled,
    openRouterStoryReasoningEffort:
      d.openRouterStoryReasoningEffort || base.openRouterStoryReasoningEffort,
    customTranslationPrompt:
      d.customTranslationPrompt ?? base.customTranslationPrompt,
    customExplanationPrompt:
      d.customExplanationPrompt ?? base.customExplanationPrompt,
    customStoryPrompt: d.customStoryPrompt ?? base.customStoryPrompt,
    customSummarizationPrompt:
      d.customSummarizationPrompt ?? base.customSummarizationPrompt,
    srsMaxNewCards: d.srsMaxNewCards ?? base.srsMaxNewCards,
    srsMaxReviews: d.srsMaxReviews ?? base.srsMaxReviews,
    srsReviewOrder: d.srsReviewOrder || base.srsReviewOrder,
    srsNewCardOrder: d.srsNewCardOrder || base.srsNewCardOrder,
    srsNewCardsIgnoreReviewLimit:
      d.srsNewCardsIgnoreReviewLimit ?? base.srsNewCardsIgnoreReviewLimit,
    srsMaxIntervalDays: d.srsMaxIntervalDays ?? base.srsMaxIntervalDays,
    srsLapseMinimumIntervalDays:
      d.srsLapseMinimumIntervalDays ?? base.srsLapseMinimumIntervalDays,
    srsLearningStepMinutes: d.srsLearningStepMinutes || base.srsLearningStepMinutes,
    srsCardType: d.srsCardType || base.srsCardType,
    srsAutoCaptureExampleSentence: d.srsAutoCaptureExampleSentence ?? base.srsAutoCaptureExampleSentence,
    srsExampleSentenceDisplay: d.srsExampleSentenceDisplay ?? base.srsExampleSentenceDisplay,
    srsRelearningStepMinutes: d.srsRelearningStepMinutes || base.srsRelearningStepMinutes,
    srsDesiredRetention: d.srsDesiredRetention ?? base.srsDesiredRetention,
    srsDayStartHour: d.srsDayStartHour ?? base.srsDayStartHour,
    srsFsrsWeights: d.srsFsrsWeights ?? base.srsFsrsWeights,
    srsAutoCreateCards: d.srsAutoCreateCards || base.srsAutoCreateCards,
    srsStatusSyncMode: d.srsStatusSyncMode || base.srsStatusSyncMode,
    srsStatusLevel3Days: d.srsStatusLevel3Days ?? base.srsStatusLevel3Days,
    srsStatusLevel4Days: d.srsStatusLevel4Days ?? base.srsStatusLevel4Days,
    srsAutoKnownDays: d.srsAutoKnownDays ?? base.srsAutoKnownDays,
    srsKnownCardAction: d.srsKnownCardAction || base.srsKnownCardAction,
    srsLeechThreshold: d.srsLeechThreshold ?? base.srsLeechThreshold,
    srsLeechAction: d.srsLeechAction || base.srsLeechAction,
    minimalHome: d.minimalHome ?? base.minimalHome
  };
};
