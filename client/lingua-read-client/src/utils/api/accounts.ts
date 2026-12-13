import { API_URL } from './client';
import { accountAbortSignal, accountHeaders, accountSession, announceChange, checkSessionResponse, invalidateAccount, lockedContext, protocol } from '../accountSession';

export type Profile = { id: string; displayName: string; isLocked: boolean };

export async function accountRequest<T = void>(path: string, data?: unknown, method = data === undefined ? 'GET' : 'POST'): Promise<T> {
  const response = await fetch(API_URL + path, {
    method, credentials: 'same-origin', cache: 'no-store',
    headers: { ...protocol, ...accountHeaders(true), 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' },
    signal: accountAbortSignal(),
    body: data === undefined ? undefined : JSON.stringify(data)
  });
  const result = await response.json().catch(() => null);
  if (!response.ok) {
    if (result?.code === 'stale_context' || (response.status === 401 && result?.code !== 'invalid_credentials' && accountSession()?.isAuthenticated)) invalidateAccount();
    throw new Error(result?.message || (response.status === 429 ? 'Too many attempts. Try again later.' :
      'Unable to complete that action. Check your details and try again.'));
  }
  checkSessionResponse(response.status);
  return result as T;
}

export async function signOutAccount(retry = false) {
  let context: string | null | undefined;
  try {
    context = retry ? localStorage.getItem(lockedContext) : accountSession()?.sessionContext;
  } catch {
    context = retry ? null : accountSession()?.sessionContext;
  }
  if (!context) return;
  try { localStorage.setItem(lockedContext, context); } catch { /* continue logout */ }
  invalidateAccount();
  try { announceChange(); } catch { /* continue logout */ }
  try {
    const response = await fetch(API_URL + '/auth/logout', {
      method: 'POST', credentials: 'same-origin', cache: 'no-store',
      headers: { ...protocol, 'X-LinguaRead-Context': context, 'X-Requested-With': 'XMLHttpRequest' }
    });
    if (response.ok || response.status === 401 || response.status === 409) {
      try {
        if (localStorage.getItem(lockedContext) === context) localStorage.removeItem(lockedContext);
      } catch { /* continue logout */ }
    }
  } catch { /* keep lockedContext for retry after reload */ } finally {
    window.location.replace('/');
  }
}
