import { fetchApi } from './client';
import type { ResponseOf, RequestBodyOf } from '../fetchApi';
import { enqueueIfOffline } from '../offline/enqueueIfOffline';
import { newClientEventId } from '../offline/clientEventId';
import { listPending, removePending } from '../offline/syncQueue';
import { isOfflineAccountSession } from '../accountSession';
import { deviceTimeZoneId, srsTimeQuery, tzOffsetMinutes as tzOffset } from '../timezone';
import type { SrsExampleSentenceDisplay } from './settings';
import { clearLanguageVocabularyCache, invalidateLanguageVocabularyCache } from '../readerLanguageVocabularyCache';

export type SrsDueCards = ResponseOf<'/api/Srs/due', 'get'>;
export type SrsStats = ResponseOf<'/api/Srs/stats', 'get'>;
export type SrsForecast = ResponseOf<'/api/Srs/forecast', 'get'>;
export type SrsHeatmap = ResponseOf<'/api/Srs/heatmap', 'get'>;
export type SrsAnalytics = ResponseOf<'/api/Srs/analytics', 'get'>;
export type SrsStories = ResponseOf<'/api/Srs/stories', 'get'>;
export type SrsPhrases = ResponseOf<'/api/Srs/phrases/{wordId}', 'get'>;
export type SrsStoryGenerationResult = ResponseOf<'/api/Srs/story-generate', 'post'>;
export type SrsReviewResult = ResponseOf<'/api/Srs/review', 'post'>;
export type SrsSuspendResult = Omit<ResponseOf<'/api/Srs/suspend/{cardId}', 'post'>, 'replacementCard'> & {
  replacementCard?: SrsDueCards[number] | null;
};
export type SrsSuspendedCards = ResponseOf<'/api/Srs/suspended', 'get'>;
export type SrsDeckSettings = ResponseOf<'/api/Srs/decks/{languageId}/settings', 'get'>;
export type SrsDeckSettingsUpdate = Omit<
  RequestBodyOf<'/api/Srs/decks/{languageId}/settings', 'put'>, 'exampleSentenceDisplay'
> & {
  // Null clears the override. The generated nullable enum $ref omits null.
  exampleSentenceDisplay?: SrsExampleSentenceDisplay | null;
};
export type SrsDetailedStats = ResponseOf<'/api/Srs/stats/detailed', 'get'>;
export type SrsCardInfo = ResponseOf<'/api/Srs/cards/{cardId}/info', 'get'>;
export type SrsScheduleRepair = RequestBodyOf<'/api/Srs/cards/{cardId}/schedule', 'post'>;
export type SrsDeckSummary = ResponseOf<'/api/Srs/decks', 'get'>[number];
export type SrsDeckCardsPage = ResponseOf<'/api/Srs/decks/{languageId}/cards', 'get'>;
export type SrsDeckCardRow = NonNullable<SrsDeckCardsPage['items']>[number];
export type SrsCardPatchResult = ResponseOf<'/api/Srs/cards/{cardId}', 'patch'>;
export type SrsDeckSavedTermsPage = ResponseOf<'/api/Srs/decks/{languageId}/terms', 'get'>;
export type SrsDeckSavedTerm = NonNullable<SrsDeckSavedTermsPage['items']>[number];
export type SrsCreateDeckCardRequest = RequestBodyOf<'/api/Srs/decks/{languageId}/cards', 'post'>;
export type SrsCreateDeckCardResult = ResponseOf<'/api/Srs/decks/{languageId}/cards', 'post'>;
export type SrsBulkCardActionRequest = RequestBodyOf<'/api/Srs/decks/{languageId}/cards/bulk', 'post'>;
export type SrsBulkCardActionResult = ResponseOf<'/api/Srs/decks/{languageId}/cards/bulk', 'post'>;
export type SrsBulkUndoResult = ResponseOf<'/api/Srs/decks/{languageId}/cards/bulk/{operationId}/undo', 'post'>;
export type SrsSimulationRequest = RequestBodyOf<'/api/Srs/stats/simulate', 'post'>;
export type SrsSimulationResult = ResponseOf<'/api/Srs/stats/simulate', 'post'>;

// The zone identifies the offset at each study-day boundary. The current
// offset remains available to servers and clients that only support offsets.
const srsUrl = (path: string, params?: URLSearchParams): string => `/srs/${path}?${srsTimeQuery(params)}`;

export type SrsDueFilters = {
  deckId?: number;
  status?: Array<number | string>;
  onlyOneTarget?: boolean;
  limit?: number;
};

export const getSrsDueCards = async (
  languageId: number | string | null = null,
  { status, onlyOneTarget = false, limit = 50, deckId }: SrsDueFilters = {}
): Promise<SrsDueCards> => {
  const params = new URLSearchParams();
  if (languageId) params.append('languageId', String(languageId));
  if (deckId != null) params.set('deckId', String(deckId));
  if (status && status.length > 0) params.append('status', status.join(','));
  if (onlyOneTarget) params.append('onlyOneTarget', 'true');
  params.append('limit', String(limit));
  const cards = await fetchApi<SrsDueCards>(srsUrl('due', params));
  if (!isOfflineAccountSession()) return cards;
  const graded = new Set((await listPending()).flatMap(op => op.type === 'srsReview' ? [op.payload.cardId] : []));
  return cards.filter(card => card.srsCardReviewId == null || !graded.has(card.srsCardReviewId));
};

/** Either the server's result, or a grade that is waiting in the offline queue. */
export type SrsSubmitResult =
  | { queued: false; clientEventId: string; result: SrsReviewResult }
  | { queued: true; clientEventId: string };

export type SubmitSrsReviewOptions = {
  durationMs?: number;
  schedulingRevision?: number;
};

export const submitSrsReview = async (
  srsCardReviewId: number | string,
  grade: number | string,
  options?: SubmitSrsReviewOptions
): Promise<SrsSubmitResult> => {
  const cardId = parseInt(String(srsCardReviewId), 10);
  const gradeNum = parseInt(String(grade), 10);
  // The id makes a replay idempotent server-side; reviewedAt and the offset let a
  // replay be scheduled from when the card was actually reviewed.
  const clientEventId = newClientEventId();
  const reviewedAt = new Date().toISOString();
  const timezoneOffsetMinutes = tzOffset();
  const timeZoneId = deviceTimeZoneId();
  const timeParams = srsTimeQuery(new URLSearchParams(), timezoneOffsetMinutes, timeZoneId ?? null);
  const review = {
    grade: gradeNum, clientEventId, reviewedAt,
    durationMs: options?.durationMs,
    schedulingRevision: options?.schedulingRevision,
  };
  // Wrapped for offline replay: a network failure enqueues the grade for
  // later submission, lets the UI advance to the next card, and the queue
  // drains on reconnect. Application errors (4xx/5xx) still throw.
  const response = await enqueueIfOffline<SrsReviewResult>(
    { type: 'srsReview', payload: { cardId, ...review, timezoneOffsetMinutes, timeZoneId } },
    () => fetchApi<SrsReviewResult>(`/srs/review?${timeParams}`, {
      method: 'POST',
      body: JSON.stringify({ srsCardReviewId: cardId, ...review })
    })
  );
  if (response && typeof response === 'object' && 'offline' in response) {
    return { queued: true, clientEventId };
  }
  clearLanguageVocabularyCache();
  return { queued: false, clientEventId, result: response as SrsReviewResult };
};

export const repairSrsCardSchedule = (cardId: number, payload: SrsScheduleRepair): Promise<SrsCardInfo> =>
  fetchApi<SrsCardInfo>(srsUrl(`cards/${cardId}/schedule`), { method: 'POST', body: JSON.stringify(payload) });

export const mineSentence = async (
  wordId: number | string,
  sentence: string,
  textId: number | string | null = null,
  textTitle: string | null = null
): Promise<unknown> => {
  return await fetchApi('/srs/mine', {
    method: 'POST',
    body: JSON.stringify({ wordId, sentence, textId, textTitle })
  });
};

export const getSrsPhrases = async (wordId: number | string): Promise<SrsPhrases> => {
  return await fetchApi<SrsPhrases>(`/srs/phrases/${wordId}`);
};

export const deleteSrsPhrase = async (phraseId: number | string): Promise<unknown> => {
  return await fetchApi(`/srs/phrases/${phraseId}`, {
    method: 'DELETE'
  });
};

export const getSrsStats = async (
  languageId: number | string | null = null
): Promise<SrsStats> => {
  const params = new URLSearchParams();
  if (languageId) params.append('languageId', String(languageId));
  return await fetchApi<SrsStats>(srsUrl('stats', params));
};

export type SrsDeckCardFilters = {
  deckId?: number;
  search?: string;
  stage?: string[];
  availability?: string;
  tags?: string[];
  flag?: string;
  leech?: boolean;
  missingTranslation?: boolean;
  exampleState?: string;
  sortBy?: string;
  page?: number;
  pageSize?: number;
};

export const getSrsDecks = async (signal?: AbortSignal): Promise<SrsDeckSummary[]> => {
  return await fetchApi<SrsDeckSummary[]>(srsUrl('decks'), { signal });
};

export const getSrsDeckCards = async (
  languageId: number | string,
  filters: SrsDeckCardFilters = {},
  signal?: AbortSignal
): Promise<SrsDeckCardsPage> => {
  const params = new URLSearchParams();
  if (filters.deckId != null) params.set('deckId', String(filters.deckId));
  if (filters.search?.trim()) params.set('search', filters.search.trim());
  if (filters.stage && filters.stage.length > 0) params.set('stage', filters.stage.join(','));
  if (filters.availability) params.set('availability', filters.availability);
  if (filters.tags && filters.tags.length > 0) params.set('tags', filters.tags.join(','));
  if (filters.flag) params.set('flag', filters.flag);
  if (filters.leech) params.set('leech', 'true');
  if (filters.missingTranslation) params.set('missingTranslation', 'true');
  if (filters.exampleState) params.set('exampleState', filters.exampleState);
  if (filters.sortBy) params.set('sortBy', filters.sortBy);
  if (filters.page && filters.page > 1) params.set('page', String(filters.page));
  if (filters.pageSize) params.set('pageSize', String(filters.pageSize));
  return await fetchApi<SrsDeckCardsPage>(srsUrl(`decks/${languageId}/cards`, params), { signal });
};

export type SrsDeckSavedTermsFilters = {
  search?: string;
  onlyWithoutCard?: boolean;
  page?: number;
  pageSize?: number;
};

export const getSrsDeckSavedTerms = async (
  languageId: number | string,
  filters: SrsDeckSavedTermsFilters = {},
  signal?: AbortSignal
): Promise<SrsDeckSavedTermsPage> => {
  const params = new URLSearchParams();
  if (filters.search?.trim()) params.set('search', filters.search.trim());
  if (filters.onlyWithoutCard) params.set('onlyWithoutCard', 'true');
  if (filters.page && filters.page > 1) params.set('page', String(filters.page));
  if (filters.pageSize) params.set('pageSize', String(filters.pageSize));
  const query = params.toString();
  return await fetchApi<SrsDeckSavedTermsPage>(
    `/srs/decks/${languageId}/terms${query ? `?${query}` : ''}`,
    { signal }
  );
};

export const createSrsDeckCard = async (
  languageId: number | string,
  payload: SrsCreateDeckCardRequest
): Promise<SrsCreateDeckCardResult> => {
  const result = await fetchApi<SrsCreateDeckCardResult>(srsUrl(`decks/${languageId}/cards`), {
    method: 'POST',
    body: JSON.stringify(payload),
  });
  if (result.created || result.wordCreated) {
    invalidateLanguageVocabularyCache(languageId);
  }
  return result;
};

export const bulkUpdateSrsDeckCards = async (
  languageId: number | string,
  payload: SrsBulkCardActionRequest
): Promise<SrsBulkCardActionResult> => {
  const result = await fetchApi<SrsBulkCardActionResult>(`/srs/decks/${languageId}/cards/bulk`, {
    method: 'POST',
    body: JSON.stringify(payload),
  });
  if ((payload.action === 'remove' || payload.action === 'restore') && (result.affectedCount ?? 0) > 0) {
    await invalidateDueQueueCache(languageId);
  }
  return result;
};

export const undoBulkSrsDeckCards = async (
  languageId: number | string,
  operationId: string
): Promise<SrsBulkUndoResult> => {
  const result = await fetchApi<SrsBulkUndoResult>(
    `/srs/decks/${languageId}/cards/bulk/${encodeURIComponent(operationId)}/undo`,
    { method: 'POST' }
  );
  if ((result.action === 'remove' || result.action === 'restore') && (result.undoneCount ?? 0) > 0) {
    await invalidateDueQueueCache(languageId);
  }
  return result;
};

async function invalidateDueQueueCache(languageId: number | string): Promise<void> {
  try {
    if (typeof caches === 'undefined' || !await caches.has('lr-srs-due')) return;
    const cache = await caches.open('lr-srs-due');
    const requests = await cache.keys();
    await Promise.all(requests.filter(request => {
      const cachedLanguageId = new URL(request.url).searchParams.get('languageId');
      return !cachedLanguageId || cachedLanguageId === String(languageId);
    }).map(request => cache.delete(request)));
  } catch {
    // The operation has been saved even if the browser blocks access to its cache.
  }
}

export const getSrsDeckSettings = (languageId: number): Promise<SrsDeckSettings> =>
  fetchApi<SrsDeckSettings>(srsUrl(`decks/${languageId}/settings`));

export const updateSrsDeckSettings = (
  languageId: number, settings: SrsDeckSettingsUpdate
): Promise<SrsDeckSettings> =>
  fetchApi<SrsDeckSettings>(srsUrl(`decks/${languageId}/settings`), {
    method: 'PUT',
    body: JSON.stringify(settings),
  });

/**
 * Reverts one review: by its log id (from the review response), or by the
 * clientEventId it was submitted with, for a grade that was queued offline and
 * has synced since (so the client never saw its log id).
 */
export const undoSrsReview = async (
  review: { srsReviewLogId: number } | { clientEventId: string }
): Promise<unknown> => {
  const result = await fetchApi(srsUrl('undo'), {
    method: 'POST',
    body: JSON.stringify(review)
  });
  clearLanguageVocabularyCache();
  return result;
};

/** Drops a grade still waiting in the offline queue. Returns false if it already synced. */
export const cancelQueuedSrsReview = async (clientEventId: string): Promise<boolean> => {
  const removed = await removePending(
    (op) => op.type === 'srsReview' && op.payload.clientEventId === clientEventId
  );
  return removed > 0;
};

export const getSrsForecast = async (
  languageId: number | string | null = null,
  days: number = 14
): Promise<SrsForecast> => {
  const params = new URLSearchParams();
  if (languageId) params.append('languageId', String(languageId));
  params.append('days', String(days));
  return await fetchApi<SrsForecast>(srsUrl('forecast', params));
};

export type SuspendSrsCardOptions = {
  deckId?: number;
  replaceNew?: boolean;
  status?: Array<number | string>;
  onlyOneTarget?: boolean;
  excludeCardIds?: number[];
};

export const suspendSrsCard = async (
  cardId: number | string,
  options?: SuspendSrsCardOptions
): Promise<SrsSuspendResult> => {
  if (!options?.replaceNew) {
    return await fetchApi<SrsSuspendResult>(`/srs/suspend/${cardId}`, { method: 'POST' });
  }
  return await fetchApi<SrsSuspendResult>(srsUrl(`suspend/${cardId}`), {
    method: 'POST',
    body: JSON.stringify({
      replaceNew: true,
      deckId: options.deckId,
      status: options.status?.length ? options.status.join(',') : undefined,
      onlyOneTarget: options.onlyOneTarget ?? false,
      excludeCardIds: options.excludeCardIds ?? [],
    }),
  });
};

export const unsuspendSrsCard = async (cardId: number | string): Promise<unknown> => {
  return await fetchApi(`/srs/unsuspend/${cardId}`, { method: 'POST' });
};

/** Cards suspended by hand or as leeches; they stay out of review until unsuspended. */
export const getSrsSuspendedCards = async (
  languageId: number | string | null = null
): Promise<SrsSuspendedCards> => {
  const params = new URLSearchParams();
  if (languageId) params.append('languageId', String(languageId));
  const queryString = params.toString();
  return await fetchApi<SrsSuspendedCards>(`/srs/suspended${queryString ? `?${queryString}` : ''}`);
};

export const burySrsCard = async (cardId: number | string): Promise<unknown> => {
  return await fetchApi(srsUrl(`bury/${cardId}`), { method: 'POST' });
};

export type UpdateSrsCardInput = {
  flag?: number | string | null;
  /** Comma-separated, as stored on the card. */
  tags?: RequestBodyOf<'/api/Srs/cards/{cardId}', 'patch'>['tags'];
  addTags?: string[];
  removeTags?: string[];
};

export const updateSrsCard = async (
  cardId: number | string,
  { flag, tags, addTags, removeTags }: UpdateSrsCardInput = {}
): Promise<SrsCardPatchResult> => {
  const body: Record<string, unknown> = {};
  if (flag !== undefined) body.flag = flag;
  if (tags !== undefined) body.tags = tags;
  if (addTags !== undefined) body.addTags = addTags;
  if (removeTags !== undefined) body.removeTags = removeTags;
  return await fetchApi<SrsCardPatchResult>(`/srs/cards/${cardId}`, {
    method: 'PATCH',
    body: JSON.stringify(body)
  });
};

export const getSrsHeatmap = async (
  days: number = 365,
  languageId: number | string | null = null,
  year: number | null = null
): Promise<SrsHeatmap> => {
  const params = new URLSearchParams();
  params.append('days', String(days));
  if (languageId !== null && languageId !== undefined && languageId !== '' && languageId !== 'all') {
    params.append('languageId', String(languageId));
  }
  if (year !== null && year !== undefined) {
    params.append('year', String(year));
  }
  return await fetchApi<SrsHeatmap>(srsUrl('heatmap', params));
};

export type GetSrsDetailedStatsOptions = {
  languageId?: number | string | null;
  range?: string;
  heatmapYear?: number | null;
};

export const getSrsDetailedStats = async ({
  languageId,
  range,
  heatmapYear
}: GetSrsDetailedStatsOptions = {}): Promise<SrsDetailedStats> => {
  const params = new URLSearchParams();
  if (languageId !== null && languageId !== undefined && languageId !== '' && languageId !== 'all') {
    params.append('languageId', String(languageId));
  }
  if (range) {
    params.append('range', range);
  }
  if (heatmapYear !== null && heatmapYear !== undefined) {
    params.append('heatmapYear', String(heatmapYear));
  }
  return await fetchApi<SrsDetailedStats>(srsUrl('stats/detailed', params));
};

export const getSrsCardInfo = async (cardId: number | string, signal?: AbortSignal): Promise<SrsCardInfo> => {
  return await fetchApi<SrsCardInfo>(srsUrl(`cards/${cardId}/info`), { signal });
};

export const getSrsCardInfoByWord = async (wordId: number | string): Promise<SrsCardInfo> => {
  return await fetchApi<SrsCardInfo>(srsUrl(`words/${wordId}/card-info`));
};

export const simulateSrsWorkload = async (
  request: SrsSimulationRequest
): Promise<SrsSimulationResult> => {
  return await fetchApi<SrsSimulationResult>(srsUrl('stats/simulate'), {
    method: 'POST',
    body: JSON.stringify({
      ...request,
      timezoneOffsetMinutes: tzOffset()
    })
  });
};

export const getSrsAnalytics = async (
  languageId: number | string | null = null
): Promise<SrsAnalytics> => {
  const params = new URLSearchParams();
  if (languageId) params.append('languageId', String(languageId));
  return await fetchApi<SrsAnalytics>(srsUrl('analytics', params));
};

export const getSrsStories = async (
  languageId: number | string | null = null
): Promise<SrsStories> => {
  const params = new URLSearchParams();
  if (languageId) params.append('languageId', String(languageId));
  const queryString = params.toString();
  return await fetchApi<SrsStories>(`/srs/stories${queryString ? `?${queryString}` : ''}`);
};

export const applySrsReadingCredit = async (wordId: number | string): Promise<unknown> => {
  return await fetchApi(srsUrl(`reading-credit/${wordId}`), { method: 'POST' });
};

// SRS Micro-Context Generation API
export type GenerateSrsStoryOptions = {
  maxWords?: number;
  status?: Array<number | string>;
  cardType?: string;
};

export const generateSrsStory = async (
  languageId: number | string,
  { maxWords, status, cardType }: GenerateSrsStoryOptions = {}
): Promise<SrsStoryGenerationResult> => {
  try {
    const payload = { languageId, maxWords, status: status?.join(','), cardType };
    return await fetchApi<SrsStoryGenerationResult>(srsUrl('story-generate'), {
      method: 'POST',
      body: JSON.stringify(payload)
    });
  } catch (error) {
    console.error('SRS micro-context generation failed:', error);
    throw error;
  }
};
