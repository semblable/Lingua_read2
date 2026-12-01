import { beforeEach, describe, expect, test, vi } from 'vitest';
import {
  clearLanguageVocabularyCache,
  getCachedLanguageVocabulary,
  invalidateLanguageVocabularyCache,
  setCachedLanguageVocabulary,
  vocabularyCacheGeneration,
} from '../utils/readerLanguageVocabularyCache';
import { notifyOfflineEvent, offlineSessionRevision, subscribeOfflineEvent } from '../utils/offline/events';

describe('readerLanguageVocabularyCache', () => {
  beforeEach(() => {
    clearLanguageVocabularyCache();
  });

  test('stores and retrieves cached vocabulary for matching session revision', () => {
    const rev = offlineSessionRevision();
    const words = [{ wordId: 1, term: 'hola', status: 3, translation: 'hello' }];
    setCachedLanguageVocabulary(5, '"words-v1-u-5-unsorted-abc"', words, rev);

    expect(getCachedLanguageVocabulary(5, rev)).toEqual({
      etag: '"words-v1-u-5-unsorted-abc"',
      words,
    });
    expect(getCachedLanguageVocabulary('5', rev)).toEqual({
      etag: '"words-v1-u-5-unsorted-abc"',
      words,
    });
  });

  test('ignores missing or blank ETags and stale session revisions', () => {
    const rev = offlineSessionRevision();
    const words = [{ wordId: 1, term: 'bonjour', status: 2 }];

    setCachedLanguageVocabulary(2, '', words, rev);
    setCachedLanguageVocabulary(2, '   ', words, rev);
    expect(getCachedLanguageVocabulary(2, rev)).toBeNull();

    setCachedLanguageVocabulary(2, '"etag-1"', words, rev);
    expect(getCachedLanguageVocabulary(2, rev + 1)).toBeNull();
    // Stale read also purges the old-revision entry.
    expect(getCachedLanguageVocabulary(2, rev)).toBeNull();

    // Writing under an outdated revision is rejected.
    setCachedLanguageVocabulary(2, '"etag-old"', words, rev - 1);
    expect(getCachedLanguageVocabulary(2, rev)).toBeNull();
  });

  test('evicts the least recently used language when exceeding 8 languages', () => {
    const rev = offlineSessionRevision();
    for (let id = 1; id <= 8; id++) {
      setCachedLanguageVocabulary(id, `"etag-${id}"`, [{ wordId: id, term: `w${id}`, status: 1 }], rev);
    }
    // Touch language 1 so language 2 becomes least recently used.
    expect(getCachedLanguageVocabulary(1, rev)?.etag).toBe('"etag-1"');

    setCachedLanguageVocabulary(9, '"etag-9"', [{ wordId: 9, term: 'w9', status: 1 }], rev);

    expect(getCachedLanguageVocabulary(1, rev)?.etag).toBe('"etag-1"');
    expect(getCachedLanguageVocabulary(2, rev)).toBeNull();
    expect(getCachedLanguageVocabulary(9, rev)?.etag).toBe('"etag-9"');
  });

  test('wipes all entries on session-ended offline event and explicit clear', () => {
    const rev = offlineSessionRevision();
    setCachedLanguageVocabulary(3, '"etag-3"', [{ wordId: 1, term: 'ciao', status: 5 }], rev);
    expect(getCachedLanguageVocabulary(3, rev)).not.toBeNull();

    notifyOfflineEvent('session-ended');
    expect(getCachedLanguageVocabulary(3, offlineSessionRevision())).toBeNull();
    expect(getCachedLanguageVocabulary(3, rev)).toBeNull();

    const nextRev = offlineSessionRevision();
    setCachedLanguageVocabulary(3, '"etag-new"', [{ wordId: 2, term: 'grazie', status: 4 }], nextRev);
    clearLanguageVocabularyCache();
    expect(getCachedLanguageVocabulary(3, nextRev)).toBeNull();
  });

  test('notifyOfflineEvent increments sessionRevision once synchronously without async self-echo', async () => {
    const revBefore = offlineSessionRevision();
    notifyOfflineEvent('session-ended');
    const revAfter = offlineSessionRevision();
    expect(revAfter).toBe(revBefore + 1);

    await Promise.resolve();
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(offlineSessionRevision()).toBe(revAfter);
  });

  test('subscribeOfflineEvent handles duplicate listener references and idempotent unsubscribe cleanly', () => {
    const fn = vi.fn();
    const stop1 = subscribeOfflineEvent('sync-complete', fn);
    const stop2 = subscribeOfflineEvent('sync-complete', fn);

    stop1();
    stop1(); // idempotent second call must not drop stop2's subscription
    notifyOfflineEvent('sync-complete');
    expect(fn).toHaveBeenCalledTimes(1);

    stop2();
    notifyOfflineEvent('sync-complete');
    expect(fn).toHaveBeenCalledTimes(1);
  });

  test('invalidateLanguageVocabularyCache evicts only the target language and bumps generation', () => {
    const rev = offlineSessionRevision();
    const genBefore = vocabularyCacheGeneration();
    setCachedLanguageVocabulary(1, '"etag-1"', [{ wordId: 1, term: 'uno', status: 2 }], rev);
    setCachedLanguageVocabulary(2, '"etag-2"', [{ wordId: 2, term: 'dos', status: 3 }], rev);

    invalidateLanguageVocabularyCache(1);

    expect(vocabularyCacheGeneration()).toBe(genBefore + 1);
    expect(getCachedLanguageVocabulary(1, rev)).toBeNull();
    expect(getCachedLanguageVocabulary(2, rev)?.etag).toBe('"etag-2"');

    // Empty or nullish languageId clears all entries and bumps generation again.
    invalidateLanguageVocabularyCache(null);
    expect(vocabularyCacheGeneration()).toBe(genBefore + 2);
    expect(getCachedLanguageVocabulary(2, rev)).toBeNull();
  });

  test('setCachedLanguageVocabulary rejects writes with a stale expectedGeneration', () => {
    const rev = offlineSessionRevision();
    const capturedGen = vocabularyCacheGeneration();

    clearLanguageVocabularyCache();
    setCachedLanguageVocabulary(4, '"etag-stale"', [{ wordId: 4, term: 'quatre', status: 1 }], rev, capturedGen);
    expect(getCachedLanguageVocabulary(4, rev)).toBeNull();

    const afterClearGen = vocabularyCacheGeneration();
    invalidateLanguageVocabularyCache(4);
    setCachedLanguageVocabulary(4, '"etag-stale-2"', [{ wordId: 4, term: 'quatre', status: 1 }], rev, afterClearGen);
    expect(getCachedLanguageVocabulary(4, rev)).toBeNull();

    const currentGen = vocabularyCacheGeneration();
    setCachedLanguageVocabulary(4, '"etag-fresh"', [{ wordId: 4, term: 'quatre', status: 1 }], rev, currentGen);
    expect(getCachedLanguageVocabulary(4, rev)?.etag).toBe('"etag-fresh"');
  });

  test('sync-complete event clears the language vocabulary cache', () => {
    const rev = offlineSessionRevision();
    setCachedLanguageVocabulary(7, '"etag-7"', [{ wordId: 7, term: 'siete', status: 4 }], rev);
    expect(getCachedLanguageVocabulary(7, rev)).not.toBeNull();

    notifyOfflineEvent('sync-complete');
    expect(getCachedLanguageVocabulary(7, rev)).toBeNull();
  });

  test('BroadcastChannel fan-out still invokes subsequent session-ended listeners when an earlier listener throws', async () => {
    const channels: Array<{ onmessage: ((event: MessageEvent) => void) | null; close: ReturnType<typeof vi.fn> }> = [];
    class FakeBroadcastChannel {
      onmessage: ((event: MessageEvent) => void) | null = null;
      postMessage = vi.fn();
      close = vi.fn();
      constructor() {
        channels.push(this);
      }
    }

    vi.resetModules();
    vi.stubGlobal('BroadcastChannel', FakeBroadcastChannel);
    const errorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});

    try {
      const freshEvents = await import('../utils/offline/events');
      const trailingListener = vi.fn();
      const stopThrowing = freshEvents.subscribeOfflineEvent('session-ended', () => {
        throw new Error('listener boom');
      });
      const freshCache = await import('../utils/readerLanguageVocabularyCache');
      const stopTrailing = freshEvents.subscribeOfflineEvent('session-ended', trailingListener);

      const rev = freshEvents.offlineSessionRevision();
      freshCache.setCachedLanguageVocabulary(8, '"etag-8"', [{ wordId: 8, term: 'ocho', status: 3 }], rev);
      expect(freshCache.getCachedLanguageVocabulary(8, rev)).not.toBeNull();

      const subscriberChannel = channels[0];
      expect(subscriberChannel?.onmessage).toBeTypeOf('function');
      subscriberChannel.onmessage?.({
        data: { type: 'session-ended', sender: 'other-tab' },
      } as MessageEvent);

      expect(errorSpy).toHaveBeenCalledWith('Offline event listener failed:', expect.any(Error));
      expect(trailingListener).toHaveBeenCalledTimes(1);
      expect(freshCache.getCachedLanguageVocabulary(8, freshEvents.offlineSessionRevision())).toBeNull();

      stopThrowing();
      stopTrailing();
    } finally {
      errorSpy.mockRestore();
      vi.unstubAllGlobals();
      vi.resetModules();
    }
  });
});
