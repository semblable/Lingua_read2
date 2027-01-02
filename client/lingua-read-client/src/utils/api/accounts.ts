import { API_URL } from './client';
import { authStatus } from './auth';
import { accountAbortSignal, accountHeaders, accountSession, announceChange, checkSessionResponse, denyAccountSession, invalidateAccount, isMultiUser, lockedContext, protocol } from '../accountSession';
import { offlineLeaseKey } from '../offline/accountOffline';

export type Profile = { id: string; displayName: string; isLocked: boolean };

export async function accountRequest<T = void>(path: string, data?: unknown, method = data === undefined ? 'GET' : 'POST'): Promise<T> {
  const signal = accountAbortSignal();
  let response: Response;
  try {
    response = await fetch(API_URL + path, {
      method, credentials: 'same-origin', cache: 'no-store',
      headers: { ...protocol, ...accountHeaders(true), 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' },
      signal,
      body: data === undefined ? undefined : JSON.stringify(data)
    });
  } catch (error) {
    if (isMultiUser() && !signal?.aborted && error instanceof TypeError) {
      window.dispatchEvent(new Event('linguaread:unavailable'));
    }
    throw error;
  }
  if (isMultiUser() && (response.status === 502 || response.status === 504)) {
    window.dispatchEvent(new Event('linguaread:unavailable'));
  }
  const result = await response.json().catch(() => null);
  if (!response.ok) {
    if (result?.code === 'stale_context' || (response.status === 401 && result?.code !== 'invalid_credentials' && accountSession()?.isAuthenticated)) denyAccountSession();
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
  if (!context) {
    if (retry) {
      const current = await authStatus({ afterSignOut: true }).catch(() => null);
      if (current?.account?.isAuthenticated && current.account.sessionContext) {
        context = current.account.sessionContext;
      } else if (current && !current.account?.isAuthenticated) {
        window.dispatchEvent(new Event('linguaread:signed-out'));
        window.location.replace('/');
        return true;
      } else {
        return false;
      }
    } else {
      return false;
    }
  }
  unconfirmedContext = context;
  try {
    localStorage.setItem(lockedContext, context);
    localStorage.removeItem(offlineLeaseKey);
  } catch { /* keep in-memory fallback */ }
  window.dispatchEvent(new Event('linguaread:signing-out'));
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
      window.dispatchEvent(new Event('linguaread:signed-out'));
      window.location.replace('/');
      return true;
    }
  } catch { /* keep lockedContext and unconfirmedContext for retry */ }
  window.dispatchEvent(new Event('linguaread:logout-unconfirmed'));
  return false;
}
