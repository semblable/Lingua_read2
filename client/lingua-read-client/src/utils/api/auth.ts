import { credentialsChangedEvent, protocol, sessionEvent, withAccountAbort, type AccountStatus } from '../accountSession';
// Auth uses bare fetch (not the internal fetchApi helper) because callers in
// store.js consume the raw Response — they check `res.ok`, sometimes parse
// JSON, and need to react to specific status codes.

import { API_URL, fetchApi } from './client';

export type AuthUser = {
  username?: string;
  [key: string]: unknown;
};

// Shape returned by GET /auth/status. Swagger marks the response body as
// opaque (no schema) — these fields are inferred from store.js call sites.
export type AuthStatus = {
  authenticated: boolean;
  account?: AccountStatus;
  installationId?: string;
  needsSetup?: boolean;
  localMode?: boolean;
  user?: AuthUser | null;
};

export class AuthStatusUnavailable extends Error {}

let serverClockOffsetMs = 0;
export const serverNow = (): number => Date.now() + serverClockOffsetMs;

function statusGeneration() {
  try { return JSON.stringify([localStorage.getItem(sessionEvent), localStorage.getItem(credentialsChangedEvent)]); }
  catch { return undefined; }
}

export const authStatus = async ({ afterSignOut = false } = {}): Promise<AuthStatus> => {
  const generation = statusGeneration();
  const controller = new AbortController();
  // A sibling tab may already have completed sign-out and aborted this session.
  const request = afterSignOut ? { signal: controller.signal, release: () => {} } : withAccountAbort(controller.signal);
  const timeout = setTimeout(() => controller.abort(), 5000);
  try {
    const res = await fetch(API_URL + '/auth/status', {
      cache: 'no-store',
      credentials: 'include',
      signal: request.signal,
      headers: { Accept: 'application/json', ...protocol }
    });
    const dateHeader = res.headers?.get?.('Date');
    if (dateHeader) {
      const serverMs = Date.parse(dateHeader);
      if (Number.isFinite(serverMs)) serverClockOffsetMs = serverMs - Date.now();
    }
    if (res.status === 401 || res.status === 403) throw new Error('The server rejected this address. Check the configured app URL.');
    if ([502, 503, 504].includes(res.status)) throw new AuthStatusUnavailable();
    if (!res.ok) throw new Error('Failed to check auth status');
    const status: AuthStatus & Partial<AccountStatus> = await res.json();
    if (request.signal?.aborted || generation !== statusGeneration()) throw new Error('Your session changed. Reload to continue.');
    if (status.accountMode === 'shared-local' || status.accountMode === 'online') {
      if (typeof status.isAuthenticated !== 'boolean') throw new Error('Invalid account status');
      return { authenticated: status.isAuthenticated, account: status as AccountStatus };
    }
    if (typeof status?.authenticated !== 'boolean') throw new Error('Invalid auth status');
    return status;
  } catch (error) {
    if (controller.signal.aborted || error instanceof TypeError) throw new AuthStatusUnavailable();
    throw error;
  } finally {
    request.release();
    clearTimeout(timeout);
  }
};

export const authLogin = (password: string, recoveryToken?: string): Promise<Response> => {
  return fetch(API_URL + '/auth/login', {
    method: 'POST',
    credentials: 'include',
    headers: {
      'Content-Type': 'application/json',
      'X-Requested-With': 'XMLHttpRequest'
    },
    body: JSON.stringify({ password, recoveryToken })
  });
};

export class LoginError extends Error {
  constructor(message: string, readonly recoveryAvailable?: boolean) {
    super(message);
  }
}

export async function ensureLoginSucceeded(response: Response, fallbackMessage: string): Promise<void> {
  if (response.ok) return;
  const data: { message?: unknown; recoveryAvailable?: unknown } | null = await response.json().catch(() => null);
  const message = typeof data?.message === 'string' && data.message ? data.message : fallbackMessage;
  throw new LoginError(message, response.status === 401 ? data?.recoveryAvailable === true : undefined);
}

export const authLogout = (): Promise<Response> => {
  return fetch(API_URL + '/auth/logout', {
    method: 'POST',
    credentials: 'include',
    headers: { 'X-Requested-With': 'XMLHttpRequest' }
  });
};

export const authSetup = (password: string, setupToken?: string): Promise<Response> => {
  return fetch(API_URL + '/auth/setup', {
    method: 'POST',
    credentials: 'include',
    headers: {
      'Content-Type': 'application/json',
      'X-Requested-With': 'XMLHttpRequest'
    },
    body: JSON.stringify({ password, setupToken })
  });
};

export type MpvTokenResponse = {
  localMode: boolean;
  token: string;
  expiresAt: string | null;
};

export type RevokeMpvTokenResponse = {
  message: string;
};

export const createMpvToken = (): Promise<MpvTokenResponse> => {
  return fetchApi<MpvTokenResponse>('/auth/mpv-token', {
    method: 'POST'
  });
};

export const revokeMpvToken = (): Promise<RevokeMpvTokenResponse> => {
  return fetchApi<RevokeMpvTokenResponse>('/auth/mpv-token/revoke', {
    method: 'POST'
  });
};
