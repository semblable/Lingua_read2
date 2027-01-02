import {
  accountSession, announceVaultLocked, bindOfflineAccount, can, credentialsChangedEvent, invalidateAccount, isAccountMode,
  isAccountSessionOpen, isMultiUser, isOfflineAccountSession, legacyOfflineRetired, lockedContext, modeKey, offlineLeaseKey, sessionEvent,
  subscribeAccountEvents, subscribeVaultLock, vaultLockedEvent, type AccountStatus,
} from '../accountSession';
import { notifyOfflineEvent } from './events';

const database = 'lingua-read-account-offline-v1';
const storeName = 'encrypted-records';
export { offlineLeaseKey };
const keyChanged = 'linguaread:offline-key-changed';
const day = 24 * 60 * 60 * 1000;
const leaseLength = 90 * day;
const clockSkewGraceMs = 60 * 1000;
const disconnectedIdleLimit = 5 * 60 * 1000;
const encoder = new TextEncoder();
const decoder = new TextDecoder();

type Identity = { owner: string; installation: string; mode: AccountStatus['accountMode'] };
type AccountIdentity = Identity & { context: string };
type Lease = AccountIdentity & { device?: true; issuedAt: number; expiresAt: number; sessionMarker: string | null; credentialsMarker: string | null };
type Ciphertext = { iv: Uint8Array<ArrayBuffer>; data: ArrayBuffer };
type Enrollment = { verifier: Ciphertext } & ({ salt: Uint8Array<ArrayBuffer> } | { deviceKey: CryptoKey });
type AccountOfflineScope = {
  identity: Identity;
  namespace: string;
  key: CryptoKey;
  controller: AbortController;
  lease: Lease;
  monotonicDeadline: number;
};

let current: AccountOfflineScope | undefined;
let flushingLock: AccountOfflineScope | undefined;
let expiryTimer: ReturnType<typeof setTimeout> | undefined;
let idleTimer: ReturnType<typeof setTimeout> | undefined;
let change = 0;
let detach: (() => void) | undefined;
const flushListeners = new Set<() => void | Promise<unknown>>();

export function registerOfflineVaultFlush(listener: () => void | Promise<unknown>): () => void {
  flushListeners.add(listener);
  return () => { flushListeners.delete(listener); };
}

export async function lockAccountOfflineWithFlush(broadcast = true) {
  const original = current;
  if (current && flushListeners.size > 0) {
    const tasks = Array.from(flushListeners).map(listener => {
      try { return Promise.resolve(listener()).catch(() => undefined); }
      catch { return Promise.resolve(); }
    });
    let timer: ReturnType<typeof setTimeout> | undefined;
    await Promise.race([
      Promise.all(tasks),
      new Promise<void>(resolve => { timer = setTimeout(resolve, 250); }),
    ]);
    clearTimeout(timer);
  }
  if (current === original) lockAccountOffline(broadcast);
}

function identityFor(status: AccountStatus | undefined): AccountIdentity | undefined {
  if (!status?.isAuthenticated || !status.userId || !status.installationId || !status.sessionContext ||
      !status.capabilities?.includes('offline-study')) return;
  return { owner: status.userId, installation: status.installationId, mode: status.accountMode, context: status.sessionContext };
}

const namespaceFor = ({ owner, installation, mode }: Identity) => JSON.stringify([installation, mode, owner]);
const idFor = (namespace: string, group: string, id: string) => JSON.stringify([namespace, group, id]);

export const offlineVaultSupported = () => typeof indexedDB !== 'undefined' && !!globalThis.crypto?.subtle &&
  typeof navigator.locks?.request === 'function';

function transact<T>(mode: IDBTransactionMode, operation: (store: IDBObjectStore) => IDBRequest<T>, signal?: AbortSignal): Promise<T> {
  return new Promise((resolve, reject) => {
    const opening = indexedDB.open(database, 1);
    opening.onerror = () => reject(opening.error);
    opening.onupgradeneeded = () => opening.result.createObjectStore(storeName);
    opening.onsuccess = () => {
      const db = opening.result;
      let tx: IDBTransaction;
      try {
        if (signal?.aborted) throw signal.reason;
        tx = db.transaction(storeName, mode);
      } catch (error) {
        db.close();
        reject(error);
        return;
      }
      const abort = () => { try { tx.abort(); } catch { /* Completed. */ } };
      const close = () => { signal?.removeEventListener('abort', abort); db.close(); };
      let response: IDBRequest<T>;
      tx.oncomplete = () => { close(); resolve(response.result); };
      tx.onabort = () => { close(); reject(signal?.reason ?? tx.error ?? new Error('Offline storage was interrupted.')); };
      signal?.addEventListener('abort', abort, { once: true });
      try { response = operation(tx.objectStore(storeName)); }
      catch (error) { abort(); reject(error); }
    };
  });
}

async function deriveKey(passphrase: string, salt: Uint8Array<ArrayBuffer>): Promise<CryptoKey> {
  const password = await crypto.subtle.importKey('raw', encoder.encode(passphrase), 'PBKDF2', false, ['deriveKey']);
  return crypto.subtle.deriveKey({ name: 'PBKDF2', salt, iterations: 600_000, hash: 'SHA-256' },
    password, { name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
}

async function seal(key: CryptoKey, label: string, contents: BufferSource): Promise<Ciphertext> {
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const data = await crypto.subtle.encrypt({ name: 'AES-GCM', iv, additionalData: encoder.encode(label) }, key, contents);
  return { iv, data };
}

const unseal = (key: CryptoKey, label: string, { iv, data }: Ciphertext) =>
  crypto.subtle.decrypt({ name: 'AES-GCM', iv, additionalData: encoder.encode(label) }, key, data);

function readLease(): { lease: Lease; proof: number[]; iv: number[] } | undefined {
  try {
    if (localStorage.getItem(lockedContext)) return;
    const record = JSON.parse(localStorage.getItem(offlineLeaseKey) ?? 'null');
    const lease = record?.lease as Lease | undefined;
    const mode = localStorage.getItem(modeKey);
    const now = Date.now();
    if (!lease || !isAccountMode(mode) || mode !== lease.mode || typeof lease.owner !== 'string' ||
        typeof lease.installation !== 'string' || typeof lease.context !== 'string' ||
        !Number.isFinite(lease.issuedAt) || !Number.isFinite(lease.expiresAt) || now + clockSkewGraceMs < lease.issuedAt ||
        now >= lease.expiresAt || lease.expiresAt - lease.issuedAt !== (lease.device ? leaseLength : day) ||
        lease.sessionMarker !== localStorage.getItem(sessionEvent) || lease.credentialsMarker !== localStorage.getItem(credentialsChangedEvent) ||
        !Array.isArray(record.proof) ||
        record.proof.length !== 16 || !Array.isArray(record.iv) || record.iv.length !== 12) return;
    return record;
  } catch { return; }
}

export const offlineNeedsPassphrase = () => {
  const record = readLease();
  return !!record && !record.lease.device;
};

export const hasOfflineAdmission = () => offlineVaultSupported() && readLease() !== undefined;

function announceKeyChange() {
  ++change;
  window.dispatchEvent(new Event(keyChanged));
}

export const offlineVaultRevision = () => change;
export function subscribeOfflineVault(listener: () => void) {
  window.addEventListener(keyChanged, listener);
  return () => window.removeEventListener(keyChanged, listener);
}

export function lockAccountOffline(broadcast = true) {
  const previous = current;
  current = undefined;
  detach?.();
  detach = undefined;
  clearTimeout(expiryTimer);
  clearTimeout(idleTimer);
  if (!previous) return;
  previous.controller.abort();
  if (broadcast) announceVaultLocked();
  if (isOfflineAccountSession()) notifyOfflineEvent('session-ended');
  announceKeyChange();
  if (isOfflineAccountSession()) invalidateAccount();
}

function hasActiveMediaPlayback() {
  if (typeof document === 'undefined') return false;
  return Array.from(document.querySelectorAll<HTMLMediaElement>('audio, video'))
    .some(media => !media.paused && !media.ended && media.readyState > 0);
}

function installScope(identity: Identity, key: CryptoKey, lease: Lease) {
  const previous = current;
  if (previous) lockAccountOffline(false);
  const remaining = Math.max(0, lease.expiresAt - Date.now());
  const scope: AccountOfflineScope = {
    identity, namespace: namespaceFor(identity), key, lease, controller: new AbortController(),
    monotonicDeadline: performance.now() + remaining,
  };
  current = scope;
  const onStorage = (event: StorageEvent) => {
    if (event.key === null || event.key === sessionEvent || event.key === lockedContext ||
        event.key === modeKey || event.key === credentialsChangedEvent || event.key === vaultLockedEvent) {
      lockAccountOffline(false);
      return;
    }
    if (event.key === offlineLeaseKey && scope !== captureAccountOffline()) lockAccountOffline(false);
  };
  const onChange = () => lockAccountOffline(false);
  const stop = subscribeAccountEvents(onChange);
  const stopVaultLock = subscribeVaultLock(onChange);
  const onPageHide = () => lockAccountOffline(false);
  const onIdleTimeout = () => {
    if (hasActiveMediaPlayback()) {
      idleTimer = setTimeout(onIdleTimeout, disconnectedIdleLimit);
      return;
    }
    void lockAccountOfflineWithFlush(true);
  };
  const onActivity = () => {
    clearTimeout(idleTimer);
    idleTimer = setTimeout(onIdleTimeout, disconnectedIdleLimit);
  };
  const onVisibility = () => {
    if (document.hidden && identity.mode === 'shared-local') void lockAccountOfflineWithFlush(true);
  };
  if (isOfflineAccountSession()) {
    window.addEventListener('pointerdown', onActivity);
    window.addEventListener('keydown', onActivity);
    document.addEventListener('visibilitychange', onVisibility);
    onActivity();
  }
  window.addEventListener('storage', onStorage);
  window.addEventListener('linguaread:locked', onChange);
  window.addEventListener('pagehide', onPageHide);
  detach = () => {
    stop();
    stopVaultLock();
    window.removeEventListener('storage', onStorage);
    window.removeEventListener('linguaread:locked', onChange);
    window.removeEventListener('pagehide', onPageHide);
    window.removeEventListener('pointerdown', onActivity);
    window.removeEventListener('keydown', onActivity);
    document.removeEventListener('visibilitychange', onVisibility);
  };
  // A single 90-day delay overflows the browser's signed 32-bit timer.
  const checkExpiry = () => {
    if (scope !== current) return;
    const left = Math.min(lease.expiresAt - Date.now(), scope.monotonicDeadline - performance.now());
    if (left <= 0) lockAccountOffline(false);
    else expiryTimer = setTimeout(checkExpiry, Math.min(left, day));
  };
  checkExpiry();
  announceKeyChange();
}

export function captureAccountOffline(): AccountOfflineScope | undefined {
  if (!current || !isAccountSessionOpen() || !can('offline-study') || current.controller.signal.aborted) return;
  // An explicit lock revokes admission synchronously. Existing writers have
  // at most 250 ms to finish persisting pending work in this tab.
  if (current === flushingLock) return current;
  const record = readLease();
  if (!record || record.lease.context !== current.lease.context || namespaceFor(record.lease) !== current.namespace ||
      Date.now() >= current.lease.expiresAt || performance.now() >= current.monotonicDeadline) return;
  return current;
}

export const accountOfflineOwner = () => captureAccountOffline()?.identity.owner;

export function offlineDownloadOwner(legacy?: string | null): string | null {
  return legacyOfflineRetired() ? accountOfflineOwner() ?? null : legacy ?? null;
}

function assertScope(scope: AccountOfflineScope) {
  if (captureAccountOffline() !== scope) throw new DOMException('Offline study was locked.', 'AbortError');
}

export function noteVerifiedOfflineAccount(status: AccountStatus) {
  let raw: string | null;
  try { raw = localStorage.getItem(offlineLeaseKey); } catch { return; }
  if (!raw) return;
  const bound = accountSession();
  if (bound) {
    try {
      const lease = JSON.parse(raw)?.lease;
      if (lease && (lease.context !== bound.sessionContext || lease.owner !== bound.userId ||
          lease.mode !== bound.accountMode || lease.installation !== bound.installationId)) return;
    } catch { /* malformed records cannot grant admission */ }
  }
  const record = readLease();
  const identity = identityFor(status);
  if (!record || !identity || identity.context !== record.lease.context ||
      namespaceFor(identity) !== namespaceFor(record.lease)) {
    try { if (localStorage.getItem(offlineLeaseKey) === raw) localStorage.removeItem(offlineLeaseKey); } catch { /* ignore */ }
    lockAccountOffline();
  }
}

export async function accountOfflineEnrollment(): Promise<'none' | 'device' | 'passphrase'> {
  const identity = identityFor(accountSession());
  if (!identity || !offlineVaultSupported() || isOfflineAccountSession()) return 'none';
  const enrollment = await transact<Enrollment | undefined>('readonly',
    store => store.get(idFor(namespaceFor(identity), 'enrollment', 'v1')));
  return !enrollment ? 'none' : 'deviceKey' in enrollment ? 'device' : 'passphrase';
}

export async function disableOfflineAccess() {
  const scope = current;
  if (!scope) return true;
  let revoked = true;
  try {
    // Cover a sibling renewal in this same session, independent of clock
    // skew. Never revoke or broadcast into a different session.
    const lease = JSON.parse(localStorage.getItem(offlineLeaseKey) ?? 'null')?.lease as Lease | undefined;
    if (lease && (lease.context !== scope.lease.context || namespaceFor(lease) !== scope.namespace)) {
      lockAccountOffline(false);
      return true;
    }
    if (lease) localStorage.removeItem(offlineLeaseKey);
  } catch { revoked = false; }
  flushingLock = scope;
  try { await lockAccountOfflineWithFlush(); }
  finally { if (flushingLock === scope) flushingLock = undefined; }
  return revoked;
}

export async function hasLockedAccountOfflinePending(): Promise<boolean> {
  if (captureAccountOffline()) return false;
  const identity = identityFor(accountSession());
  if (!identity || !offlineVaultSupported() || isOfflineAccountSession()) return false;
  const key = await transact<IDBValidKey | undefined>('readonly',
    store => store.getKey(idFor(namespaceFor(identity), 'pending-study', 'pending')));
  return key !== undefined;
}

export async function resetAccountOfflineVault(): Promise<void> {
  const identity = identityFor(accountSession());
  if (!identity || !isAccountSessionOpen() || isOfflineAccountSession() || !offlineVaultSupported())
    throw new Error('Sign in before resetting offline study on this device.');
  const namespace = namespaceFor(identity);
  // Notify any unlocked sibling tabs and clear any stored lease for this account
  // BEFORE deleting IndexedDB records so peer tabs stop writing immediately.
  lockAccountOffline(true);
  announceVaultLocked();
  try {
    const raw = JSON.parse(localStorage.getItem(offlineLeaseKey) ?? 'null') as { lease?: Identity } | null;
    if (raw?.lease && typeof raw.lease.owner === 'string' && typeof raw.lease.installation === 'string' &&
        isAccountMode(raw.lease.mode) && namespaceFor(raw.lease) === namespace) {
      localStorage.removeItem(offlineLeaseKey);
    }
  } catch { /* ignore */ }
  await navigator.locks.request(idFor(namespace, 'lock', 'enrollment'), async () => {
    const keys = await transact<IDBValidKey[]>('readonly', store => store.getAllKeys());
    const ownedKeys = keys.filter(key => {
      if (typeof key !== 'string') return false;
      try {
        const parsed = JSON.parse(key) as unknown;
        return Array.isArray(parsed) && parsed[0] === namespace;
      } catch { return false; }
    });
    if (ownedKeys.length > 0) {
      await transact('readwrite', store => {
        const requests = ownedKeys.map(key => store.delete(key));
        return requests[requests.length - 1];
      });
    }
  });
  announceVaultLocked();
  announceKeyChange();
}

async function unlockKey(namespace: string, passphrase: string, enrolling: boolean, verified?: () => boolean): Promise<CryptoKey> {
  const enrollmentId = idFor(namespace, 'enrollment', 'v1');
  const enrollment = await transact<Enrollment | undefined>('readonly', store => store.get(enrollmentId));
  if (enrollment) {
    if ('deviceKey' in enrollment) {
      await unseal(enrollment.deviceKey, enrollmentId, enrollment.verifier);
      return enrollment.deviceKey;
    }
    // Older downloads need their original passphrase once, while signed in.
    // Reuse the verified key so ciphertext and pending edits stay untouched.
    const key = await deriveKey(passphrase, enrollment.salt);
    try { await unseal(key, enrollmentId, enrollment.verifier); }
    catch { throw new Error('Incorrect offline passphrase.'); }
    if (verified) {
      if (!verified()) throw new Error('The active account changed.');
      await transact('readwrite', store => store.put({ deviceKey: key, verifier: enrollment.verifier } satisfies Enrollment, enrollmentId));
    }
    return key;
  }
  if (!enrolling || !verified) throw new Error('Offline study has not been enabled on this device.');
  const deviceKey = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
  const verifier = await seal(deviceKey, enrollmentId, encoder.encode('LinguaRead offline study'));
  if (!verified()) throw new Error('The active account changed.');
  await transact('readwrite', store => store.add({ deviceKey, verifier } satisfies Enrollment, enrollmentId));
  return deviceKey;
}

export async function openVerifiedOfflineVault(passphrase: string, enrolling: boolean) {
  const identity = identityFor(accountSession());
  if (!identity || !isAccountSessionOpen() || isOfflineAccountSession() || !offlineVaultSupported())
    throw new Error('Offline study requires a verified account and a browser with secure storage.');
  const sessionMarker = localStorage.getItem(sessionEvent);
  const credentialsMarker = localStorage.getItem(credentialsChangedEvent);
  const namespace = namespaceFor(identity);
  const unchanged = () => {
    const now = identityFor(accountSession());
    return !!now && now.context === identity.context && namespaceFor(now) === namespace && isAccountSessionOpen() &&
      localStorage.getItem(sessionEvent) === sessionMarker && localStorage.getItem(credentialsChangedEvent) === credentialsMarker &&
      !localStorage.getItem(lockedContext);
  };
  await navigator.locks.request(idFor(namespace, 'lock', 'enrollment'), async () => {
    if (!unchanged()) throw new Error('The active account changed.');
    const key = await unlockKey(namespace, passphrase, enrolling, unchanged);
    const issuedAt = Date.now();
    const lease: Lease = { ...identity, device: true, sessionMarker, credentialsMarker, issuedAt, expiresAt: issuedAt + leaseLength };
    const { iv, data } = await seal(key, JSON.stringify(lease), new Uint8Array(0));
    if (!unchanged()) throw new Error('The active account changed.');
    localStorage.setItem(offlineLeaseKey, JSON.stringify({ lease, iv: [...iv], proof: [...new Uint8Array(data)] }));
    installScope(identity, key, lease);
  });
}

// Reopen on a connected reload only with the same verified account and signed
// lease. A new login, manual lock or account switch requires a fresh opt-in.
export async function resumeDeviceStudy() {
  const identity = identityFor(accountSession());
  const record = readLease();
  if (!record?.lease.device || !identity || !isAccountSessionOpen() || isOfflineAccountSession() ||
      identity.context !== record.lease.context || namespaceFor(identity) !== namespaceFor(record.lease)) return;
  const key = await unlockKey(namespaceFor(identity), '', false);
  await unseal(key, JSON.stringify(record.lease), { iv: new Uint8Array(record.iv), data: new Uint8Array(record.proof).buffer });
  if (JSON.stringify(readLease()) === JSON.stringify(record) && isAccountSessionOpen())
    installScope(identity, key, record.lease);
}

export async function openDisconnectedStudy(passphrase = '') {
  const record = readLease();
  if (!record || isMultiUser() || !offlineVaultSupported()) throw new Error('Reconnect and sign in to enable offline study.');
  const { lease } = record;
  const key = await unlockKey(namespaceFor(lease), passphrase, false);
  await unseal(key, JSON.stringify(lease), { iv: new Uint8Array(record.iv), data: new Uint8Array(record.proof).buffer });
  if (JSON.stringify(readLease()) !== JSON.stringify(record) || isMultiUser()) throw new Error('Offline access expired or the active account changed.');
  bindOfflineAccount({ accountMode: lease.mode, userId: lease.owner, installationId: lease.installation,
    isAuthenticated: true, sessionContext: `offline:${crypto.randomUUID()}`, capabilities: ['offline-study'] });
  installScope(lease, key, lease);
}

export async function readVaultBytes(scope: AccountOfflineScope, group: string, id: string): Promise<ArrayBuffer | undefined> {
  assertScope(scope);
  const label = idFor(scope.namespace, group, id);
  const stored = await transact<Ciphertext | undefined>('readonly', store => store.get(label), scope.controller.signal);
  const value = stored && await unseal(scope.key, label, stored);
  assertScope(scope);
  return value;
}

export async function writeVaultRecords(scope: AccountOfflineScope, group: string,
    values: [id: string, value: BufferSource | undefined][], signal?: AbortSignal) {
  assertScope(scope);
  if (signal?.aborted) throw signal.reason;
  const records = await Promise.all(values.map(async ([id, value]) => {
    const label = idFor(scope.namespace, group, id);
    return { label, stored: value && await seal(scope.key, label, value) };
  }));
  assertScope(scope);
  const controller = new AbortController();
  const abort = () => controller.abort();
  scope.controller.signal.addEventListener('abort', abort, { once: true });
  signal?.addEventListener('abort', abort, { once: true });
  try {
    if (signal?.aborted || scope.controller.signal.aborted) abort();
    await transact('readwrite', store => {
      assertScope(scope);
      const requests: IDBRequest[] = records.map(({ label, stored }) => stored ? store.put(stored, label) : store.delete(label));
      return requests[requests.length - 1];
    }, controller.signal);
    assertScope(scope);
  } finally {
    scope.controller.signal.removeEventListener('abort', abort);
    signal?.removeEventListener('abort', abort);
  }
}

export const writeVaultBytes = (scope: AccountOfflineScope, group: string, id: string, value: BufferSource, signal?: AbortSignal) =>
  writeVaultRecords(scope, group, [[id, value]], signal);

export async function readVaultJson<T>(scope: AccountOfflineScope, group: string, id: string): Promise<T | undefined> {
  const bytes = await readVaultBytes(scope, group, id);
  return bytes && JSON.parse(decoder.decode(bytes)) as T;
}

export const writeVaultJson = (scope: AccountOfflineScope, group: string, id: string, value: unknown) =>
  writeVaultBytes(scope, group, id, encoder.encode(JSON.stringify(value)));

export async function withVaultLock<T>(scope: AccountOfflineScope, group: string, operation: () => Promise<T>): Promise<T> {
  assertScope(scope);
  return navigator.locks.request(idFor(scope.namespace, 'lock', group), { signal: scope.controller.signal }, async () => {
    assertScope(scope);
    return operation();
  });
}
