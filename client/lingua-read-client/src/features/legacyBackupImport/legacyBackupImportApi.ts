import { API_URL } from '../../utils/api/client';
import {
  accountAbortSignal,
  accountHeaders,
  checkSessionResponse,
  isMultiUser,
  protocol
} from '../../utils/accountSession';

export type LegacyBackupCounts = {
  books: number;
  texts: number;
  words: number;
  wordTranslations: number;
  srsCards: number;
  srsReviewLogs: number;
  srsPhrases: number;
  srsNamedDecks: number;
  srsSavedSearches: number;
  srsDeckSettings: number;
  srsDeckStudyEntries: number;
  folders: number;
  tags: number;
  goals: number;
  goalPeriods: number;
  activities: number;
  lessonStudyEvents: number;
  bookmarks: number;
  sentenceProgresses: number;
  languageStatistics: number;
};

export type LegacyBackupMappedLanguage = {
  sourceLanguageId: number;
  sourceCode: string;
  sourceName: string;
  targetLanguageId: number;
  targetCode: string;
  targetName: string;
  wordCount: number;
  textCount: number;
  bookCount: number;
};

export type LegacyBackupMissingLanguage = {
  sourceLanguageId: number;
  sourceCode: string;
  sourceName: string;
  wordCount: number;
  textCount: number;
  bookCount: number;
};

export type LegacyBackupFixesSummary = {
  duplicateTranslationsFixed: number;
  collidingTagsMerged: number;
  blankTagsRemoved: number;
  legacyTermsRekeyed: number;
  sm2CardsToUpgrade: number;
  textsToRelink: number;
  droppedAudioLessons: number;
  droppedBookCovers: number;
  droppedImageBlocks: number;
  droppedNewsPhotos: number;
  droppedEncryptedSecrets: boolean;
};

export type LegacyBackupPreviewResponse = {
  previewId: string;
  sha256: string;
  expiresAt: string;
  canImport: boolean;
  backupLatestMigration: string | null;
  blockers: string[];
  warnings: string[];
  counts: LegacyBackupCounts;
  mappedLanguages: LegacyBackupMappedLanguage[];
  missingLanguages: LegacyBackupMissingLanguage[];
  fixes: LegacyBackupFixesSummary;
};

export type LegacyBackupImportSummary = {
  counts: LegacyBackupCounts;
  fixes: LegacyBackupFixesSummary;
  sm2CardsUpgraded: number;
  textsQueuedForRelink: number;
};

export type LegacyBackupJobResponse = {
  jobId: string;
  status: 'queued' | 'running' | 'completed' | 'failed';
  stage: string;
  createdAt: string;
  updatedAt: string;
  error: string | null;
  summary: LegacyBackupImportSummary | null;
};

export class LegacyBackupApiError extends Error {
  readonly status: number;
  readonly code?: string;

  constructor(message: string, status: number, code?: string) {
    super(message);
    this.name = 'LegacyBackupApiError';
    this.status = status;
    this.code = code;
  }
}

async function parseResponse<T>(response: Response): Promise<T> {
  if (isMultiUser() && response.status === 403) {
    window.dispatchEvent(new Event('linguaread:recheck'));
  }
  if (isMultiUser() && (response.status === 502 || response.status === 504)) {
    window.dispatchEvent(new Event('linguaread:unavailable'));
  }
  const result = await response.json().catch(() => null);
  checkSessionResponse(response.status, result);
  if (!response.ok) {
    const code = typeof result?.code === 'string' ? result.code : undefined;
    const message =
      result?.message ||
      (response.status === 413
        ? 'This backup file is larger than the 29 MB upload limit.'
        : response.status === 429
          ? 'Another import is currently running. Please retry in a moment.'
          : 'Could not process the backup file. Check the file and try again.');
    throw new LegacyBackupApiError(message, response.status, code);
  }
  return result as T;
}

async function sendRequest(url: string, init: RequestInit): Promise<Response> {
  const signal = init.signal ?? accountAbortSignal();
  try {
    return await fetch(url, {
      ...init,
      credentials: 'same-origin',
      cache: 'no-store',
      signal
    });
  } catch (error) {
    if (isMultiUser() && !signal?.aborted && error instanceof TypeError) {
      window.dispatchEvent(new Event('linguaread:unavailable'));
    }
    throw error;
  }
}

export async function previewLegacyBackup(file: File): Promise<LegacyBackupPreviewResponse> {
  const formData = new FormData();
  formData.append('backupFile', file);
  const headers = {
    ...protocol,
    ...accountHeaders(true),
    'X-Requested-With': 'XMLHttpRequest'
  };
  const response = await sendRequest(`${API_URL}/legacy-backup-import/preview`, {
    method: 'POST',
    headers,
    body: formData
  });
  return parseResponse<LegacyBackupPreviewResponse>(response);
}

export async function commitLegacyBackup(
  previewId: string,
  sha256: string
): Promise<LegacyBackupJobResponse> {
  const headers = {
    ...protocol,
    ...accountHeaders(true),
    'Content-Type': 'application/json',
    'X-Requested-With': 'XMLHttpRequest'
  };
  const response = await sendRequest(`${API_URL}/legacy-backup-import/commit`, {
    method: 'POST',
    headers,
    body: JSON.stringify({ previewId, sha256 })
  });
  return parseResponse<LegacyBackupJobResponse>(response);
}

export async function getLegacyBackupJob(jobId: string): Promise<LegacyBackupJobResponse> {
  const headers = {
    ...protocol,
    ...accountHeaders(false),
    'X-Requested-With': 'XMLHttpRequest'
  };
  const response = await sendRequest(`${API_URL}/legacy-backup-import/jobs/${encodeURIComponent(jobId)}`, {
    method: 'GET',
    headers
  });
  return parseResponse<LegacyBackupJobResponse>(response);
}
