import { describe, test, expect, vi, beforeEach } from 'vitest';

// Mock the API client the production handlers import. The wordStatusUpdate
// handler must send a status-only PUT (no `translation` key) so an offline
// replay never overwrites the saved translation with an empty string.
vi.mock('../utils/api/client', () => ({
  fetchApi: vi.fn().mockResolvedValue(undefined),
}));

import { fetchApi } from '../utils/api/client';
import { productionSyncHandlers } from '../utils/offline/handlers';
import { offlineSessionRevision } from '../utils/offline/events';
import {
  clearLanguageVocabularyCache,
  getCachedLanguageVocabulary,
  setCachedLanguageVocabulary,
  vocabularyCacheGeneration,
} from '../utils/readerLanguageVocabularyCache';

test('listening replay keeps the original event ID and fractional lesson exposure', async () => {
  vi.clearAllMocks();
  const payload = { languageId: 21, durationSeconds: 10, clientEventId: 'saved-playback-id',
    lesson: { textId: 802, sourceRevision: 'A'.repeat(64), playedSeconds: 15, audioDurationSeconds: 300 } };
  await productionSyncHandlers.logListening({ type: 'logListening', payload });
  expect(vi.mocked(fetchApi).mock.calls[0][0]).toBe('/activity/logListening');
  expect(JSON.parse(String(vi.mocked(fetchApi).mock.calls[0][1]?.body))).toEqual(payload);
});

describe('productionSyncHandlers.sentenceRead', () => {
  test('preserves stored Unicode text and indices without recounting on replay', async () => {
    vi.clearAllMocks();
    const payload = {
      textId: 44,
      currentSegmentIndex: 2,
      segments: [
        { segmentIndex: 0, segmentText: '我爱读书。你呢？' },
        { segmentIndex: 1, segmentText: 'one\u00a0two\u202fthree\u3000four' },
        { segmentIndex: 2, segmentText: '... !!!' },
      ],
    };
    await productionSyncHandlers.sentenceRead({ type: 'sentenceRead', payload });
    const [url, options] = vi.mocked(fetchApi).mock.calls[0];
    expect(url).toBe('/activity/logSentenceRead');
    expect(options?.method).toBe('POST');
    expect(JSON.parse(String(options?.body))).toEqual(payload);
  });
});

describe('productionSyncHandlers.wordStatusUpdate', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  test('sends a status-only PUT at the recorded queue time without a translation field', async () => {
    const enqueuedAt = Date.parse('2026-09-19T08:00:00.000Z');
    await productionSyncHandlers.wordStatusUpdate({
      type: 'wordStatusUpdate',
      payload: { wordId: 5, status: 3 },
      enqueuedAt,
    });

    const mockFetch = vi.mocked(fetchApi);
    expect(mockFetch).toHaveBeenCalledTimes(1);

    const [url, options] = mockFetch.mock.calls[0];
    expect(url).toBe('/words/5');
    expect(options?.method).toBe('PUT');

    const body = JSON.parse(String(options?.body));
    expect(body).toEqual({ status: 3, clientUpdatedAt: new Date(enqueuedAt).toISOString() });
    expect(body).not.toHaveProperty('translation');
  });
});

describe('productionSyncHandlers.srsReview', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  test('replays the stored event id, review time and time zone verbatim', async () => {
    await productionSyncHandlers.srsReview({
      type: 'srsReview',
      payload: { cardId: 7, grade: 2, clientEventId: 'evt-1', reviewedAt: '2026-09-19T08:00:00.000Z',
        timezoneOffsetMinutes: 120, timeZoneId: 'Europe/Warsaw' },
    });

    const [url, options] = vi.mocked(fetchApi).mock.calls[0];
    expect(url).toBe('/srs/review?timezoneOffsetMinutes=120&timeZoneId=Europe%2FWarsaw');
    expect(options?.method).toBe('POST');
    expect(JSON.parse(String(options?.body))).toEqual({
      srsCardReviewId: 7,
      grade: 2,
      clientEventId: 'evt-1',
      reviewedAt: '2026-09-19T08:00:00.000Z',
    });
  });

  test('still replays grades queued by older builds without those fields', async () => {
    await productionSyncHandlers.srsReview({ type: 'srsReview', payload: { cardId: 7, grade: 0 } });

    const [url, options] = vi.mocked(fetchApi).mock.calls[0];
    expect(url).toBe('/srs/review?timezoneOffsetMinutes=0');
    const body = JSON.parse(String(options?.body));
    expect(body).toEqual({ srsCardReviewId: 7, grade: 0 });
    expect(body).not.toHaveProperty('durationMs');
  });

  test('forwards durationMs when present and omits it when undefined', async () => {
    await productionSyncHandlers.srsReview({
      type: 'srsReview',
      payload: {
        cardId: 7,
        grade: 2,
        clientEventId: 'evt-dur',
        reviewedAt: '2026-09-19T08:00:00.000Z',
        timezoneOffsetMinutes: 60,
        durationMs: 4200,
      },
    });

    const [, withDurationOptions] = vi.mocked(fetchApi).mock.calls[0];
    expect(JSON.parse(String(withDurationOptions?.body))).toEqual({
      srsCardReviewId: 7,
      grade: 2,
      clientEventId: 'evt-dur',
      reviewedAt: '2026-09-19T08:00:00.000Z',
      durationMs: 4200,
    });

    await productionSyncHandlers.srsReview({
      type: 'srsReview',
      payload: {
        cardId: 8,
        grade: 3,
        clientEventId: 'evt-nodur',
        reviewedAt: '2026-09-19T08:05:00.000Z',
        timezoneOffsetMinutes: 60,
        durationMs: undefined,
      },
    });

    const [, withoutDurationOptions] = vi.mocked(fetchApi).mock.calls[1];
    const withoutDurationBody = JSON.parse(String(withoutDurationOptions?.body));
    expect(withoutDurationBody).toEqual({
      srsCardReviewId: 8,
      grade: 3,
      clientEventId: 'evt-nodur',
      reviewedAt: '2026-09-19T08:05:00.000Z',
    });
    expect(withoutDurationBody).not.toHaveProperty('durationMs');
  });
});

describe('productionSyncHandlers.bookmarkSet', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  test('replays the stored toggle time verbatim, so a late drain loses to a newer toggle', async () => {
    await productionSyncHandlers.bookmarkSet({
      type: 'bookmarkSet',
      payload: { textId: 12, sentenceIndex: 4, bookmarked: false, clientUpdatedAt: '2026-09-22T08:00:00.000Z' },
    });

    const [url, options] = vi.mocked(fetchApi).mock.calls[0];
    expect(url).toBe('/bookmarks/12/4');
    expect(options?.method).toBe('PUT');
    expect(JSON.parse(String(options?.body))).toEqual({
      bookmarked: false,
      clientUpdatedAt: '2026-09-22T08:00:00.000Z',
    });
  });
});

describe('productionSyncHandlers vocabulary cache invalidation', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(fetchApi).mockResolvedValue(undefined);
    clearLanguageVocabularyCache();
  });

  test('srsReview, wordStatusUpdate, and wordCreate clear the vocabulary cache immediately on replay success', async () => {
    const rev = offlineSessionRevision();

    setCachedLanguageVocabulary(1, '"etag-1"', [{ wordId: 1, term: 'uno', status: 2 }], rev);
    const genAfterSeed1 = vocabularyCacheGeneration();
    await productionSyncHandlers.srsReview({
      type: 'srsReview',
      payload: { cardId: 7, grade: 2, clientEventId: 'evt-cache-1', reviewedAt: '2026-09-19T08:00:00.000Z', timezoneOffsetMinutes: 0 },
    });
    expect(vocabularyCacheGeneration()).toBe(genAfterSeed1 + 1);
    expect(getCachedLanguageVocabulary(1, rev)).toBeNull();

    setCachedLanguageVocabulary(1, '"etag-2"', [{ wordId: 1, term: 'uno', status: 3 }], rev);
    const genAfterSeed2 = vocabularyCacheGeneration();
    await productionSyncHandlers.wordStatusUpdate({
      type: 'wordStatusUpdate',
      payload: { wordId: 5, status: 3 },
      enqueuedAt: Date.parse('2026-09-19T08:00:00.000Z'),
    });
    expect(vocabularyCacheGeneration()).toBe(genAfterSeed2 + 1);
    expect(getCachedLanguageVocabulary(1, rev)).toBeNull();

    setCachedLanguageVocabulary(1, '"etag-3"', [{ wordId: 1, term: 'uno', status: 4 }], rev);
    const genAfterSeed3 = vocabularyCacheGeneration();
    await productionSyncHandlers.wordCreate({
      type: 'wordCreate',
      payload: { textId: 10, term: 'dos', status: 1 },
      enqueuedAt: Date.parse('2026-09-19T08:00:00.000Z'),
    });
    expect(vocabularyCacheGeneration()).toBe(genAfterSeed3 + 1);
    expect(getCachedLanguageVocabulary(1, rev)).toBeNull();
  });

  test('rejected replay does not clear the vocabulary cache', async () => {
    const rev = offlineSessionRevision();
    setCachedLanguageVocabulary(1, '"etag-keep"', [{ wordId: 1, term: 'uno', status: 2 }], rev);
    const genBefore = vocabularyCacheGeneration();
    vi.mocked(fetchApi).mockRejectedValueOnce({ status: 500 });

    await expect(
      productionSyncHandlers.wordStatusUpdate({
        type: 'wordStatusUpdate',
        payload: { wordId: 5, status: 3 },
        enqueuedAt: Date.parse('2026-09-19T08:00:00.000Z'),
      })
    ).rejects.toEqual({ status: 500 });

    expect(vocabularyCacheGeneration()).toBe(genBefore);
    expect(getCachedLanguageVocabulary(1, rev)?.etag).toBe('"etag-keep"');
  });
});
