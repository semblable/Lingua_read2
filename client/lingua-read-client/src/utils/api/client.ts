import { accountAbortSignal, accountHeaders, checkSessionResponse, denyAccountSession, isMultiUser, isOfflineAccountSession, withAccountAbort } from '../accountSession';
// Internal HTTP helpers shared by every src/utils/api/* domain module.
// Public surface (API_URL + fetchApi + fetchApiDownload + uploadWithProgress)
// is re-exported from src/utils/api/index.ts so call sites keep using
// `import { ... } from '../utils/api'` unchanged.

import { clearOfflineCaches } from '../offline/cleanup';
import { notifyOfflineEvent } from '../offline/events';
import { forgetOfflineAccount } from '../storage';
import { captureAccountOffline } from '../offline/accountOffline';
import { forgetAccountStudy, offlineReadPath, readAccountStudy, rememberAccountStudy } from '../offline/accountReads';

// Dynamically set API URL based on platform.
//
// - Web (behind Nginx): default to `/api`
// - Native/mobile: set `VITE_API_BASE_URL_MOBILE` (e.g. `http://<LAN-IP>:5000/api`)
// - Optional override for web too: `VITE_API_BASE_URL` (e.g. `https://yourdomain.com/api`)
const WEB_API_BASE_URL = import.meta.env.VITE_API_BASE_URL || '/api';
const MOBILE_API_BASE_URL =
  import.meta.env.VITE_API_BASE_URL_MOBILE ||
  import.meta.env.VITE_API_BASE_URL ||
  'http://localhost:5000/api';

const isWeb = typeof window !== 'undefined' && typeof document !== 'undefined';
export const API_URL = isWeb ? WEB_API_BASE_URL : MOBILE_API_BASE_URL;

// Redirect to login on 401.
//
// Clear cached pages, but retain pending mutations for replay after re-auth.
// Only explicit logout may discard offline work.
export const handleUnauthorized = (): void => {
  if (isMultiUser()) return denyAccountSession();
  forgetOfflineAccount();
  if (typeof window !== 'undefined' && window.location.pathname !== '/login') {
    void clearOfflineCaches();
    const returnPath = window.location.pathname + (window.location.search || '') + (window.location.hash || '');
    window.location.href = `/login?redirect=${encodeURIComponent(returnPath)}`;
  }
};

export type UploadProgressCallback = (percent: number) => void;

function connectionUnavailable() {
  if (isMultiUser()) window.dispatchEvent(new Event('linguaread:unavailable'));
}

// XHR-based uploader with progress events. The internal fetchApi can't do
// upload progress, so this exists for endpoints that take FormData files
// (book uploads, audio lessons, audiobook tracks, batch audio).
export const uploadWithProgress = (
  endpoint: string,
  formData: FormData,
  onProgress?: UploadProgressCallback | null
): Promise<unknown> => {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    const fullUrl = API_URL + (endpoint.startsWith('/') ? endpoint : '/' + endpoint);

    if (onProgress) {
      let lastPercent = 0;
      xhr.upload.addEventListener('progress', (event) => {
        if (event.lengthComputable) {
          const percentComplete = Math.round((event.loaded / event.total) * 100);
          // Ensure monotonic progress to prevent jitter or resets during the same request
          if (percentComplete > lastPercent) {
            lastPercent = percentComplete;
            onProgress(percentComplete);
          }
        }
      });
    }

    xhr.open('POST', fullUrl);
    xhr.withCredentials = true; // Send httpOnly auth cookie
    xhr.setRequestHeader('X-Requested-With', 'XMLHttpRequest'); // CSRF protection

    for (const [name, value] of Object.entries(accountHeaders(true))) xhr.setRequestHeader(name, value);
    xhr.onload = () => {
      if (isMultiUser() && xhr.status === 403) window.dispatchEvent(new Event('linguaread:recheck'));
      if (xhr.status === 502 || xhr.status === 504) connectionUnavailable();
      let parsedBody: unknown;
      if (xhr.responseText) {
        try {
          parsedBody = JSON.parse(xhr.responseText);
        } catch {
          /* non-JSON response */
        }
      }
      try { checkSessionResponse(xhr.status, parsedBody); } catch (error) { reject(error); return; }
      if (xhr.status >= 200 && xhr.status < 300) {
        try {
          if (xhr.status === 204 || xhr.getResponseHeader('Content-Length') === '0') {
            resolve({ message: 'Success' });
            return;
          }
          const contentType = xhr.getResponseHeader('Content-Type');
          if (contentType && contentType.includes('application/json')) {
            resolve(parsedBody !== undefined ? parsedBody : JSON.parse(xhr.responseText));
          } else {
            resolve({ message: xhr.responseText || xhr.statusText });
          }
        } catch (e) {
          console.error('JSON Parse Error:', e);
          resolve({ message: xhr.statusText });
        }
      } else {
        if (xhr.status === 401) {
          handleUnauthorized();
          reject(new Error('Authentication required'));
          return;
        }
        if (parsedBody && typeof parsedBody === 'object') {
          const json = parsedBody as { message?: string; title?: string };
          const message = json.message || json.title || `Upload failed: ${xhr.status} ${xhr.statusText}`;
          reject(new Error(message));
          return;
        }
        const trimmed = xhr.responseText?.trim() ?? '';
        const looksLikeHtml = trimmed.startsWith('<') || /<!doctype/i.test(trimmed);
        reject(new Error(!looksLikeHtml && xhr.responseText ? xhr.responseText : `Upload failed: ${xhr.status} ${xhr.statusText}`));
      }
    };

    xhr.onerror = () => {
      connectionUnavailable();
      console.error('[API Error] XHR Network Error:', {
        status: xhr.status,
        statusText: xhr.statusText,
        readyState: xhr.readyState,
        responseURL: xhr.responseURL
      });
      reject(new Error(`Network error occurred during upload. Status: ${xhr.status}`));
    };

    const signal = accountAbortSignal();
    const abort = () => xhr.abort();
    xhr.onabort = () => reject(new Error('Upload interrupted. Check whether it finished after signing in.'));
    xhr.onloadend = () => signal?.removeEventListener('abort', abort);
    signal?.addEventListener('abort', abort, { once: true });
    try { xhr.send(formData); }
    catch (error) { signal?.removeEventListener('abort', abort); reject(error); }
  });
};

export type FetchApiOptions = Omit<RequestInit, 'headers'> & {
  headers?: Record<string, string>;
  suppressAuthRedirect?: boolean;
  background?: boolean;
};

export class ApiError extends Error {
  status?: number;
  body?: unknown;
  constructor(message: string, status?: number, body?: unknown) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.body = body;
  }
}

const JSON_CONTENT_TYPE_REGEX = /application\/(.*\+)?json/i;

const flattenValidationErrors = (errors: unknown): string | null => {
  if (!errors) return null;
  const messages: string[] = [];

  if (Array.isArray(errors)) {
    for (const item of errors) {
      if (typeof item === 'string' && item.trim()) {
        messages.push(item.trim());
      }
    }
  } else if (typeof errors === 'object') {
    for (const value of Object.values(errors as Record<string, unknown>)) {
      if (typeof value === 'string' && value.trim()) {
        messages.push(value.trim());
      } else if (Array.isArray(value)) {
        for (const item of value) {
          if (typeof item === 'string' && item.trim()) {
            messages.push(item.trim());
          }
        }
      }
    }
  }

  return messages.length > 0 ? messages.join(' ') : null;
};

const extractApiErrorMessage = (json: unknown, status: number): string => {
  if (typeof json === 'string') {
    const trimmed = json.trim();
    if (trimmed) return trimmed;
  } else if (json && typeof json === 'object') {
    const obj = json as Record<string, unknown>;
    if (typeof obj.message === 'string' && obj.message.trim()) {
      return obj.message.trim();
    }
    if (typeof obj.detail === 'string' && obj.detail.trim()) {
      return obj.detail.trim();
    }
    const validationMessage = flattenValidationErrors(obj.errors);
    if (validationMessage) {
      return validationMessage;
    }
    if (typeof obj.title === 'string' && obj.title.trim()) {
      return obj.title.trim();
    }
  }

  return `HTTP error! Status: ${status}`;
};

// Internal fetch helper. JSON-in, JSON-out by default, redirects to /login on 401.
// Returns the parsed response body (object or `{ message }` for plain text, `undefined` for 204/205/empty).
// Callers that need the raw Response use bare `fetch(API_URL + ...)` instead.
export const fetchApi = async <T = unknown>(
  endpoint: string,
  options: FetchApiOptions = {}
): Promise<T> => {
  const { suppressAuthRedirect, background, ...requestOptions } = options;
  if (!endpoint.startsWith('/')) {
    endpoint = '/' + endpoint;
  }

  const scope = captureAccountOffline();
  const path = scope && (requestOptions.method ?? 'GET').toUpperCase() === 'GET' ? offlineReadPath(endpoint) : undefined;
  if (isOfflineAccountSession()) {
    if (requestOptions.signal?.aborted) throw requestOptions.signal.reason;
    const cached = scope && path ? await readAccountStudy<T>(scope, path) : undefined;
    if (requestOptions.signal?.aborted) throw requestOptions.signal.reason;
    if (cached !== undefined && scope === captureAccountOffline()) return cached;
    throw new ApiError('This content is unavailable offline. Reconnect to load it.');
  }

  const request = withAccountAbort(requestOptions.signal);
  try {
    const headers: Record<string, string> = {
      Accept: 'application/json',
      'Content-Type': 'application/json',
      'X-Requested-With': 'XMLHttpRequest'
    };

    if (options.headers) {
      Object.assign(headers, options.headers);
    }

    const requestConfig: RequestInit = {
      ...requestOptions,
      ...(request.signal ? { signal: request.signal } : {}),
      headers: { ...headers, ...accountHeaders(!background) },
      credentials: 'include',
      ...(isMultiUser() ? { cache: 'no-store' as const } : {}),
      mode: 'cors'
    };

    const fullUrl = API_URL + endpoint;
    const response = await fetch(fullUrl.toString(), requestConfig).catch(error => {
      if (!background && error instanceof TypeError && !request.signal?.aborted) connectionUnavailable();
      throw error;
    });
    if (!background && (response.status === 502 || response.status === 504)) connectionUnavailable();
    checkSessionResponse(response.status);

    if (response.status === 401) {
      forgetOfflineAccount();
      if (suppressAuthRedirect) notifyOfflineEvent('auth-required');
      else handleUnauthorized();
      throw new ApiError('Authentication required', 401);
    }

    if (!response.ok) {
      if (scope && path && (response.status === 403 || response.status === 404)) {
        await forgetAccountStudy(scope, path).catch(() => undefined);
      }
      const contentType = response.headers.get('content-type');
      const fallbackMessage = `HTTP error! Status: ${response.status}`;
      let errorMessage = fallbackMessage;
      let errorData: unknown;

      if (contentType && JSON_CONTENT_TYPE_REGEX.test(contentType)) {
        if (typeof response.text === 'function') {
          try {
            const rawText = await response.text();
            if (rawText.trim()) {
              try {
                const json: unknown = JSON.parse(rawText);
                errorData = json;
                errorMessage = extractApiErrorMessage(json, response.status);
              } catch {
                errorMessage = rawText.trim() || fallbackMessage;
              }
            }
          } catch {
            errorMessage = fallbackMessage;
          }
        } else if (typeof response.json === 'function') {
          try {
            const json: unknown = await response.json();
            errorData = json;
            errorMessage = extractApiErrorMessage(json, response.status);
          } catch {
            errorMessage = fallbackMessage;
          }
        }
      } else if (typeof response.text === 'function') {
        try {
          const text = await response.text();
          errorMessage = text.trim() || fallbackMessage;
        } catch {
          errorMessage = fallbackMessage;
        }
      }

      console.error('[API Error] Request failed:', {
        status: response.status,
        statusText: response.statusText,
        url: fullUrl.toString(),
        error: errorMessage
      });

      checkSessionResponse(response.status, errorData);
      throw new ApiError(errorMessage, response.status, errorData);
    }

    if (
      response.status === 204 ||
      response.status === 205 ||
      response.headers.get('content-length') === '0'
    ) {
      return undefined as T;
    }

    const contentType = response.headers.get('content-type');
    if (contentType && JSON_CONTENT_TYPE_REGEX.test(contentType)) {
      const body = await response.json() as T;
      checkSessionResponse(response.status);
      if (scope && path && !request.signal?.aborted) {
        await rememberAccountStudy(scope, path, body).catch(() => undefined);
        checkSessionResponse(response.status);
      }
      return body;
    }
    const text = await response.text();
    checkSessionResponse(response.status);
    return { message: text || response.statusText } as unknown as T;
  } catch (error) {
    const message = error instanceof Error ? error.message : String(error);
    const stack = error instanceof Error ? error.stack : undefined;
    console.error('[API Error] Request failed:', {
      endpoint,
      error: message,
      stack
    });
    throw error;
  } finally {
    request.release();
  }
};

// Specialized download helper. Returns `{ blob, filename }` so the caller
// can trigger a save (used by db backup, words CSV export).
export const fetchApiDownload = async (
  endpoint: string,
  options: FetchApiOptions = {}
): Promise<{ blob: Blob; filename: string }> => {
  if (!endpoint.startsWith('/')) {
    endpoint = '/' + endpoint;
  }

  const { background = false, ...fetchOptions } = options;
  const request = withAccountAbort(fetchOptions.signal);
  try {
    const headers: Record<string, string> = {
      Accept: 'application/octet-stream',
      'X-Requested-With': 'XMLHttpRequest'
    };

    const requestConfig: RequestInit = {
      ...fetchOptions,
      ...(request.signal ? { signal: request.signal } : {}),
      headers: { ...headers, ...accountHeaders(!background) },
      credentials: 'include',
      mode: 'cors'
    };

    const fullUrl = API_URL + endpoint;
    const response = await fetch(fullUrl.toString(), requestConfig).catch(error => {
      if (!background && error instanceof TypeError && !request.signal?.aborted) connectionUnavailable();
      throw error;
    });
    if (!background && (response.status === 502 || response.status === 504)) connectionUnavailable();

    if (!response.ok) {
      let errorData: { message?: string } | undefined;
      let errorMessage = `HTTP error! Status: ${response.status}`;
      try {
        errorData = await response.json();
        errorMessage = errorData?.message || errorMessage;
      } catch {
        try {
          const text = await response.text();
          errorMessage = text || errorMessage;
        } catch {
          /* keep original status error */
        }
      }
      checkSessionResponse(response.status, errorData);
      if (response.status === 401) {
        handleUnauthorized();
        throw new ApiError('Authentication required', 401);
      }
      console.error('[API Download Error] Request failed:', errorMessage);
      throw new ApiError(errorMessage, response.status);
    }

    checkSessionResponse(response.status);

    const disposition = response.headers.get('content-disposition');
    let filename = 'linguaread_backup.backup';
    if (disposition && disposition.indexOf('attachment') !== -1) {
      const filenameRegex = /filename[^;=\n]*=((['"]).*?\2|[^;\n]*)/;
      const matches = filenameRegex.exec(disposition);
      if (matches != null && matches[1]) {
        filename = matches[1].replace(/['"]/g, '');
      }
    }

    const blob = await response.blob();
    checkSessionResponse(response.status);
    return { blob, filename };
  } catch (error) {
    console.error('[API Download Error] Request failed:', error);
    throw error;
  } finally {
    request.release();
  }
};

// Simple test function to check API connectivity (unauthenticated)
export const testApiConnection = async (): Promise<boolean> => {
  try {
    const response = await fetch(`${API_URL}/Health`, {
      method: 'GET',
      headers: { Accept: 'application/json' },
      mode: 'cors'
    });
    return response.ok;
  } catch (error) {
    console.error('API connection error:', error);
    return false;
  }
};
