import 'fake-indexeddb/auto';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { accountSession, lockedContext, modeKey } from '../utils/accountSession';
import { prepareAccountBrowser } from '../utils/accountBootstrap';
import { clearAll, drain, enqueue, readLegacyQueue } from '../utils/offline/syncQueue';
import { OFFLINE_ACCOUNT_KEY, LAST_AUTH_USER_KEY } from '../utils/storage';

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

  it('allows empty bookmark arrays and preserves public dictionary caches while retiring other lr-* caches', async () => {
    localStorage.setItem('linguaReadBookmarks', '{"1":[]}');
    const storedCaches = new Set(['lr-chinese-dictionary-v1', 'lr-thai-dict-v1', 'lr-old-reader-v1']);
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
    expect(accountSession()).toEqual(profile);
  });
});
