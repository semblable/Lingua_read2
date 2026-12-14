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

let unconfirmedContext: string | null = null;

export async function signOutAccount(retry = false): Promise<boolean> {
  let context: string | null | undefined;
  try {
    context = retry ? (unconfirmedContext ?? localStorage.getItem(lockedContext)) : accountSession()?.sessionContext;
  } catch {
    context = retry ? unconfirmedContext : accountSession()?.sessionContext;
  }
  if (!context) return false;
  unconfirmedContext = context;
  try { localStorage.setItem(lockedContext, context); } catch { /* keep in-memory fallback */ }
  invalidateAccount();
  announceChange();
  try {
    const response = await fetch(API_URL + '/auth/logout', {
      method: 'POST', credentials: 'same-origin', cache: 'no-store',
      headers: { ...protocol, 'X-LinguaRead-Context': context, 'X-Requested-With': 'XMLHttpRequest' }
    });
    if (response.ok || response.status === 401 || response.status === 409) {
      unconfirmedContext = null;
      try {
        if (localStorage.getItem(lockedContext) === context) localStorage.removeItem(lockedContext);
      } catch { /* continue logout */ }
      window.location.replace('/');
      return true;
    }
  } catch { /* keep lockedContext and unconfirmedContext for retry */ }
  window.dispatchEvent(new Event('linguaread:logout-unconfirmed'));
  return false;
}
