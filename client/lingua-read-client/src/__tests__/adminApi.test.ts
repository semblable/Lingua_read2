import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { restoreDatabase } from '../utils/api/admin';
import { ApiError } from '../utils/api/client';
import { offlineSessionRevision } from '../utils/offline/events';
import {
  clearLanguageVocabularyCache,
  getCachedLanguageVocabulary,
  setCachedLanguageVocabulary,
  vocabularyCacheGeneration,
} from '../utils/readerLanguageVocabularyCache';

describe('restoreDatabase', () => {
  const originalFetch = global.fetch;
  const originalCaches = globalThis.caches;
  let cacheKeysMock: ReturnType<typeof vi.fn>;
  let cacheDeleteMock: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    vi.restoreAllMocks();
    localStorage.clear();
    clearLanguageVocabularyCache();
    cacheKeysMock = vi.fn().mockResolvedValue(['lr-text-content', 'lr-reader-language']);
    cacheDeleteMock = vi.fn().mockResolvedValue(true);
    Object.defineProperty(globalThis, 'caches', {
      configurable: true,
      value: {
        keys: cacheKeysMock,
        delete: cacheDeleteMock,
      },
    });
  });

  afterEach(() => {
    localStorage.clear();
    global.fetch = originalFetch;
    if (originalCaches === undefined) {
      delete (globalThis as { caches?: CacheStorage }).caches;
    } else {
      Object.defineProperty(globalThis, 'caches', {
        configurable: true,
        value: originalCaches,
      });
    }
  });

  test('clears reader vocabulary, sentence progress, and Cache Storage offline caches on 200 OK', async () => {
    const rev = offlineSessionRevision();
    setCachedLanguageVocabulary(3, '"etag-pre-restore"', [{ wordId: 1, term: 'uno', status: 2 }], rev);
    localStorage.setItem('linguaReadSentenceProgress:1', JSON.stringify({ currentSegmentIndex: 2 }));
    const genBefore = vocabularyCacheGeneration();

    global.fetch = vi.fn().mockResolvedValue(
      new Response(JSON.stringify({ message: 'Database restored.' }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      })
    ) as unknown as typeof fetch;

    const file = new File(['backup-bytes'], 'backup.sql', { type: 'application/octet-stream' });
    const result = await restoreDatabase(file);

    expect(result).toEqual({ message: 'Database restored.' });
    expect(vocabularyCacheGeneration()).toBe(genBefore + 1);
    expect(getCachedLanguageVocabulary(3, rev)).toBeNull();
    expect(localStorage.getItem('linguaReadSentenceProgress:1')).toBeNull();
    expect(cacheKeysMock).toHaveBeenCalledTimes(1);
    expect(cacheDeleteMock).toHaveBeenCalledWith('lr-text-content');
    expect(cacheDeleteMock).toHaveBeenCalledWith('lr-reader-language');
  });

  test('still resolves and clears in-memory caches when Cache Storage fails', async () => {
    const rev = offlineSessionRevision();
    setCachedLanguageVocabulary(3, '"etag-pre-restore"', [{ wordId: 1, term: 'uno', status: 2 }], rev);
    cacheKeysMock.mockRejectedValueOnce(new Error('CacheStorage unavailable'));

    global.fetch = vi.fn().mockResolvedValue(
      new Response(JSON.stringify({ message: 'Database restored.' }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      })
    ) as unknown as typeof fetch;

    const file = new File(['backup-bytes'], 'backup.sql', { type: 'application/octet-stream' });
    await expect(restoreDatabase(file)).resolves.toEqual({ message: 'Database restored.' });
    expect(getCachedLanguageVocabulary(3, rev)).toBeNull();
  });

  test('rejects with ApiError and preserves caches when restore fails', async () => {
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => {});
    try {
      const rev = offlineSessionRevision();
      setCachedLanguageVocabulary(3, '"etag-keep"', [{ wordId: 1, term: 'uno', status: 2 }], rev);
      const genBefore = vocabularyCacheGeneration();

      global.fetch = vi.fn().mockResolvedValue(
        new Response(JSON.stringify({ message: 'Invalid backup archive.' }), {
          status: 500,
          headers: { 'Content-Type': 'application/json' },
        })
      ) as unknown as typeof fetch;

      const file = new File(['bad-bytes'], 'bad.sql', { type: 'application/octet-stream' });
      let caught: unknown;
      try {
        await restoreDatabase(file);
      } catch (err) {
        caught = err;
      }
      expect(caught).toBeInstanceOf(ApiError);
      expect(caught).toMatchObject({
        status: 500,
        message: 'Invalid backup archive.',
      });

      expect(vocabularyCacheGeneration()).toBe(genBefore);
      expect(getCachedLanguageVocabulary(3, rev)?.etag).toBe('"etag-keep"');
      expect(cacheKeysMock).not.toHaveBeenCalled();
      expect(cacheDeleteMock).not.toHaveBeenCalled();
    } finally {
      consoleError.mockRestore();
    }
  });
});
