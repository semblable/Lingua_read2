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
    try {
      expect(() => checkSessionResponse(409, { code: 'stale_context' })).toThrow();
      expect(() => accountHeaders()).toThrow();
      invalidateAccount();
      expect(lock).toHaveBeenCalledTimes(1);
    } finally {
      window.removeEventListener('linguaread:locked', lock);
    }
  });

  it('invalidates authenticated session on 401 session_required and 409 stale_context, but not 401 invalid_credentials', async () => {
    vi.resetModules();
    const { bindAccount } = await import('../utils/accountSession');
    const { accountRequest } = await import('../utils/api/accounts');
    const lock = vi.fn();
    window.addEventListener('linguaread:locked', lock);
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);

    try {
      bindAccount({ accountMode: 'online', isAuthenticated: true, sessionContext: 'ctx-1', userId: 'user-1' });

      fetchMock.mockResolvedValueOnce(new Response(JSON.stringify({ code: 'invalid_credentials', message: 'Current password is incorrect.' }), {
        status: 401,
        headers: { 'Content-Type': 'application/json' }
      }));
      await expect(accountRequest('/auth/change-password', { currentPassword: 'wrong' })).rejects.toThrow('Current password is incorrect.');
      expect(lock).not.toHaveBeenCalled();

      fetchMock.mockResolvedValueOnce(new Response(JSON.stringify({ code: 'session_required', message: 'Sign in required.' }), {
        status: 401,
        headers: { 'Content-Type': 'application/json' }
      }));
      await expect(accountRequest('/auth/change-password', { currentPassword: 'wrong' })).rejects.toThrow('Sign in required.');
      expect(lock).toHaveBeenCalledTimes(1);

      vi.resetModules();
      const session2 = await import('../utils/accountSession');
      const accounts2 = await import('../utils/api/accounts');
      const lock2 = vi.fn();
      window.addEventListener('linguaread:locked', lock2);
      session2.bindAccount({ accountMode: 'online', isAuthenticated: true, sessionContext: 'ctx-2', userId: 'user-1' });

      fetchMock.mockResolvedValueOnce(new Response(JSON.stringify({ code: 'stale_context', message: 'Session changed.' }), {
        status: 409,
        headers: { 'Content-Type': 'application/json' }
      }));
      await expect(accounts2.accountRequest('/auth/change-password', { currentPassword: 'any' })).rejects.toThrow('Session changed.');
      expect(lock2).toHaveBeenCalledTimes(1);
      window.removeEventListener('linguaread:locked', lock2);
    } finally {
      window.removeEventListener('linguaread:locked', lock);
      vi.unstubAllGlobals();
    }
  });

  it('aborts in-flight requests and rejects a body that finishes after invalidation', async () => {
    vi.resetModules();
    const { bindAccount, invalidateAccount } = await import('../utils/accountSession');
    const { fetchApi } = await import('../utils/api/client');
    let finishBody!: (value: { privateValue: string }) => void;
    const body = new Promise(resolve => { finishBody = resolve; });
    const json = vi.fn(() => body);
    const response = new Response(null, { headers: { 'Content-Type': 'application/json' } });
    vi.spyOn(response, 'json').mockImplementation(json);
    const fetchMock = vi.fn<(url: string, init: RequestInit) => Promise<Response>>().mockResolvedValue(response);
    vi.stubGlobal('fetch', fetchMock);
    try {
      bindAccount({ accountMode: 'shared-local', isAuthenticated: true, sessionContext: 'ctx-a', userId: 'user-a' });
      const caller = new AbortController();
      const request = fetchApi('/usersettings', { signal: caller.signal });
      const rejected = expect(request).rejects.toThrow('Session ended');
      await vi.waitFor(() => expect(json).toHaveBeenCalled());
      invalidateAccount();
      expect(fetchMock.mock.calls[0][1].signal?.aborted).toBe(true);
      expect(caller.signal.aborted).toBe(false);
      finishBody({ privateValue: 'stale response' });
      await rejected;
    } finally { vi.unstubAllGlobals(); }
  });
});
