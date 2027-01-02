import PersonalBackupSettings from '../components/settings/PersonalBackupSettings';
import { can, isMultiUser, privateStorage } from '../utils/accountSession';
import { BrowserPreparation } from '../components/BrowserPreparation';
import { safeLocalStorageSetItem } from '../utils/storage';
import React, { useState, useEffect, useLayoutEffect, useRef, useContext, useCallback, useMemo, type ReactNode, type RefObject } from 'react';
import { Container, Form, Button, Alert, Spinner } from 'react-bootstrap';
import { AccountPreferences } from '../components/Accounts';
import { AccountOfflineSettings } from '../components/AccountOffline';
import { OperatorPanel } from '../components/OperatorPanel';
import {
  getUserSettings, updateUserSettings, getAllLanguages,
  backupDatabase, restoreDatabase, resetUserStatistics, sendDiscordReport, getAudioStorageSize,
  getHardcoverStatus, syncAllHardcover
} from '../utils/api';
import * as api from '../utils/api';
import { normalizeAiProvider, SettingsContext } from '../contexts/SettingsContext';
import type { AiProviderConfig, Settings, SettingKey } from '../contexts/SettingsContext';
import type { Language } from '../utils/api/languages';
import type { UpdateUserSettingsInput, UserSettings as UserSettingsResponse } from '../utils/api/settings';
import type { AiProviderInfo, AiProviderTestResult } from '../utils/api/aiProviders';
import type { HardcoverStatus } from '../utils/api/hardcover';
import { useAutoSave } from '../hooks/useAutoSave';
import { applyReaderStatusMarkers, applyTheme, normalizeTheme } from '../utils/theme';

type PageSettings = Partial<Settings>;

type AudioStorageInfo = {
  totalSizeBytes?: number;
  totalSizeMB?: number;
  totalSizeGB?: number;
  totalFiles?: number;
};
import AppearanceSettings from '../components/settings/AppearanceSettings';
import { DEFAULT_READER_APPEARANCE, DEFAULT_READER_UI_MODE } from '../utils/readerAppearance';
import ReadingSettings from '../components/settings/ReadingSettings';
import NavigationSettings from '../components/settings/NavigationSettings';
import NewsFeedSettings from '../components/settings/NewsFeedSettings';
import AiProviderSettings from '../components/settings/AiProviderSettings';
import AiPromptSettings from '../components/settings/AiPromptSettings';
import type { AiProviderConfigField } from '../components/settings/AiProviderSettings';
import DiscordSettings from '../components/settings/DiscordSettings';
import HardcoverSettings from '../components/settings/HardcoverSettings';
import MpvSettings from '../components/settings/MpvSettings';
import DataManagementSettings from '../components/settings/DataManagementSettings';
import PasswordSettings from '../components/settings/PasswordSettings';
import SaveStatus from '../components/settings/SaveStatus';
import './UserSettings.css';

const SECTIONS = {
  appearance: { label: 'Appearance', icon: '\uD83C\uDFA8' },
  reading: { label: 'Reading', icon: '\uD83D\uDCDA' },
  navigation: { label: 'Navigation', icon: '\u2699\uFE0F' },
  news: { label: 'News feeds', icon: '\uD83D\uDCF0' },
  ai: { label: 'AI provider', icon: '\uD83E\uDD16' },
  discord: { label: 'Discord reports', icon: '\uD83D\uDCE8' },
  hardcover: { label: 'Hardcover', icon: 'HC' },
  mpv: { label: 'mpv player', icon: '\uD83C\uDFAC' },
  account: { label: 'Account', icon: '\uD83D\uDC64' },
  offline: { label: 'Offline study', icon: '\u2B07\uFE0F' },
  learners: { label: 'Learners', icon: '\uD83D\uDC65' },
  data: { label: 'Data management', icon: '\uD83D\uDDC4\uFE0F' },
};

type SectionId = keyof typeof SECTIONS;
const SECTION_IDS = Object.keys(SECTIONS) as SectionId[];

const SettingsSection = ({ id, children }: { id: SectionId; children: ReactNode }) => {
  const { label, icon } = SECTIONS[id];
  const headingId = `settings-${id}-heading`;
  return (
    <section id={`settings-${id}`} aria-labelledby={headingId}
      className={`settings-section-card${id === 'ai' ? ' settings-ai' : ''}`}>
      <h2 id={headingId} className="settings-section-header" tabIndex={-1}>
        <span className="settings-section-header-icon" aria-hidden="true">{icon}</span>
        {label}
      </h2>
      {children}
    </section>
  );
};

// The settings response carries only booleans for write-only secrets (never the values).
const applyProviderKeyFlags = (saved: UserSettingsResponse) => ({
  hasWiktionaryAccessToken: saved.hasWiktionaryAccessToken ?? false,
  hasDeepLApiKey: saved.hasDeepLApiKey ?? false,
  hasAzureTranslatorKey: saved.hasAzureTranslatorKey ?? false,
  hasGoogleTranslateApiKey: saved.hasGoogleTranslateApiKey ?? false,
  hasDiscordWebhookUrl: saved.hasDiscordWebhookUrl ?? false
});

// The settings this page edits, and so saves. The rest of PageSettings is display-only: the has*
// flags of write-only secrets and Hardcover's token/sync status change through their own requests.
const EDITABLE_KEYS: readonly SettingKey[] = [
  'theme', 'textSize', 'textFont', 'readingUiMode', 'readerContentWidth',
  'readingDensity', 'showWordInfoPanel', 'readerParagraphIndent', 'readerTextAlignment',
  'leftPanelWidth', 'autoTranslateWords', 'autoTranslateOnOpen', 'autoTranslateWordStatus', 'srsAutoCreateCards', 'pauseOnWordClick', 'highlightKnownWords',
  'tooltipOnlyForSavedWords', 'readerCharacterShortcutsEnabled', 'readerStatusMarkersEnabled',
  'sentenceTtsEnabled', 'defaultLanguageId', 'translationTargetLanguageCode',
  'wordTranslationProvider', 'wiktionaryRichDisplay',
  'azureTranslatorRegion',
  'autoAdvanceToNextLesson', 'autoAdvanceAudiobookTracks', 'autoMoveFinishedLessons', 'showProgressStats', 'lineSpacing', 'paragraphSpacing',
  'discordWeeklyReportEnabled', 'discordWeeklyReportDayOfWeek',
  'discordWeeklyReportHourLocal', 'discordTimezoneOffsetMinutes',
  'hardcoverSyncEnabled',
  'newsImportEnabled', 'newsArticlesPerFeedPerDay', 'newsDeleteUnreadAfterDays',
  'aiProvider', 'aiProviders',
  'openRouterReasoningEnabled', 'openRouterReasoningEffort',
  'openRouterStoryReasoningEnabled', 'openRouterStoryReasoningEffort',
  'customTranslationPrompt', 'customExplanationPrompt',
  'customStoryPrompt', 'customSummarizationPrompt',
  'minimalHome'
];

// Kept in this browser only (see the minimalHome note in fetchSettings), so a change to just these
// makes no request.
const LOCAL_ONLY_KEYS: ReadonlySet<SettingKey> = new Set<SettingKey>(['minimalHome']);

const NUMERIC_FIELDS: ReadonlySet<string> = new Set([
  'textSize', 'leftPanelWidth', 'lineSpacing', 'paragraphSpacing', 'autoTranslateWordStatus',
  'defaultLanguageId', 'discordWeeklyReportHourLocal', 'discordTimezoneOffsetMinutes',
  'newsArticlesPerFeedPerDay', 'newsDeleteUnreadAfterDays'
]);

// How long a change waits for the next one before it is saved. A switch or a dropdown saves at
// once; a slider waits out the drag; typing waits for a pause, so a model name or prompt is saved
// once rather than letter by letter. Leaving a text field saves it straight away.
const SAVE_DELAY_MS = { choice: 150, slider: 400, typing: 800 };

const readCachedSettings = (): Record<string, unknown> => {
  try {
    const cached = JSON.parse(privateStorage.getItem('cachedSettings') || '{}');
    return cached && typeof cached === 'object' ? cached : {};
  } catch {
    return {};
  }
};

// Sends the server-side part of a patch; local-only keys never reach the API.
const saveSettingsPatch = async (patch: PageSettings): Promise<UserSettingsResponse | null> => {
  const serverPatch = Object.fromEntries(
    Object.entries(patch).filter(([key]) => !LOCAL_ONLY_KEYS.has(key as SettingKey))
  );
  if (Object.keys(serverPatch).length === 0) return null;
  // Protect even requests already in flight when the user closes the page.
  return updateUserSettings(serverPatch as UpdateUserSettingsInput, { keepalive: true });
};

const UserSettings = ({ offlineIndicatorRef, sectionHash, navigationKey }: { offlineIndicatorRef?: RefObject<HTMLDivElement | null>; sectionHash?: string; navigationKey?: string }) => {
  const browserTimezoneOffsetMinutes = -new Date().getTimezoneOffset();
  const { updateSetting } = useContext(SettingsContext);

  // Once a patch is saved, hand it to the rest of the app (context, localStorage, theme).
  const handleSaved = useCallback((patch: PageSettings, result: unknown) => {
    const saved = (result ?? {}) as Partial<Record<SettingKey, unknown>>;
    const syncSetting = <K extends SettingKey>(key: K) => {
      // What the server stored (it may normalise a value), else what was sent: local-only keys
      // are never echoed back.
      const val = saved[key] ?? patch[key];
      if (val === undefined || val === null) return;
      updateSetting(key, val as Settings[K]);
      safeLocalStorageSetItem(key, typeof val === 'object' ? JSON.stringify(val) : String(val));
    };
    (Object.keys(patch) as SettingKey[]).forEach(syncSetting);

    const localOnly = Object.fromEntries(
      Object.entries(patch).filter(([key]) => LOCAL_ONLY_KEYS.has(key as SettingKey))
    );
    safeLocalStorageSetItem('cachedSettings', JSON.stringify({ ...readCachedSettings(), ...(result ?? {}), ...localOnly }));

    if (patch.theme !== undefined) applyTheme(saved.theme ?? patch.theme);
    if (patch.readerStatusMarkersEnabled !== undefined) {
      applyReaderStatusMarkers((saved.readerStatusMarkersEnabled ?? patch.readerStatusMarkersEnabled) === true);
    }
  }, [updateSetting]);

  // Local settings state holds the subset this page initializes/persists;
  // missing keys are filled in by the API response on first load.
  const {
    values: settings,
    status: saveStatus,
    error: saveError,
    setField,
    reset: resetSettings,
    applyServerValues,
    flush: flushSettings
  } = useAutoSave<PageSettings>({
    editableKeys: EDITABLE_KEYS,
    save: saveSettingsPatch,
    onSaved: handleSaved,
    initialValues: {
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
      sentenceTtsEnabled: false,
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
      discordReportsAvailable: false,
      discordWeeklyReportEnabled: false,
      hasDiscordWebhookUrl: false,
      discordWeeklyReportDayOfWeek: 'Monday',
      discordWeeklyReportHourLocal: 8,
      discordTimezoneOffsetMinutes: browserTimezoneOffsetMinutes,
      hardcoverSyncEnabled: false,
      hasHardcoverApiToken: false,
      hardcoverLastSyncAt: null,
      newsImportEnabled: false,
      newsArticlesPerFeedPerDay: 3,
      newsDeleteUnreadAfterDays: 14,
      aiProvider: normalizeAiProvider(),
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
      minimalHome: false
    }
  });

  const showDiscordSection = settings.discordReportsAvailable === true;
  const showOffline = isMultiUser() && can('offline-study');
  const showLearners = isMultiUser() && can('manage-accounts');
  const visibleSectionIds = useMemo(
    () => SECTION_IDS.filter(id => (id !== 'discord' || showDiscordSection) &&
      (id !== 'offline' || showOffline) && (id !== 'learners' || showLearners)),
    [showDiscordSection, showOffline, showLearners]
  );

  const [languages, setLanguages] = useState<Language[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [loadingLanguages, setLoadingLanguages] = useState(true);
  // When the initial GET fails the form must not render: it would be filled with the hard-coded
  // defaults above, and any edit would save them over the real server-side values (custom
  // prompts, model ids, default language).
  const [loadFailed, setLoadFailed] = useState(false);
  const [reloadKey, setReloadKey] = useState(0);
  const [activeSection, setActiveSection] = useState<SectionId>('appearance');
  const [sectionChoice, setSectionChoice] = useState<SectionId | null>(null);
  const headerRef = useRef<HTMLElement>(null);
  const contentRef = useRef<HTMLDivElement>(null);
  const sidebarRef = useRef<HTMLElement>(null);
  const clampedJumpPosition = useRef<number | null>(null);

  // Backup/Restore state
  const [isBackingUp, setIsBackingUp] = useState(false);
  const [backupMessage, setBackupMessage] = useState({ type: '', text: '' });
  const [isRestoring, setIsRestoring] = useState(false);
  const [restoreMessage, setRestoreMessage] = useState({ type: '', text: '' });
  const [restoreFile, setRestoreFile] = useState<File | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const [isResettingStats, setIsResettingStats] = useState(false);
  const [resetStatsMessage, setResetStatsMessage] = useState({ type: '', text: '' });

  // Discord report state
  const [reportPeriod, setReportPeriod] = useState('week');
  const [reportDays, setReportDays] = useState(30);
  const [isSendingReport, setIsSendingReport] = useState(false);
  const [reportMessage, setReportMessage] = useState({ type: '', text: '' });

  // Hardcover state
  const [testingHardcover, setTestingHardcover] = useState(false);
  const [clearingHardcoverToken, setClearingHardcoverToken] = useState(false);
  const [hardcoverTestResult, setHardcoverTestResult] = useState<HardcoverStatus | null>(null);
  const [syncingHardcover, setSyncingHardcover] = useState(false);
  const [hardcoverSyncMessage, setHardcoverSyncMessage] = useState({ type: '', text: '' });
  const hardcoverStatusSeqRef = useRef(0);

  useEffect(() => {
    return () => {
      hardcoverStatusSeqRef.current += 1;
    };
  }, []);

  // AI provider catalog and connection test state
  const [aiProviderCatalog, setAiProviderCatalog] = useState<AiProviderInfo[] | null>(null);
  const [aiProviderCatalogError, setAiProviderCatalogError] = useState('');
  const [testingAiProvider, setTestingAiProvider] = useState(false);
  const [aiProviderTestResult, setAiProviderTestResult] = useState<{ provider: string; result: AiProviderTestResult } | null>(null);

  // Audio storage state
  const [audioStorage, setAudioStorage] = useState<AudioStorageInfo | null>(null);
  const [loadingStorage, setLoadingStorage] = useState(false);
  const [storageError, setStorageError] = useState('');

  useLayoutEffect(() => {
    const header = headerRef.current;
    const content = contentRef.current;
    if (!header || !content) return;

    const root = document.documentElement;
    const offlineIndicator = offlineIndicatorRef?.current;
    const sections = visibleSectionIds.map(id => ({ id, element: document.getElementById(`settings-${id}`) }));
    let headerHeight = 0;
    let contentHeight = content.offsetHeight;
    root.classList.add('settings-page-open');

    const syncActiveSection = () => {
      if (clampedJumpPosition.current === window.scrollY) return;
      clampedJumpPosition.current = null;
      // A short final section may never reach the header before the page ends.
      if (window.scrollY > 0 && window.scrollY + window.innerHeight >= root.scrollHeight - 2) {
        setActiveSection('data');
        return;
      }

      const sectionStart = header.getBoundingClientRect().bottom + 16;
      let current: SectionId = 'appearance';
      for (const { id, element } of sections) {
        if (element && element.getBoundingClientRect().top <= sectionStart) current = id;
      }
      setActiveSection(current);
    };

    const updateHeaderHeight = () => {
      const noticeHeight = offlineIndicator?.offsetHeight ?? 0;
      const height = header.offsetHeight + noticeHeight;
      root.style.setProperty('--settings-offline-height', `${noticeHeight}px`);
      if (height === headerHeight) return;

      root.style.setProperty('--settings-header-height', `${height}px`);
      const growth = height - headerHeight;
      headerHeight = height;
      const focused = document.activeElement;
      if (growth > 0 && focused instanceof HTMLElement && content.contains(focused)) {
        const overflow = focused.getBoundingClientRect().bottom - window.innerHeight;
        // Keep a field in view when a new notice pushes it past the bottom edge.
        if (overflow > 0 && overflow <= growth) {
          window.scrollBy({ top: overflow + 8, behavior: 'instant' });
        }
      }
    };
    const syncLayout = () => {
      if (contentHeight !== content.offsetHeight) {
        contentHeight = content.offsetHeight;
        clampedJumpPosition.current = null;
      }
      updateHeaderHeight();
      syncActiveSection();
    };
    const syncViewport = () => {
      clampedJumpPosition.current = null;
      syncLayout();
    };

    updateHeaderHeight();
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(syncLayout);
    observer?.observe(header);
    observer?.observe(content);
    if (offlineIndicator) observer?.observe(offlineIndicator);
    window.addEventListener('scroll', syncActiveSection, { passive: true });
    window.addEventListener('resize', syncViewport);

    return () => {
      observer?.disconnect();
      window.removeEventListener('scroll', syncActiveSection);
      window.removeEventListener('resize', syncViewport);
      root.style.removeProperty('--settings-header-height');
      root.style.removeProperty('--settings-offline-height');
      root.classList.remove('settings-page-open');
      clampedJumpPosition.current = null;
    };
  }, [loading, loadFailed, offlineIndicatorRef, visibleSectionIds]);

  useLayoutEffect(() => {
    const sidebar = sidebarRef.current;
    const item = sidebar?.querySelector('[aria-current="location"]');
    if (!sidebar || !item) return;

    const revealCurrentItem = () => {
      if (!sidebar.clientHeight || sidebar.scrollHeight <= sidebar.clientHeight) return;

      const { top, bottom } = sidebar.getBoundingClientRect();
      const itemBounds = item.getBoundingClientRect();
      // Scroll within the menu so the document and its focused control stay put.
      if (itemBounds.top < top + 4) sidebar.scrollTop += itemBounds.top - top - 4;
      else if (itemBounds.bottom > bottom - 4) sidebar.scrollTop += itemBounds.bottom - bottom + 4;
    };

    revealCurrentItem();
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(revealCurrentItem);
    observer?.observe(sidebar);
    return () => observer?.disconnect();
  }, [activeSection, loading, loadFailed]);

  useEffect(() => {
    const fetchSettings = async () => {
      setLoading(true);
      setLoadFailed(false);
      setError('');
      try {
        const data = await getUserSettings({ waitForPendingWrites: true });
        resetSettings({
          theme: normalizeTheme(data.theme),
          textSize: data.textSize || DEFAULT_READER_APPEARANCE.textSize,
          textFont: data.textFont || DEFAULT_READER_APPEARANCE.textFont,
          readingUiMode: data.readingUiMode || DEFAULT_READER_UI_MODE,
          readerContentWidth: data.readerContentWidth ?? DEFAULT_READER_APPEARANCE.readerContentWidth,
          readingDensity: data.readingDensity || DEFAULT_READER_APPEARANCE.readingDensity,
          showWordInfoPanel: data.showWordInfoPanel ?? true,
          readerParagraphIndent: data.readerParagraphIndent ?? DEFAULT_READER_APPEARANCE.readerParagraphIndent,
          readerTextAlignment: data.readerTextAlignment || DEFAULT_READER_APPEARANCE.readerTextAlignment,
          leftPanelWidth: data.leftPanelWidth || DEFAULT_READER_APPEARANCE.leftPanelWidth,
          autoTranslateWords: data.autoTranslateWords ?? true,
          autoTranslateOnOpen: data.autoTranslateOnOpen ?? false,
          autoTranslateWordStatus: data.autoTranslateWordStatus || 5,
          srsAutoCreateCards: data.srsAutoCreateCards || 'always',
          pauseOnWordClick: data.pauseOnWordClick ?? false,
          highlightKnownWords: data.highlightKnownWords ?? true,
          readerCharacterShortcutsEnabled: data.readerCharacterShortcutsEnabled ?? true,
          readerStatusMarkersEnabled: data.readerStatusMarkersEnabled ?? false,
          tooltipOnlyForSavedWords: data.tooltipOnlyForSavedWords ?? false,
          sentenceTtsEnabled: data.sentenceTtsEnabled ?? false,
          defaultLanguageId: data.defaultLanguageId || 0,
          translationTargetLanguageCode: data.translationTargetLanguageCode || 'EN',
          wordTranslationProvider: data.wordTranslationProvider || 'deepl',
          wiktionaryRichDisplay: data.wiktionaryRichDisplay ?? false,
          hasWiktionaryAccessToken: data.hasWiktionaryAccessToken ?? false,
          hasDeepLApiKey: data.hasDeepLApiKey ?? false,
          hasAzureTranslatorKey: data.hasAzureTranslatorKey ?? false,
          azureTranslatorRegion: data.azureTranslatorRegion ?? '',
          hasGoogleTranslateApiKey: data.hasGoogleTranslateApiKey ?? false,
          autoAdvanceToNextLesson: data.autoAdvanceToNextLesson ?? false,
          autoAdvanceAudiobookTracks: data.autoAdvanceAudiobookTracks ?? true,
          autoMoveFinishedLessons: data.autoMoveFinishedLessons ?? false,
          showProgressStats: data.showProgressStats ?? true,
          lineSpacing: data.lineSpacing ?? DEFAULT_READER_APPEARANCE.lineSpacing,
          paragraphSpacing: data.paragraphSpacing ?? DEFAULT_READER_APPEARANCE.paragraphSpacing,
          discordReportsAvailable: data.discordReportsAvailable ?? false,
          discordWeeklyReportEnabled: data.discordWeeklyReportEnabled ?? false,
          hasDiscordWebhookUrl: data.hasDiscordWebhookUrl ?? false,
          discordWeeklyReportDayOfWeek: data.discordWeeklyReportDayOfWeek || 'Monday',
          discordWeeklyReportHourLocal: data.discordWeeklyReportHourLocal ?? 8,
          discordTimezoneOffsetMinutes: data.discordTimezoneOffsetMinutes ?? browserTimezoneOffsetMinutes,
          hardcoverSyncEnabled: data.hardcoverSyncEnabled ?? false,
          hasHardcoverApiToken: data.hasHardcoverApiToken ?? false,
          hardcoverLastSyncAt: data.hardcoverLastSyncAt ?? null,
          newsImportEnabled: data.newsImportEnabled ?? false,
          newsArticlesPerFeedPerDay: data.newsArticlesPerFeedPerDay || 3,
          newsDeleteUnreadAfterDays: data.newsDeleteUnreadAfterDays ?? 14,
          aiProvider: normalizeAiProvider(data.aiProvider),
          aiProviders: (data.aiProviders ?? {}) as Record<string, AiProviderConfig>,
          aiProvidersWithApiKey: data.aiProvidersWithApiKey ?? [],
          openRouterReasoningEnabled: data.openRouterReasoningEnabled ?? false,
          openRouterReasoningEffort: data.openRouterReasoningEffort || 'medium',
          openRouterStoryReasoningEnabled: data.openRouterStoryReasoningEnabled ?? false,
          openRouterStoryReasoningEffort: data.openRouterStoryReasoningEffort || 'medium',
          customTranslationPrompt: data.customTranslationPrompt ?? '',
          customExplanationPrompt: data.customExplanationPrompt ?? '',
          customStoryPrompt: data.customStoryPrompt ?? '',
          customSummarizationPrompt: data.customSummarizationPrompt ?? '',
          // Deliberately localStorage, not `data`: minimalHome has no server-side column or DTO
          // field, so the PUT carries it but the API drops it and never echoes it back. Reading
          // `data.minimalHome` here would always yield undefined and silently turn the toggle off.
          // Persisting it server-side (model + migration + DTO) is what would make it sync across
          // devices; until then this is the only store.
          minimalHome: privateStorage.getItem('minimalHome') === 'true'
        });
      } catch (e: unknown) { const err = e as Error;
        setError('Failed to load settings. Please try again later.');
        setLoadFailed(true);
      } finally {
        setLoading(false);
      }
    };

    const fetchLanguages = async () => {
      try {
        const data = await getAllLanguages();
        setLanguages(data || []);
      } catch (e: unknown) { const err = e as Error;
        console.error('Failed to load languages:', err);
      } finally {
        setLoadingLanguages(false);
      }
    };

    const fetchStorageSize = async () => {
      setLoadingStorage(true);
      try {
        const data = await getAudioStorageSize();
        setAudioStorage(data);
      } catch (e: unknown) { const err = e as Error;
        console.error('Failed to load audio storage size:', err);
        setStorageError('Failed to load storage information');
      } finally {
        setLoadingStorage(false);
      }
    };

    const fetchAiProviderCatalog = async () => {
      setAiProviderCatalogError('');
      try {
        setAiProviderCatalog(await api.getAiProviders());
      } catch (e: unknown) {
        setAiProviderCatalog([]);
        setAiProviderCatalogError((e instanceof Error && e.message) || 'Request failed.');
      }
    };

    fetchSettings();
    fetchLanguages();
    fetchStorageSize();
    fetchAiProviderCatalog();
  }, [browserTimezoneOffsetMinutes, reloadKey, resetSettings]);

  const handleChange = (e: React.ChangeEvent<HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement>) => {
    const target = e.target as HTMLInputElement;
    const { name, value, type } = target;
    let processedValue: string | number | boolean = value;
    let delay = SAVE_DELAY_MS.typing;
    if (type === 'checkbox') {
      processedValue = target.checked;
      delay = SAVE_DELAY_MS.choice;
    } else if (type === 'number' || type === 'range' || NUMERIC_FIELDS.has(name)) {
      const parsed = name === 'lineSpacing' || name === 'paragraphSpacing' ? parseFloat(value) : parseInt(value, 10);
      // A half-typed number ("" or "-") would save as 0; keep the saved value until it parses.
      if (isNaN(parsed)) return;
      processedValue = parsed;
    }
    if (type === 'range') delay = SAVE_DELAY_MS.slider;
    else if (type.startsWith('select')) delay = SAVE_DELAY_MS.choice;
    setField(name as SettingKey, processedValue as Settings[SettingKey], delay);
  };

  const resetReadingAppearance = () => {
    const fields = Object.keys(DEFAULT_READER_APPEARANCE) as Array<keyof typeof DEFAULT_READER_APPEARANCE>;
    for (const field of fields) setField(field, DEFAULT_READER_APPEARANCE[field], SAVE_DELAY_MS.choice);
  };

  // The form has no submit button, so Enter doesn't normally submit it. If something ever does,
  // save what is waiting rather than reload the page.
  const handleSubmit = (e: React.FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    void flushSettings();
  };

  // Leaving a field saves its edit straight away rather than after the typing pause; also the
  // status pill's Retry.
  const saveNow = () => {
    void flushSettings();
  };

  const handleSendReportNow = async () => {
    setIsSendingReport(true);
    setReportMessage({ type: '', text: '' });
    try {
      if (!(await flushSettings())) {
        setReportMessage({
          type: 'danger',
          text: "Your latest changes aren't saved yet. Retry the save first."
        });
        return;
      }
      const result = (await sendDiscordReport(reportPeriod, reportPeriod === 'days' ? reportDays : null)) as { message?: string } | null;
      setReportMessage({ type: 'success', text: result?.message || 'Report sent.' });
    } catch (e: unknown) { const err = e as Error;
      setReportMessage({ type: 'danger', text: err.message || 'Failed to send report.' });
    } finally {
      setIsSendingReport(false);
    }
  };

  const handleSetBrowserTimezone = () => {
    const offsetMinutes = -new Date().getTimezoneOffset();
    setField('discordTimezoneOffsetMinutes', offsetMinutes, SAVE_DELAY_MS.choice);
  };

  const handleBackupClick = async () => {
    setIsBackingUp(true);
    setBackupMessage({ type: '', text: '' });
    try {
      const result = (await backupDatabase()) as { message?: string } | null;
      setBackupMessage({ type: 'success', text: result?.message || 'Backup download started.' });
      setTimeout(() => setBackupMessage({ type: '', text: '' }), 5000);
    } catch (e: unknown) { const err = e as Error;
      setBackupMessage({ type: 'danger', text: `Backup failed: ${err.message}` });
    } finally {
      setIsBackingUp(false);
    }
  };

  const handleRestoreFileChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    if (e.target.files && e.target.files.length > 0) {
      setRestoreFile(e.target.files[0]);
      setRestoreMessage({ type: '', text: '' });
    } else {
      setRestoreFile(null);
    }
  };

  const handleRestoreClick = async () => {
    if (!restoreFile) {
      setRestoreMessage({ type: 'warning', text: 'Please select a backup file to restore.' });
      return;
    }
    const confirmation = window.confirm(
      "WARNING: Restoring from this backup will completely overwrite the current database.\n\n" +
      "All data added since this backup was created WILL BE LOST.\n\n" +
      "This action is IRREVERSIBLE.\n\n" +
      "Are you absolutely sure you want to proceed?"
    );
    if (!confirmation) {
      setRestoreMessage({ type: 'info', text: 'Restore cancelled.' });
      return;
    }
    setIsRestoring(true);
    setRestoreMessage({ type: '', text: '' });
    try {
      const result = (await restoreDatabase(restoreFile)) as { message?: string } | null;
      setRestoreMessage({ type: 'success', text: result?.message || 'Database restored successfully. Please refresh or restart the application.' });
      setRestoreFile(null);
      if (fileInputRef.current) fileInputRef.current.value = '';
    } catch (e: unknown) { const err = e as Error;
      setRestoreMessage({ type: 'danger', text: `Restore failed: ${err.message}` });
    } finally {
      setIsRestoring(false);
    }
  };

  const handleResetStatistics = async () => {
    const confirmation = window.confirm(
      "Are you sure you want to reset all your reading and listening statistics?\n\n" +
      "This includes activity history, words read counts, listening time, etc.\n\n" +
      "Your account, books, texts, and learned word statuses will NOT be affected.\n\n" +
      "This action cannot be undone."
    );
    if (!confirmation) {
      setResetStatsMessage({ type: 'info', text: 'Statistics reset cancelled.' });
      return;
    }
    setIsResettingStats(true);
    setResetStatsMessage({ type: '', text: '' });
    try {
      const result = (await resetUserStatistics()) as { message?: string } | null;
      setResetStatsMessage({ type: 'success', text: result?.message || 'Statistics reset successfully.' });
      setTimeout(() => setResetStatsMessage({ type: '', text: '' }), 5000);
    } catch (e: unknown) { const err = e as Error;
      setResetStatsMessage({ type: 'danger', text: `Reset failed: ${err.message}` });
    } finally {
      setIsResettingStats(false);
    }
  };

  const handleTestAiProvider = useCallback(async (provider: string) => {
    setTestingAiProvider(true);
    setAiProviderTestResult(null);
    try {
      // The test reads the saved settings, so a model name still waiting to save goes out first.
      if (!(await flushSettings())) {
        setAiProviderTestResult({
          provider,
          result: {
            success: false,
            message: "Your latest changes aren't saved yet, so the test would use the old ones. Retry the save first."
          }
        });
        return;
      }
      setAiProviderTestResult({ provider, result: await api.testAiProvider(provider) });
    } catch (e: unknown) { const err = e as Error;
      setAiProviderTestResult({ provider, result: { success: false, message: err.message } });
    } finally {
      setTestingAiProvider(false);
    }
  }, [flushSettings]);

  // A field of one provider's settings. The whole provider map is one auto-saved setting: entries
  // are keyed by provider, so a switch to another provider can never land an edit on the wrong one.
  const handleAiProviderConfigChange = (provider: string, field: AiProviderConfigField, value: string) => {
    const current = settings.aiProviders ?? {};
    setField('aiProviders', { ...current, [provider]: { ...current[provider], [field]: value } }, SAVE_DELAY_MS.typing);
  };

  // AI provider keys are write-only secrets like the ones below, one per provider.
  const handleSaveAiApiKey = useCallback(async (provider: string, value: string) => {
    if (!value.trim()) return;
    const saved = await updateUserSettings({ aiApiKeys: { [provider]: value.trim() } });
    applyServerValues({ aiProvidersWithApiKey: saved.aiProvidersWithApiKey ?? [] });
    updateSetting('aiProvidersWithApiKey', saved.aiProvidersWithApiKey ?? []);
  }, [applyServerValues, updateSetting]);

  const handleClearAiApiKey = useCallback(async (provider: string) => {
    const saved = await updateUserSettings({ aiApiKeys: { [provider]: '' } });
    applyServerValues({ aiProvidersWithApiKey: saved.aiProvidersWithApiKey ?? [] });
    updateSetting('aiProvidersWithApiKey', saved.aiProvidersWithApiKey ?? []);
  }, [applyServerValues, updateSetting]);

  const runHardcoverStatusCheck = useCallback(async (seq: number) => {
    setTestingHardcover(true);
    try {
      const result = await getHardcoverStatus();
      if (seq !== hardcoverStatusSeqRef.current) return;
      setHardcoverTestResult(result);
    } catch (e: unknown) {
      if (seq !== hardcoverStatusSeqRef.current) return;
      const err = e as Error;
      setHardcoverTestResult({
        connected: false,
        message: err.message || 'Failed to test Hardcover connection.'
      });
    } finally {
      if (seq === hardcoverStatusSeqRef.current) {
        setTestingHardcover(false);
      }
    }
  }, []);

  const handleTestHardcover = useCallback(async () => {
    const seq = ++hardcoverStatusSeqRef.current;
    setHardcoverTestResult(null);
    setHardcoverSyncMessage({ type: '', text: '' });
    await runHardcoverStatusCheck(seq);
  }, [runHardcoverStatusCheck]);

  // Re-throws so HardcoverSettings keeps the typed token for a retry.
  const handleSaveHardcoverToken = useCallback(async (token: string) => {
    if (!token.trim()) return;
    const seq = ++hardcoverStatusSeqRef.current;
    setHardcoverSyncMessage({ type: '', text: '' });
    setHardcoverTestResult(null);
    setTestingHardcover(false);
    try {
      const saved = await updateUserSettings({ hardcoverApiToken: token.trim() });
      if (seq !== hardcoverStatusSeqRef.current) return;
      applyServerValues({
        hasHardcoverApiToken: saved.hasHardcoverApiToken ?? true,
        hardcoverSyncEnabled: saved.hardcoverSyncEnabled ?? false,
        ...(saved.hardcoverLastSyncAt !== undefined ? { hardcoverLastSyncAt: saved.hardcoverLastSyncAt ?? null } : {})
      });
      updateSetting('hasHardcoverApiToken', saved.hasHardcoverApiToken ?? true);
      updateSetting('hardcoverSyncEnabled', saved.hardcoverSyncEnabled ?? false);
      if (saved.hardcoverLastSyncAt !== undefined) {
        updateSetting('hardcoverLastSyncAt', saved.hardcoverLastSyncAt ?? null);
      }
      setHardcoverSyncMessage({ type: 'success', text: 'Hardcover token saved.' });
    } catch (e: unknown) {
      const err = e as Error;
      if (seq === hardcoverStatusSeqRef.current) {
        setHardcoverSyncMessage({ type: 'danger', text: err.message || 'Failed to save Hardcover token.' });
      }
      throw err;
    }
    // Kick off the status check without delaying onSaveToken resolution so HardcoverSettings
    // clears the password input as soon as saving succeeds.
    void runHardcoverStatusCheck(seq);
  }, [applyServerValues, runHardcoverStatusCheck, updateSetting]);

  const handleClearHardcoverToken = useCallback(async () => {
    if (!window.confirm(
      'Clear your saved Hardcover API token? This will also disable automatic Hardcover progress sync.'
    )) {
      return;
    }
    const seq = ++hardcoverStatusSeqRef.current;
    setClearingHardcoverToken(true);
    setTestingHardcover(false);
    setHardcoverSyncMessage({ type: '', text: '' });
    setHardcoverTestResult(null);
    try {
      await updateUserSettings({ clearHardcoverApiToken: true });
      if (seq !== hardcoverStatusSeqRef.current) return;
      // Clearing the token also turns sync off on the server.
      applyServerValues({
        hasHardcoverApiToken: false,
        hardcoverSyncEnabled: false,
        hardcoverLastSyncAt: null
      });
      updateSetting('hasHardcoverApiToken', false);
      updateSetting('hardcoverSyncEnabled', false);
      updateSetting('hardcoverLastSyncAt', null);
      setHardcoverSyncMessage({ type: 'success', text: 'Hardcover token cleared.' });
    } catch (e: unknown) {
      if (seq !== hardcoverStatusSeqRef.current) return;
      const err = e as Error;
      setHardcoverSyncMessage({ type: 'danger', text: err.message || 'Failed to clear Hardcover token.' });
    } finally {
      if (seq === hardcoverStatusSeqRef.current) {
        setClearingHardcoverToken(false);
      }
    }
  }, [applyServerValues, updateSetting]);

  const syncKeyFlags = useCallback((saved: UserSettingsResponse) => {
    const flags = applyProviderKeyFlags(saved);
    applyServerValues(flags);
    for (const key of Object.keys(flags) as (keyof typeof flags)[]) updateSetting(key, flags[key]);
  }, [applyServerValues, updateSetting]);

  // Write-only provider keys (DeepL/Azure/Google/Wiktionary/Discord). Saved/cleared on their
  // own, never with the other settings; the server returns only the has* booleans. Re-throws so
  // SecretKeyField shows the error and keeps the typed value for a retry.
  const handleSaveProviderKey = useCallback(async (field: string, value: string) => {
    if (!value.trim()) return;
    const saved = await updateUserSettings({ [field]: value.trim() } as UpdateUserSettingsInput);
    syncKeyFlags(saved);
  }, [syncKeyFlags]);

  const handleClearProviderKey = useCallback(async (field: string) => {
    const saved = await updateUserSettings({ [field]: '' } as UpdateUserSettingsInput);
    syncKeyFlags(saved);
  }, [syncKeyFlags]);

  const handleSyncAllHardcover = useCallback(async () => {
    setSyncingHardcover(true);
    setHardcoverSyncMessage({ type: '', text: '' });
    try {
      if (!(await flushSettings())) {
        setHardcoverSyncMessage({
          type: 'danger',
          text: "Your latest changes aren't saved yet, so Hardcover sync would use the old ones. Retry the save first."
        });
        return;
      }

      const result = await syncAllHardcover();
      const results = result?.results ?? [];
      const succeeded = results.filter(r => r.success);
      const failed = results.filter(r => !r.success && !r.skipped);
      const allSkipped = results.length > 0 && results.every(r => r.skipped);
      const baseMessage = result?.message || 'Hardcover sync completed.';

      let alertType: 'success' | 'warning' | 'danger' = 'success';
      let alertText = baseMessage;

      if (failed.length > 0) {
        alertType = succeeded.length > 0 ? 'warning' : 'danger';
        const uniqueDetails = Array.from(
          new Set(
            failed
              .map(r => r.message?.trim())
              .filter((msg): msg is string => Boolean(msg))
          )
        ).slice(0, 2);
        if (uniqueDetails.length > 0 && !baseMessage.includes(uniqueDetails[0])) {
          alertText = `${baseMessage} (${uniqueDetails.join('; ')})`;
        }
      } else if (
        allSkipped ||
        (results.length === 0 && /disabled|not enabled|not configured|skip|no token|missing token/i.test(baseMessage))
      ) {
        alertType = 'warning';
      }

      setHardcoverSyncMessage({ type: alertType, text: alertText });

      try {
        const refreshed = await getUserSettings();
        if (refreshed.hardcoverLastSyncAt) {
          applyServerValues({ hardcoverLastSyncAt: refreshed.hardcoverLastSyncAt });
          updateSetting('hardcoverLastSyncAt', refreshed.hardcoverLastSyncAt);
        }
      } catch (refreshErr: unknown) {
        console.error('Failed to refresh Hardcover last sync timestamp:', refreshErr);
      }
    } catch (e: unknown) {
      const err = e as Error;
      setHardcoverSyncMessage({ type: 'danger', text: err.message || 'Hardcover sync failed.' });
    } finally {
      setSyncingHardcover(false);
    }
  }, [applyServerValues, flushSettings, updateSetting]);

  const scrollToSection = useCallback((id: SectionId) => {
    const section = document.getElementById(`settings-${id}`);
    const heading = document.getElementById(`settings-${id}-heading`);
    if (!section || !heading) return;

    heading.focus({ preventScroll: true });
    section.scrollIntoView?.({ behavior: 'instant', block: 'start' });
    const headerBottom = headerRef.current?.getBoundingClientRect().bottom ?? 0;
    // Keep the requested section selected when the end of the document limits the jump.
    clampedJumpPosition.current = section.getBoundingClientRect().top > headerBottom + 16
      ? window.scrollY : null;
    setActiveSection(id);
    setSectionChoice(null);
  }, []);

  useEffect(() => {
    if (loading || !sectionHash) return;
    const target = visibleSectionIds.find(id => sectionHash === '#settings-' + id);
    if (!target) return;
    const frame = window.requestAnimationFrame(() => scrollToSection(target));
    return () => window.cancelAnimationFrame(frame);
  }, [loading, loadFailed, sectionHash, navigationKey, visibleSectionIds, scrollToSection]);

  if (loading) {
    return (
      <Container className="py-5 text-center">
        <Spinner animation="border" role="status">
          <span className="visually-hidden">Loading settings...</span>
        </Spinner>
      </Container>
    );
  }

  const accountSections = <>
    <SettingsSection id="account">
      {isMultiUser() ? <AccountPreferences /> : <PasswordSettings />}
    </SettingsSection>
    {showOffline && <SettingsSection id="offline"><AccountOfflineSettings /></SettingsSection>}
    {showLearners && <SettingsSection id="learners"><OperatorPanel /></SettingsSection>}
  </>;

  // Account controls are independent. Never expose the preference form for saving unloaded defaults.
  if (loadFailed) {
    return (
      <Container as="main" className="settings-page py-4">
        <h1 className="settings-page-title">Settings</h1>
        <Alert variant="danger">
          <p className="mb-3">{error || 'Failed to load settings. Please try again later.'}</p>
          <Button variant="outline-danger" onClick={() => setReloadKey(k => k + 1)}>
            Try again
          </Button>
        </Alert>
        {isMultiUser() && accountSections}
      </Container>
    );
  }

  return (
    <Container as="main" className="settings-page">
      <header className="settings-header" ref={headerRef} data-save-status={saveStatus}>
        <div className="settings-header-top">
          <h1 className="settings-page-title">Settings</h1>
          <SaveStatus status={saveStatus} error={saveError} onRetry={saveNow} />
        </div>
        <div className="settings-section-picker">
          <Form.Label htmlFor="settings-section">Settings section</Form.Label>
          <Form.Select id="settings-section" value={sectionChoice ?? activeSection}
            onChange={event => setSectionChoice(event.target.value as SectionId)}>
            {visibleSectionIds.map(id => <option key={id} value={id}>{SECTIONS[id].label}</option>)}
          </Form.Select>
          <Button type="button" variant="outline-secondary"
            onClick={() => scrollToSection(sectionChoice ?? activeSection)}>Go</Button>
        </div>
      </header>

      <div className="settings-layout">
        <nav className="settings-sidebar" aria-label="Settings section" ref={sidebarRef}>
          {visibleSectionIds.map(id => (
            <button
              key={id}
              className="settings-sidebar-item"
              aria-current={activeSection === id ? 'location' : undefined}
              onClick={() => scrollToSection(id)}
              type="button"
            >
              <span className="settings-sidebar-icon" aria-hidden="true">{SECTIONS[id].icon}</span>
              {SECTIONS[id].label}
            </button>
          ))}
        </nav>

        <div className="settings-content" ref={contentRef}>
          <Form onSubmit={handleSubmit} onBlur={() => {
            if (saveStatus !== 'error') saveNow();
          }} id="settings-form">
            <SettingsSection id="appearance">
              <AppearanceSettings settings={settings as Settings} handleChange={handleChange}
                setReaderContentWidth={width => setField('readerContentWidth', width, SAVE_DELAY_MS.slider)}
                resetReadingAppearance={resetReadingAppearance} />
            </SettingsSection>

            <SettingsSection id="reading">
              <ReadingSettings
                settings={settings as Settings}
                handleChange={handleChange}
                languages={languages as Array<{ languageId: number; name: string; code?: string | null }>}
                loadingLanguages={loadingLanguages}
                onSaveProviderKey={handleSaveProviderKey}
                onClearProviderKey={handleClearProviderKey}
              />
            </SettingsSection>

            <SettingsSection id="navigation">
              <NavigationSettings settings={settings as Settings} handleChange={handleChange} />
            </SettingsSection>

            <SettingsSection id="news">
              <NewsFeedSettings
                settings={settings as Settings}
                handleChange={handleChange}
                languages={languages as Array<{ languageId: number; name: string }>}
              />
            </SettingsSection>

            <SettingsSection id="ai">
              <AiProviderSettings
                settings={settings as Settings}
                handleChange={handleChange}
                providers={aiProviderCatalog}
                providersError={aiProviderCatalogError}
                onProviderConfigChange={handleAiProviderConfigChange}
                onSaveApiKey={handleSaveAiApiKey}
                onClearApiKey={handleClearAiApiKey}
                testingConnection={testingAiProvider}
                testResult={aiProviderTestResult}
                onTestConnection={handleTestAiProvider}
                saveNow={flushSettings}
              />
              <AiPromptSettings
                settings={settings as Settings}
                onChange={(field, value) => setField(field, value, SAVE_DELAY_MS.typing)}
              />
            </SettingsSection>

            {showDiscordSection && (
              <SettingsSection id="discord">
                <DiscordSettings
                  settings={settings as Settings}
                  handleChange={handleChange}
                  onSaveProviderKey={handleSaveProviderKey}
                  onClearProviderKey={handleClearProviderKey}
                  onSetBrowserTimezone={handleSetBrowserTimezone}
                  reportPeriod={reportPeriod}
                  setReportPeriod={setReportPeriod}
                  reportDays={reportDays}
                  setReportDays={setReportDays}
                  isSendingReport={isSendingReport}
                  reportMessage={reportMessage}
                  onSendReportNow={handleSendReportNow}
                />
              </SettingsSection>
            )}

            <SettingsSection id="hardcover">
              <HardcoverSettings
                settings={settings as Settings}
                handleChange={handleChange}
                testingHardcover={testingHardcover}
                clearingHardcoverToken={clearingHardcoverToken}
                hardcoverTestResult={hardcoverTestResult}
                syncingHardcover={syncingHardcover}
                hardcoverSyncMessage={hardcoverSyncMessage}
                onTestConnection={handleTestHardcover}
                onSaveToken={handleSaveHardcoverToken}
                onClearToken={handleClearHardcoverToken}
                onSyncAll={handleSyncAllHardcover}
              />
            </SettingsSection>
          </Form>

          <SettingsSection id="mpv">
            <MpvSettings />
          </SettingsSection>

          {accountSections}

          <SettingsSection id="data">
            {isMultiUser() && can('personal-backup') && <PersonalBackupSettings />}
            {!isMultiUser() && <BrowserPreparation />}
            <DataManagementSettings
              audioStorage={audioStorage}
              loadingStorage={loadingStorage}
              storageError={storageError}
              isBackingUp={isBackingUp}
              backupMessage={backupMessage}
              onBackupClick={handleBackupClick}
              restoreFile={restoreFile}
              isRestoring={isRestoring}
              restoreMessage={restoreMessage}
              onRestoreFileChange={handleRestoreFileChange}
              onRestoreClick={handleRestoreClick}
              fileInputRef={fileInputRef}
              isResettingStats={isResettingStats}
              resetStatsMessage={resetStatsMessage}
              onResetStatistics={handleResetStatistics}
            />
          </SettingsSection>
        </div>
      </div>
    </Container>
  );
};

export default UserSettings;
