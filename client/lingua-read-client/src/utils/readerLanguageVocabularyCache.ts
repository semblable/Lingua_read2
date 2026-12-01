import type { Word } from './api/words';
import { offlineSessionRevision, subscribeOfflineEvent } from './offline/events';

const MAX_CACHED_LANGUAGES = 8;

type CachedLanguageVocabularyEntry = {
  etag: string;
  words: Word[];
  sessionRevision: number;
};

const languageVocabularyCache = new Map<string, CachedLanguageVocabularyEntry>();

export function clearLanguageVocabularyCache(): void {
  languageVocabularyCache.clear();
}

subscribeOfflineEvent('session-ended', () => {
  clearLanguageVocabularyCache();
});

export function getCachedLanguageVocabulary(
  languageId: number | string,
  sessionRevision: number
): { etag: string; words: Word[] } | null {
  const key = String(languageId);
  const entry = languageVocabularyCache.get(key);
  if (!entry) return null;
  if (entry.sessionRevision !== sessionRevision) {
    languageVocabularyCache.delete(key);
    return null;
  }
  // Touch entry on read for LRU ordering.
  languageVocabularyCache.delete(key);
  languageVocabularyCache.set(key, entry);
  return { etag: entry.etag, words: entry.words };
}

export function setCachedLanguageVocabulary(
  languageId: number | string,
  etag: string | null | undefined,
  words: Word[],
  sessionRevision: number
): void {
  const normalizedEtag = etag?.trim();
  if (!normalizedEtag || sessionRevision !== offlineSessionRevision()) return;
  const key = String(languageId);
  languageVocabularyCache.delete(key);
  languageVocabularyCache.set(key, {
    etag: normalizedEtag,
    words,
    sessionRevision,
  });
  while (languageVocabularyCache.size > MAX_CACHED_LANGUAGES) {
    const oldestKey = languageVocabularyCache.keys().next().value;
    if (oldestKey === undefined) break;
    languageVocabularyCache.delete(oldestKey);
  }
}
