// A document may open at most one study session. Crossing an account boundary
// always replaces the document, so even delayed callbacks retain their original
// context and cannot pick up a sibling tab's newly issued cookie.
export type AccountMode = 'shared-local' | 'online';
export type AccountStatus = {
  accountMode: AccountMode;
  isAuthenticated: boolean;
  userId?: string;
  displayName?: string;
  capabilities?: string[];
  sessionContext?: string;
  idleExpiresAt?: string;
  absoluteExpiresAt?: string;
  setupState?: string;
};

export const protocol = { 'X-LinguaRead-Protocol': '1' };
export const sessionEvent = 'linguaReadSessionChanged';
export const lockedContext = 'linguaReadUnconfirmedLogout';
export const modeKey = 'linguaReadAccountMode';
let status: AccountStatus | undefined;
let closed = false;
let activity = false;
export const accountSession = () => status;
export const isMultiUser = () => status !== undefined;
export const can = (name: string) => status?.capabilities?.includes(name) === true;
export const noteActivity = () => { activity = true; };

export function bindAccount(next: AccountStatus) {
  if (closed || (status && status.sessionContext !== next.sessionContext)) {
    throw new Error('Your session changed. Reload to continue.');
  }
  if (next.isAuthenticated && (!next.userId || !next.sessionContext)) {
    throw new Error('Incomplete session. Sign in again.');
  }
  status = next;
}

export function invalidateAccount() {
  if (!status || closed) return;
  closed = true;
  window.dispatchEvent(new Event('linguaread:locked'));
}

export function announceChange() {
  localStorage.setItem(sessionEvent, crypto.randomUUID());
}

export function accountHeaders(foreground = false): Record<string, string> {
  if (!status) return {};
  if (closed) throw new Error('Session ended. Changes were not sent.');
  const headers: Record<string, string> = { ...protocol };
  if (status.sessionContext) headers['X-LinguaRead-Context'] = status.sessionContext;
  if (activity && foreground && !document.hidden) {
    headers['X-LinguaRead-Activity'] = '1';
    activity = false;
  }
  return headers;
}

export function checkSessionResponse(code: number, body?: unknown) {
  if (!status) return;
  if (code === 401 || (code === 409 && (body as { code?: string })?.code === 'stale_context')) {
    invalidateAccount();
  }
  if (closed) throw new Error('Session ended. Check your last changes after signing in.');
}

// Private browser preferences in the connected pilot live only for this page.
const volatile = new Map<string, string>();
export const privateStorage = {
  getItem: (key: string) => status ? volatile.get(key) ?? null : localStorage.getItem(key),
  setItem: (key: string, value: string) => {
    if (status) volatile.set(key, value);
    else localStorage.setItem(key, value);
  },
  removeItem: (key: string) => {
    if (status) volatile.delete(key);
    else localStorage.removeItem(key);
  }
};
