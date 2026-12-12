import { describe, it, expect, vi } from 'vitest';
import { accountHeaders, bindAccount, checkSessionResponse, invalidateAccount, privateStorage } from '../utils/accountSession';
import { enqueueIfOffline } from '../utils/offline/enqueueIfOffline';
import { enqueue, listPending, drain } from '../utils/offline/syncQueue';
import { parseTermsCsv } from '../utils/termsCsv';

describe('connected study', () => {
  it('accepts exported CSV and rejects invalid levels and malformed rows', () => {
    expect(parseTermsCsv('\ufeffTerm,Translation,Status,Language\r\ngato,"cat, feline",0,Spanish\r\n'))
      .toEqual([{ term: 'gato', translation: 'cat, feline', language: 'Spanish', status: 0 }]);
    expect(() => parseTermsCsv('Term,Status\ngato,7')).toThrow('Invalid status');
    expect(() => parseTermsCsv('Term,Translation\ngato')).toThrow();
  });

  it('isolates private storage and rejects queued, delayed and stale work', async () => {
    localStorage.setItem('cachedSettings', 'legacy');
    const session = { accountMode: 'shared-local' as const, isAuthenticated: true, sessionContext: 'a', userId: 'owner' };
    bindAccount(session);
    expect(privateStorage.getItem('cachedSettings')).toBeNull();
    privateStorage.setItem('cachedSettings', 'learner');
    expect(localStorage.getItem('cachedSettings')).toBe('legacy');
    expect(accountHeaders()['X-LinguaRead-Context']).toBe('a');
    expect(() => bindAccount({ ...session, sessionContext: 'b' })).toThrow();
    const op = { type: 'srsReview' as const, payload: { cardId: 1, grade: 1 } };
    await expect(enqueueIfOffline(op, () => Promise.reject(new TypeError('offline')))).rejects.toThrow('offline');
    await expect(enqueue(op)).rejects.toThrow('Offline study');
    expect(await listPending()).toEqual([]);
    expect((await drain({} as Parameters<typeof drain>[0])).attempted).toBe(0);
    const lock = vi.fn();
    window.addEventListener('linguaread:locked', lock);
    expect(() => checkSessionResponse(409, { code: 'stale_context' })).toThrow();
    expect(() => accountHeaders()).toThrow();
    invalidateAccount();
    expect(lock).toHaveBeenCalledTimes(1);
  });
});
