import 'fake-indexeddb/auto';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { accountSession, lockedContext, modeKey, sessionEvent, offlineLeaseKey } from '../utils/accountSession';
import { prepareAccountBrowser } from '../utils/accountBootstrap';
import { clearAll, drain, enqueue, readLegacyQueue } from '../utils/offline/syncQueue';
import { OFFLINE_ACCOUNT_KEY, LAST_AUTH_USER_KEY } from '../utils/storage';
import { acknowledgeAudioPosition } from '../utils/legacyAudioPositions';

const profile = { accountMode: 'shared-local' as const, isAuthenticated: true, sessionContext: 'a', userId: 'owner' };

describe('legacy browser preparation', () => {
  afterEach(async () => {
    vi.unstubAllGlobals();
    localStorage.clear();
    await clearAll();
  });

  it('keeps unsynced operations and stops legacy offline fallback before mounting a profile', async () => {
    localStorage.setItem(OFFLINE_ACCOUNT_KEY, 'old');
    const operation = { type: 'srsReview' as const, payload: { grade: 1, cardId: 7, clientEventId: 'event' } };
    const original = await enqueue(operation);
    await expect(prepareAccountBrowser(profile)).rejects.toThrow('unsynced work');
    await expect(enqueue(operation)).rejects.toThrow('Offline study');
    const srsReview = vi.fn();
    expect(await drain({ srsReview } as unknown as Parameters<typeof drain>[0])).toEqual({ attempted: 0, succeeded: 0, failed: 0 });
    expect(srsReview).not.toHaveBeenCalled();
    await clearAll();
    expect(await readLegacyQueue()).toEqual([original]);
    expect(localStorage.getItem(OFFLINE_ACCOUNT_KEY)).toBeNull();
    expect(localStorage.getItem(modeKey)).toBe('shared-local');
    expect(accountSession()).toBeUndefined();
  });

  it('keeps browser-only bookmarks and unconfirmed sign-out locked', async () => {
    localStorage.setItem('linguaReadBookmarks', '{"1":[4]}');
    await expect(prepareAccountBrowser(profile)).rejects.toThrow('unsynced work');
    expect(localStorage.getItem('linguaReadBookmarks')).toBe('{"1":[4]}');
    localStorage.setItem(lockedContext, 'a');
    await expect(prepareAccountBrowser(profile)).rejects.toThrow('Sign-out');
    expect(accountSession()).toBeUndefined();
  });

  it('backs up unconfirmed audiobook and online lesson positions before exposing any profile', async () => {
    const positions = [
      ['audioPos:book:37', '{"position":187,"trackId":45,"trackIndex":2,"timestamp":1000}'],
      ['audioPos:lesson:owner:44', '{"position":21,"trackId":"lesson-audio","trackIndex":0,"timestamp":2000}'],
    ];
    for (const [key, raw] of positions) localStorage.setItem(key, raw);

    await expect(prepareAccountBrowser(profile)).rejects.toThrow('unsynced work');
    for (const [key, raw] of positions) expect(localStorage.getItem(key)).toBe(raw);
    expect(await readLegacyQueue()).toEqual([]);
    expect(accountSession()).toBeUndefined();
    const snapshots = await new Promise<unknown[]>((resolve, reject) => {
      const request = indexedDB.open('lingua-read-legacy-recovery');
      request.onerror = () => reject(request.error);
      request.onsuccess = () => {
        const db = request.result;
        const read = db.transaction('snapshots').objectStore('snapshots').getAll();
        read.onsuccess = () => { db.close(); resolve(read.result); };
        read.onerror = () => { db.close(); reject(read.error); };
      };
    });
    expect(snapshots).toContainEqual({ queue: [], positions, bookmarks: null, bookmarkAnchors: null });
  });

  it('does not replay a new legacy edit against another installation with the same owner ID', async () => {
    localStorage.setItem(LAST_AUTH_USER_KEY, 'owner');
    localStorage.setItem('linguaReadLegacyInstallation', 'first');
    const original = await enqueue({ type: 'srsReview', payload: { grade: 1, cardId: 1 } });
    expect(original.origin).toEqual({ owner: 'owner', installation: 'first', version: 1 });
    localStorage.setItem('linguaReadLegacyInstallation', 'second');
    const srsReview = vi.fn();
    const result = await drain({ srsReview } as unknown as Parameters<typeof drain>[0]);
    expect(result.failed).toBe(1);
    expect(srsReview).not.toHaveBeenCalled();
    expect(await readLegacyQueue()).toEqual([original]);
  });

  it('retains a pending edit when the server converts during replay', async () => {
    const original = await enqueue({ type: 'srsReview', payload: { grade: 1, cardId: 1, clientEventId: 'pending-review' } });
    const srsReview = vi.fn().mockRejectedValue({ status: 409, body: { code: 'obsolete_client' } });
    const result = await drain({ srsReview } as unknown as Parameters<typeof drain>[0]);
    expect(result).toEqual({ attempted: 1, failed: 1, succeeded: 0 });
    expect(await readLegacyQueue()).toEqual([original]);
  });

  it('leaves a newer sign-in intact if the browser switches during preparation', async () => {
    vi.stubGlobal('caches', { keys: async () => {
      localStorage.setItem(sessionEvent, 'new-session');
      localStorage.setItem(offlineLeaseKey, 'replacement');
      return [];
    } });
    await expect(prepareAccountBrowser(profile)).rejects.toThrow('session changed');
    expect(localStorage.getItem(offlineLeaseKey)).toBe('replacement');
    expect(accountSession()).toBeUndefined();
  });

  it('allows empty bookmark arrays and preserves public asset caches while retiring other lr-* caches', async () => {
    localStorage.setItem('linguaReadBookmarks', '{"1":[]}');
    const savedPosition = '{"position":4,"timestamp":1000}';
    localStorage.setItem('audioPos:book:9', savedPosition);
    acknowledgeAudioPosition('audioPos:book:9', savedPosition);
    const storedCaches = new Set(['lr-chinese-dictionary-v1', 'lr-thai-dict-v1', 'lr-reader-fonts', 'lr-old-reader-v1']);
    const deleteCache = vi.fn(async (name: string) => storedCaches.delete(name));
    vi.stubGlobal('caches', {
      keys: vi.fn(async () => Array.from(storedCaches)),
      delete: deleteCache
    });

    await expect(prepareAccountBrowser(profile)).resolves.toBeUndefined();
    expect(deleteCache).toHaveBeenCalledTimes(1);
    expect(deleteCache).toHaveBeenCalledWith('lr-old-reader-v1');
    expect(storedCaches.has('lr-chinese-dictionary-v1')).toBe(true);
    expect(storedCaches.has('lr-thai-dict-v1')).toBe(true);
    expect(storedCaches.has('lr-reader-fonts')).toBe(true);
    expect(localStorage.getItem('audioPos:book:9')).toBeNull();
    expect(localStorage.getItem('audioPos:ack:book:9')).toBeNull();
    expect(accountSession()).toEqual(profile);
  });
});
