import { fetchApi, fetchApiDownload } from './client';
import type { ResponseOf } from '../fetchApi';
import { enqueueIfOffline, isOfflineQueued } from '../offline/enqueueIfOffline';
import type { WordEditVersion } from '../offline/syncQueue';
import { lowercaseLookupTerm } from '../readerText';
import { clearLanguageVocabularyCache, invalidateLanguageVocabularyCache } from '../readerLanguageVocabularyCache';

export type Word = ResponseOf<'/api/Words/{id}', 'get'>;
export type WordsByLanguage = ResponseOf<'/api/Words/language/{languageId}', 'get'>;
export type PaginatedWordsByLanguage = ResponseOf<
  '/api/Words/language/{languageId}/paginated',
  'get'
>;

let latestEditMs = 0;

// Keep closely spaced intents in local order. Capture the time before an
// asynchronous translation, a failed send, or offline replay can delay it.
export function wordEditTime(): string {
  const now = Date.now();
  latestEditMs = now > latestEditMs || now < latestEditMs - 1_000 ? now : latestEditMs + 1;
  return new Date(latestEditMs).toISOString();
}

function wordEditVersion(options: WordEditVersion = {}): WordEditVersion {
  const { clientUpdatedAt = wordEditTime(), statusUpdatedAt, translationUpdatedAt, expectedRevision, translationOnly } = options;
  return {
    clientUpdatedAt,
    ...(translationOnly ? { translationOnly } : {}),
    ...(statusUpdatedAt !== undefined ? { statusUpdatedAt } : {}),
    ...(translationUpdatedAt !== undefined ? { translationUpdatedAt } : {}),
    ...(expectedRevision !== undefined ? { expectedRevision } : {}),
  };
}

export const createWord = async (
  textId: number | string,
  term: string,
  status: number | string,
  translation: string | null | undefined,
  sentence: string | null = null,
  options: WordEditVersion & { queueOnly?: boolean } = {}
): Promise<unknown> => {
  try {
    const payload = {
      textId: parseInt(String(textId), 10),
      term: term.trim(),
      status: parseInt(String(status), 10),
      ...(translation != null ? { translation } : {}),
      replaceExisting: true,
      sentence,
      ...wordEditVersion(options),
    };

    // Offline replay: createWord is one of the three mutations the offline
    // queue knows how to replay. We persist textId in the queued payload so
    // the server can recover languageId at replay time — sending textId=0
    // (the previous default) would fail validation on the server and trap
    // the op in the queue forever.
    const result = await enqueueIfOffline(
      { type: 'wordCreate', payload },
      () => fetchApi('/words', {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json; charset=utf-8'
        },
        body: JSON.stringify(payload)
      }),
      options.expectedRevision === undefined ? `wordCreate:${payload.textId}:${payload.term}` : undefined,
      options
    );
    // A queued create has no server ID yet. Keep it addressable by term in the
    // reader; subsequent saves upsert the same term instead of PUTting a fake ID.
    if (isOfflineQueued(result)) {
      return { ...payload, wordId: 0, offline: true, queuedOp: result.queuedOp };
    }
    clearLanguageVocabularyCache();
    return result;
  } catch (error) {
    console.error('Error in createWord:', error);
    throw error;
  }
};

type WordUpdateOptions = WordEditVersion &
  ({ textId: number | string; sentence: string } | { textId?: never; sentence?: never });

export const updateWord = async (
  wordId: number | string,
  status: number | string,
  translation: string | null | undefined,
  options?: WordUpdateOptions
): Promise<unknown> => {
  try {
    if (!wordId) throw new Error('Word ID is required');
    if (!status) throw new Error('Word status is required');

    const payload = {
      status,
      ...(translation != null ? { translation } : {}),
      ...(options?.textId !== undefined ? { textId: Number(options.textId), sentence: options.sentence } : {}),
      ...wordEditVersion(options),
    };

    // Persist the complete edit; omitted translations remain unchanged.
    const result = await enqueueIfOffline(
      {
        type: 'wordStatusUpdate',
        payload: { ...payload, wordId: parseInt(String(wordId), 10), status: parseInt(String(status), 10) },
      },
      () => fetchApi(`/words/${wordId}`, {
        method: 'PUT',
        body: JSON.stringify(payload)
      }),
      options?.expectedRevision === undefined ? `wordStatus:${wordId}` : undefined
    );
    if (!isOfflineQueued(result)) {
      clearLanguageVocabularyCache();
    }
    return result;
  } catch (error) {
    console.error('Error in updateWord:', error);
    throw error;
  }
};

export const deleteWord = async (wordId: number | string): Promise<unknown> => {
  try {
    if (!wordId) throw new Error('Word ID is required');
    const result = await fetchApi(`/words/${wordId}`, {
      method: 'DELETE'
    });
    clearLanguageVocabularyCache();
    return result;
  } catch (error) {
    console.error('Error in deleteWord:', error);
    throw error;
  }
};

// Fetches words for a specific language, with optional filtering and sorting
export const getWordsByLanguage = (
  languageId: number | string,
  statusFilter: Array<number | string> = [],
  sortBy: string = 'term_asc',
  searchTerm: string = ''
): Promise<WordsByLanguage> => {
  const params = new URLSearchParams();
  if (statusFilter && statusFilter.length > 0) {
    params.append('status', statusFilter.join(','));
  }
  if (sortBy) {
    params.append('sortBy', sortBy);
  }
  if (searchTerm && searchTerm.trim() !== '') {
    params.append('searchTerm', searchTerm.trim());
  }
  const queryString = params.toString();
  const endpoint = `/words/language/${languageId}${queryString ? `?${queryString}` : ''}`;
  return fetchApi<WordsByLanguage>(endpoint);
};

// Fetches paginated words for a specific language
export const getPaginatedWordsByLanguage = (
  languageId: number | string,
  page: number = 1,
  pageSize: number = 20,
  statusFilter: Array<number | string> = [],
  sortBy: string = 'term_asc',
  searchTerm: string = '',
  includeSentences: boolean = false
): Promise<PaginatedWordsByLanguage> => {
  const params = new URLSearchParams();
  params.append('page', String(page));
  params.append('pageSize', String(pageSize));
  if (includeSentences) params.append('includeSentences', 'true');

  if (statusFilter && statusFilter.length > 0) {
    params.append('status', statusFilter.join(','));
  }
  if (sortBy) {
    params.append('sortBy', sortBy);
  }
  if (searchTerm && searchTerm.trim() !== '') {
    params.append('searchTerm', searchTerm.trim());
  }
  const queryString = params.toString();
  const endpoint = `/words/language/${languageId}/paginated${queryString ? `?${queryString}` : ''}`;
  return fetchApi<PaginatedWordsByLanguage>(endpoint);
};

// Triggers CSV export for words, with optional filtering
export const exportWordsCsv = (
  languageId: number | string | null = null,
  statusFilter: Array<number | string> = [],
  format: 'simple' | 'context' | 'anki' = 'simple'
): Promise<{ blob: Blob; filename: string }> => {
  const params = new URLSearchParams();
  if (format !== 'simple') params.set('format', format);
  if (languageId) {
    params.append('languageId', String(languageId));
  }
  if (statusFilter && statusFilter.length > 0) {
    params.append('status', statusFilter.join(','));
  }
  const queryString = params.toString();
  const endpoint = `/words/export${queryString ? `?${queryString}` : ''}`;
  return fetchApiDownload(endpoint);
};

/**
 * Add a batch of terms and their translations to the database.
 */
// `status` (1-5, Known when left out) is for words not saved yet: new ones, and the status-0 rows
// linking a text leaves.
export type BatchTerm = { term: string; translation: string; status?: number; sentence?: string };

export type AddTermsBatchOptions = {
  // Leave the status of saved words alone and only fill in their translation. Otherwise a saved
  // word below Known is raised to Known.
  keepExistingStatus?: boolean;
  exampleTextId?: number;
};

// `words` holds the batch's words as now stored (see mergeSavedWords).
export type AddTermsBatchResult = ResponseOf<'/api/Words/batch', 'post'>;

export const addTermsBatch = async (
  languageId: number | string,
  terms: BatchTerm[],
  options: AddTermsBatchOptions = {}
): Promise<AddTermsBatchResult> => {
  try {
    const result = await fetchApi<AddTermsBatchResult>('/words/batch', {
      method: 'POST',
      body: JSON.stringify({ languageId, terms, ...options })
    });
    invalidateLanguageVocabularyCache(languageId);
    return result;
  } catch (error) {
    console.error('Batch add terms failed:', error);
    throw error;
  }
};

// A language's word list (GET words/language) with the rows a batch save returned put in place of
// the ones they supersede, matched by id or by term the way the reader looks words up, so the
// reader need not download the whole language again after saving a few words.
export const mergeSavedWords = (words: Word[], saved: Word[], languageCode?: string | null): Word[] => {
  if (saved.length === 0) return words;
  const savedIds = new Set(saved.map((w) => w.wordId));
  const savedTerms = new Set(saved.flatMap((w) => (w.term ? [lowercaseLookupTerm(w.term, languageCode)] : [])));
  const kept = words.filter((w) => !savedIds.has(w.wordId) && !(w.term && savedTerms.has(lowercaseLookupTerm(w.term, languageCode))));
  return [...kept, ...saved];
};

// A language's word list with the fetched rows it doesn't have yet, matched by id or by term like
// mergeSavedWords. Rows it already has are kept: the fetch may have been read before a save that
// has since been merged in, and the word linker only adds rows, it never changes existing ones.
export const addMissingWords = (words: Word[], fetched: Word[], languageCode?: string | null): Word[] => {
  const ids = new Set(words.map((w) => w.wordId));
  const terms = new Set(words.flatMap((w) => (w.term ? [lowercaseLookupTerm(w.term, languageCode)] : [])));
  const missing = fetched.filter((w) => !ids.has(w.wordId) && !(w.term && terms.has(lowercaseLookupTerm(w.term, languageCode))));
  return missing.length === 0 ? words : [...words, ...missing];
};
