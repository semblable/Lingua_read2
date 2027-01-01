// A document may open at most one study session. Crossing an account boundary
// always replaces the document, so even delayed callbacks retain their original
// context and cannot pick up a sibling tab's newly issued cookie.
export type AccountMode = 'shared-local' | 'online';
export type AccountStatus = {
  accountMode: AccountMode;
  isAuthenticated: boolean;
  userId?: string;
  installationId?: string;
  displayName?: string;
  capabilities?: string[];
  sessionContext?: string;
  idleExpiresAt?: string;
  absoluteExpiresAt?: string;
  setupState?: string;
};

export const protocol = { 'X-LinguaRead-Protocol': '1' };
export const sessionEvent = 'linguaReadSessionChanged';
export const credentialsChangedEvent = 'linguaReadCredentialsChanged';
export const vaultLockedEvent = 'linguaReadOfflineVaultLocked';
export const offlineLeaseKey = 'linguaReadOfflineLeaseV1';
export const lockedContext = 'linguaReadUnconfirmedLogout';
export const modeKey = 'linguaReadAccountMode';
const accountChannelName = 'lingua-read:account-events';
const activityWindowMs = 15_000;
let status: AccountStatus | undefined;
let closed = false;
let lastActivityAt = 0;
let requests: AbortController | undefined;
let channel: BroadcastChannel | null | undefined;
let offlineOnly = false;
export const accountSession = () => status;
export const isMultiUser = () => status !== undefined;
export const isAccountSessionOpen = () => status?.isAuthenticated === true && !closed;
export const isOfflineAccountSession = () => offlineOnly;
export const isAccountMode = (mode: string | null): mode is AccountMode => mode === 'shared-local' || mode === 'online';
export function legacyOfflineRetired(): boolean {
  if (isMultiUser()) return true;
  try { return isAccountMode(localStorage.getItem(modeKey)); }
  catch { return false; } // Legacy installations can still study online with storage disabled.
}
export const can = (name: string) => status?.capabilities?.includes(name) === true;
export const noteActivity = () => { lastActivityAt = Date.now(); };

export function bindAccount(next: AccountStatus) {
  if (closed || offlineOnly || (status && (status.sessionContext !== next.sessionContext || status.userId !== next.userId ||
      status.accountMode !== next.accountMode || status.installationId !== next.installationId))) {
    throw new Error('Your session changed. Reload to continue.');
  }
  if (next.isAuthenticated && (!next.userId || !next.sessionContext)) {
    throw new Error('Incomplete session. Sign in again.');
  }
  requests ??= new AbortController();
  status = next;
}

export function bindOfflineAccount(next: AccountStatus) {
  if (status || closed) throw new Error('Reload before opening offline study.');
  bindAccount(next);
  offlineOnly = true;
}

export function invalidateAccount() {
  if (!status || closed) return;
  closed = true;
  requests?.abort();
  window.dispatchEvent(new Event('linguaread:locked'));
}

export const accountAbortSignal = () => requests?.signal;

export function withAccountAbort(caller?: AbortSignal | null) {
  const session = accountAbortSignal();
  if (!session || !caller) return { signal: session ?? caller, release: () => {} };
  const controller = new AbortController();
  const abort = () => controller.abort();
  if (session.aborted || caller.aborted) abort();
  else {
    session.addEventListener('abort', abort, { once: true });
    caller.addEventListener('abort', abort, { once: true });
  }
  return { signal: controller.signal, release: () => {
    session.removeEventListener('abort', abort);
    caller.removeEventListener('abort', abort);
  } };
}

function getAccountChannel(): BroadcastChannel | null {
  if (channel !== undefined) return channel;
  try {
    channel = typeof BroadcastChannel !== 'undefined' ? new BroadcastChannel(accountChannelName) : null;
  } catch {
    channel = null;
  }
  return channel;
}

export function announceChange() {
  try { localStorage.setItem(sessionEvent, crypto.randomUUID()); } catch { /* fallback to BroadcastChannel */ }
  try { getAccountChannel()?.postMessage({ type: 'session-changed' }); } catch { /* ignore */ }
}

export function announceCredentialsChanged() {
  try { localStorage.setItem(credentialsChangedEvent, crypto.randomUUID()); } catch { /* fallback to BroadcastChannel */ }
  try { getAccountChannel()?.postMessage({ type: 'credentials-changed' }); } catch { /* ignore */ }
}

export function announceVaultLocked() {
  try { localStorage.setItem(vaultLockedEvent, crypto.randomUUID()); } catch { /* fallback to BroadcastChannel */ }
  try { getAccountChannel()?.postMessage({ type: 'vault-locked' }); } catch { /* ignore */ }
}

export function subscribeVaultLock(onLocked: () => void): () => void {
  const ch = getAccountChannel();
  if (!ch) return () => {};
  const handler = (event: MessageEvent<{ type?: unknown }>) => {
    if (event.data?.type === 'vault-locked') onLocked();
  };
  ch.addEventListener('message', handler);
  return () => ch.removeEventListener('message', handler);
}

export function subscribeAccountEvents(onEvent: (type: 'session-changed' | 'credentials-changed') => void): () => void {
  const ch = getAccountChannel();
  if (!ch) return () => {};
  const handler = (event: MessageEvent<{ type?: unknown }>) => {
    if (event.data?.type === 'session-changed' || event.data?.type === 'credentials-changed') {
      onEvent(event.data.type);
    }
  };
  ch.addEventListener('message', handler);
  return () => ch.removeEventListener('message', handler);
}

export function accountHeaders(foreground = false): Record<string, string> {
  if (!status) return {};
  if (closed) throw new Error('Session ended. Changes were not sent.');
  if (offlineOnly) throw new Error('Reconnect and sign in to use this feature.');
  const headers: Record<string, string> = { ...protocol };
  if (status.sessionContext) headers['X-LinguaRead-Context'] = status.sessionContext;
  if (foreground && !document.hidden && lastActivityAt > 0 && Date.now() - lastActivityAt <= activityWindowMs) {
    headers['X-LinguaRead-Activity'] = '1';
    lastActivityAt = 0;
  }
  return headers;
}

// A confirmed online denial ends this device's matching offline permission.
// Do not discard encrypted pending edits or a newer session in a sibling tab.
export function denyAccountSession() {
  if (status?.isAuthenticated && !offlineOnly) {
    try {
      const lease = JSON.parse(localStorage.getItem(offlineLeaseKey) ?? 'null')?.lease;
      if (lease && lease.context === status.sessionContext && lease.owner === status.userId &&
          lease.installation === status.installationId && lease.mode === status.accountMode) {
        localStorage.removeItem(offlineLeaseKey);
      }
    } catch { /* Storage is unavailable. Still lock in-memory study. */ }
  }
  invalidateAccount();
}

export function checkSessionResponse(code: number, body?: unknown) {
  if (!status) return;
  if (code === 401 || (code === 409 && (body as { code?: string })?.code === 'stale_context')) {
    denyAccountSession();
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
