import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import 'fake-indexeddb/auto';
import { indexedDB as fakeIdb } from 'fake-indexeddb';
import type { AccountStatus } from '../utils/accountSession';

function makeAccount(userId: string, context = `ctx-${userId}`): AccountStatus {
  return {
    accountMode: 'shared-local',
    isAuthenticated: true,
    userId,
    installationId: 'install-1',
    displayName: `User ${userId}`,
    capabilities: ['offline-study', 'personal-backup', 'decks', 'audio'],
    sessionContext: context,
  };
}

function installWebLocks() {
  Object.defineProperty(navigator, 'locks', {
    configurable: true,
    value: {
      request: async (_name: string, optsOrCb: unknown, maybeCb?: (lock: object) => Promise<unknown>) => {
        const cb = typeof optsOrCb === 'function' ? optsOrCb : maybeCb!;
        return cb({});
      },
    },
  });
}

async function resetOfflineDb() {
  await new Promise<void>(resolve => {
    const req = fakeIdb.deleteDatabase('lingua-read-account-offline-v1');
    req.onsuccess = () => resolve();
    req.onerror = () => resolve();
    req.onblocked = () => resolve();
  });
}

describe('Phase 5 review regressions: offline vault, sync queue and UI parity', () => {
  beforeEach(async () => {
    vi.resetModules();
    localStorage.clear();
    localStorage.setItem('linguaReadAccountMode', 'shared-local');
    installWebLocks();
    await resetOfflineDb();
  });

  afterEach(async () => {
    vi.restoreAllMocks();
    await resetOfflineDb();
  });

  test('upgrades previous encrypted downloads only after verifying the original passphrase', async () => {
    const session = await import('../utils/accountSession');
    const offline = await import('../utils/offline/accountOffline');
    session.bindAccount(makeAccount('user-a'));
    const namespace = JSON.stringify(['install-1', 'shared-local', 'user-a']);
    const label = JSON.stringify([namespace, 'enrollment', 'v1']);
    const record = JSON.stringify([namespace, 'pending-study', 'queue']);
    const encoder = new TextEncoder();
    const salt = crypto.getRandomValues(new Uint8Array(16));
    const password = 'synthetic original offline passphrase';
    const source = await crypto.subtle.importKey('raw', encoder.encode(password), 'PBKDF2', false, ['deriveKey']);
    const key = await crypto.subtle.deriveKey({ name: 'PBKDF2', salt, iterations: 600_000, hash: 'SHA-256' },
      source, { name: 'AES-GCM', length: 256 }, false, ['encrypt']);
    const encrypt = async (id: string, value: string) => {
      const iv = crypto.getRandomValues(new Uint8Array(12));
      const data = await crypto.subtle.encrypt({ name: 'AES-GCM', iv, additionalData: encoder.encode(id) }, key, encoder.encode(value));
      return { iv, data };
    };
    const verifier = await encrypt(label, 'LinguaRead offline study');
    const ops = [{ type: 'srsReview', id: 1, enqueuedAt: Date.now(), payload: { cardId: 7, grade: 4 } }];
    const pending = await encrypt(record, JSON.stringify({ next: 2, ops }));
    const queue = await import('../utils/offline/syncQueue');
    await new Promise<void>((resolve, reject) => {
      const open = fakeIdb.open('lingua-read-account-offline-v1', 1);
      open.onupgradeneeded = () => open.result.createObjectStore('encrypted-records');
      open.onsuccess = () => {
        const tx = open.result.transaction('encrypted-records', 'readwrite');
        tx.objectStore('encrypted-records').put({ salt, verifier }, label);
        tx.objectStore('encrypted-records').put(pending, record);
        tx.oncomplete = () => { open.result.close(); resolve(); };
        tx.onabort = () => reject(tx.error);
      };
      open.onerror = () => reject(open.error);
    });
    expect(await offline.accountOfflineEnrollment()).toBe('passphrase');
    await expect(offline.openVerifiedOfflineVault('incorrect', false)).rejects.toThrow('Incorrect offline passphrase');
    expect(await offline.accountOfflineEnrollment()).toBe('passphrase');
    await offline.openVerifiedOfflineVault(password, false);
    expect(await offline.accountOfflineEnrollment()).toBe('device');
    offline.lockAccountOffline(false);
    await offline.resumeDeviceStudy();
    const scope = offline.captureAccountOffline()!;
    expect(scope.key.extractable).toBe(false);
    expect(await queue.listPending()).toEqual(ops);
    await offline.disableOfflineAccess();
    expect(offline.hasOfflineAdmission()).toBe(false);
    await offline.resumeDeviceStudy();
    expect(offline.captureAccountOffline()).toBeUndefined();
    await offline.openVerifiedOfflineVault('', false);
    expect(await queue.listPending()).toEqual(ops);
    offline.lockAccountOffline(false);
  });

  test('manual lock revokes before flush even when the clock went backwards', async () => {
    const session = await import('../utils/accountSession');
    const offline = await import('../utils/offline/accountOffline');
    session.bindAccount(makeAccount('user-a'));
    await offline.openVerifiedOfflineVault('', true);
    const renewed = JSON.parse(localStorage.getItem(offline.offlineLeaseKey)!);
    renewed.lease.issuedAt += 500;
    renewed.lease.expiresAt += 500;
    localStorage.setItem(offline.offlineLeaseKey, JSON.stringify(renewed));
    vi.spyOn(Date, 'now').mockReturnValue(Date.now() - 120000);
    const stop = offline.registerOfflineVaultFlush(() => Promise.resolve());
    const closing = offline.disableOfflineAccess();
    expect(localStorage.getItem(offline.offlineLeaseKey)).toBeNull();
    expect(offline.offlineNeedsPassphrase()).toBe(false);
    expect(await closing).toBe(true);
    stop();
  });

  test('an old tab cannot revoke a replacement admission during verification or lock', async () => {
    const session = await import('../utils/accountSession');
    const offline = await import('../utils/offline/accountOffline');
    session.bindAccount(makeAccount('user-a'));
    await offline.openVerifiedOfflineVault('', true);
    const next = JSON.parse(localStorage.getItem(offline.offlineLeaseKey)!);
    next.lease.context = 'another-session';
    localStorage.setItem(offline.offlineLeaseKey, JSON.stringify(next));
    offline.noteVerifiedOfflineAccount(makeAccount('user-a'));
    await offline.disableOfflineAccess();
    expect(localStorage.getItem(offline.offlineLeaseKey)).toBe(JSON.stringify(next));
  });

  test.each(['JSON', 'media'])('%s denial removes only the matching offline permission', async kind => {
    const session = await import('../utils/accountSession');
    const offline = await import('../utils/offline/accountOffline');
    session.bindAccount(makeAccount('user-a'));
    await offline.openVerifiedOfflineVault('', true);
    session.checkSessionResponse(503);
    expect(offline.hasOfflineAdmission()).toBe(true);
    const raw = localStorage.getItem(offline.offlineLeaseKey)!;
    if (kind === 'media') {
      const { handleUnauthorized } = await import('../utils/api/client');
      handleUnauthorized();
    } else {
      expect(() => session.checkSessionResponse(401)).toThrow();
    }
    expect(session.isAccountSessionOpen()).toBe(false);
    expect(offline.hasOfflineAdmission()).toBe(false);
    const other = JSON.parse(raw);
    other.lease.context = 'another-session';
    localStorage.setItem(offline.offlineLeaseKey, JSON.stringify(other));
    expect(() => session.checkSessionResponse(409, { code: 'stale_context' })).toThrow();
    expect(localStorage.getItem(offline.offlineLeaseKey)).toBe(JSON.stringify(other));
  });

  test('lockAccountOfflineWithFlush awaits registered async flush while key is open, broadcasts vault-locked, and avoids session-ended in connected mode', async () => {
    const session = await import('../utils/accountSession');
    const offline = await import('../utils/offline/accountOffline');
    const events = await import('../utils/offline/events');

    session.bindAccount(makeAccount('user-a'));
    await offline.openVerifiedOfflineVault('', true);
    expect(offline.captureAccountOffline()).toBeDefined();

    let flushCompletedWithOpenScope = false;
    let sessionEndedFired = false;
    const stopFlush = offline.registerOfflineVaultFlush(async () => {
      await Promise.resolve();
      flushCompletedWithOpenScope = !!offline.captureAccountOffline();
    });
    const stopEnded = events.subscribeOfflineEvent('session-ended', () => { sessionEndedFired = true; });

    const beforeMarker = localStorage.getItem(session.vaultLockedEvent);
    await offline.lockAccountOfflineWithFlush();

    expect(flushCompletedWithOpenScope).toBe(true);
    expect(offline.captureAccountOffline()).toBeUndefined();
    expect(sessionEndedFired).toBe(false);
    expect(localStorage.getItem(session.vaultLockedEvent)).not.toBe(beforeMarker);

    // Re-unlock and confirm receiving a sibling tab's storage event locks this tab too.
    await offline.openVerifiedOfflineVault('', false);
    expect(offline.captureAccountOffline()).toBeDefined();
    window.dispatchEvent(new StorageEvent('storage', { key: session.vaultLockedEvent, newValue: 'sibling-lock' }));
    expect(offline.captureAccountOffline()).toBeUndefined();

    stopFlush();
    stopEnded();
  });

  test('locked vault surfaces pending sync work, prunes lessonPositions after drain, and does not wipe queue on non-JSON 403', async () => {
    const authApi = await import('../utils/api/auth');
    const account = makeAccount('user-sync');
    vi.spyOn(authApi, 'authStatus').mockResolvedValue({ authenticated: true, account } as Awaited<ReturnType<typeof authApi.authStatus>>);

    const session = await import('../utils/accountSession');
    const offline = await import('../utils/offline/accountOffline');
    const queue = await import('../utils/offline/syncQueue');
    const { default: OfflineIndicator } = await import('../components/offline/OfflineIndicator');

    session.bindAccount(account);
    await offline.openVerifiedOfflineVault('', true);
    expect(await offline.hasLockedAccountOfflinePending()).toBe(false);

    await queue.enqueue({
      type: 'audioLessonProgress',
      payload: { textId: 42, position: 120, clientUpdatedAt: '2026-12-26T10:00:00.000Z', owner: 'user-sync' },
    }, 'audioLessonProgress:42');
    expect(await queue.readAccountLessonPosition('user-sync', 42)).toEqual({
      position: 120,
      timestamp: Date.parse('2026-12-26T10:00:00.000Z'),
    });

    // Lock the vault: OfflineIndicator must surface the locked pending badge.
    offline.lockAccountOffline(false);
    expect(await offline.hasLockedAccountOfflinePending()).toBe(true);

    const { unmount } = render(
      <MemoryRouter>
        <OfflineIndicator handlers={{} as never} />
      </MemoryRouter>
    );
    await waitFor(() => {
      expect(screen.getByTestId('offline-locked-pending')).toHaveTextContent('Unlock offline study to sync');
    });
    unmount();

    // Unlock and verify a proxy/WAF non-JSON 403 is retryable (does NOT delete the queued op).
    await offline.openVerifiedOfflineVault('', false);
    const wafResult = await queue.drain({
      srsReview: async () => {},
      wordStatusUpdate: async () => {},
      wordCreate: async () => {},
      logListening: async () => {},
      audiobookProgress: async () => {},
      audioLessonProgress: async () => { throw { status: 403, body: '<html>Forbidden</html>' }; },
      sentenceRead: async () => {},
      lastRead: async () => {},
      bookmarkSet: async () => {},
    });
    expect(wafResult.failed).toBe(1);
    expect(await queue.pending()).toBe(1);

    // Terminal API 404 drops the op, reports `rejected: 1`, and prunes stale lessonPositions + queue key.
    const terminalResult = await queue.drain({
      srsReview: async () => {},
      wordStatusUpdate: async () => {},
      wordCreate: async () => {},
      logListening: async () => {},
      audiobookProgress: async () => {},
      audioLessonProgress: async () => { throw { status: 404, body: { message: 'Deleted' } }; },
      sentenceRead: async () => {},
      lastRead: async () => {},
      bookmarkSet: async () => {},
    });
    expect(terminalResult.rejected).toBe(1);
    expect(await queue.pending()).toBe(0);
    expect(await queue.readAccountLessonPosition('user-sync', 42)).toBeUndefined();

    // Queue IDs remain strictly monotonic across empty-queue boundaries (no ID collision).
    const nextOp = await queue.enqueue({
      type: 'lastRead',
      payload: { bookId: 1, textId: 2, clientUpdatedAt: '2026-12-26T10:05:00.000Z' },
    });
    expect(nextOp.id).toBeGreaterThan(1);
    await queue.removePending(op => op.id === nextOp.id);

    offline.lockAccountOffline(false);
    expect(await offline.hasLockedAccountOfflinePending()).toBe(false);
  });

  test('resetAccountOfflineVault wipes only the active account namespace, broadcasts lock from a locked tab, and preserves peer profile data', async () => {
    const session = await import('../utils/accountSession');
    const offline = await import('../utils/offline/accountOffline');

    // Enroll and write data for User A.
    session.bindAccount(makeAccount('user-a'));
    await offline.openVerifiedOfflineVault('', true);
    const scopeA = offline.captureAccountOffline()!;
    await offline.writeVaultJson(scopeA, 'pending-study', 'queue', { next: 1, ops: [] });
    expect(await offline.accountOfflineEnrollment()).toBe('device');
    offline.lockAccountOffline(false);

    // Switch to a fresh module instance for User B, enroll, lock, and reset from the locked tab.
    vi.resetModules();
    const sessionB = await import('../utils/accountSession');
    const offlineB = await import('../utils/offline/accountOffline');
    sessionB.bindAccount(makeAccount('user-b'));
    await offlineB.openVerifiedOfflineVault('', true);
    const scopeB = offlineB.captureAccountOffline()!;
    await offlineB.writeVaultJson(scopeB, 'pending-study', 'queue', { next: 7, ops: [] });
    offlineB.lockAccountOffline(false);

    const beforeResetMarker = localStorage.getItem(sessionB.vaultLockedEvent);
    await offlineB.resetAccountOfflineVault();
    expect(localStorage.getItem(sessionB.vaultLockedEvent)).not.toBe(beforeResetMarker);
    expect(await offlineB.accountOfflineEnrollment()).toBe('none');

    // User A's enrollment and encrypted record remain intact.
    vi.resetModules();
    const sessionA2 = await import('../utils/accountSession');
    const offlineA2 = await import('../utils/offline/accountOffline');
    sessionA2.bindAccount(makeAccount('user-a'));
    expect(await offlineA2.accountOfflineEnrollment()).toBe('device');
    await offlineA2.openVerifiedOfflineVault('', false);
    const readA = await offlineA2.readVaultJson<{ next: number }>(offlineA2.captureAccountOffline()!, 'pending-study', 'queue');
    expect(readA?.next).toBe(1);
  });

  test('QuickAddCard respects audio capability in multi-user modes', async () => {
    const session = await import('../utils/accountSession');
    session.bindAccount({ ...makeAccount('user-no-audio'), capabilities: ['offline-study'] });
    const { default: QuickAddCard } = await import('../components/home/QuickAddCard');

    render(
      <MemoryRouter>
        <QuickAddCard />
      </MemoryRouter>
    );
    expect(screen.queryByText('Add audio')).not.toBeInTheDocument();
  });

  test('TermsPage renders export format selector (Simple CSV, Context CSV, Anki notes) in multi-user modes', async () => {
    const api = await import('../utils/api');
    vi.spyOn(api, 'getAllLanguages').mockResolvedValue([
      { languageId: 1, name: 'Spanish', code: 'es' } as never,
    ]);
    vi.spyOn(api, 'getPaginatedWordsByLanguage').mockResolvedValue({
      items: [],
      totalCount: 0,
      page: 1,
      pageSize: 50,
      totalPages: 0,
    } as never);

    const session = await import('../utils/accountSession');
    session.bindAccount(makeAccount('user-terms'));
    const { default: TermsPage } = await import('../pages/TermsPage');

    render(
      <MemoryRouter>
        <TermsPage />
      </MemoryRouter>
    );
    const selector = await screen.findByLabelText('Export format');
    expect(selector).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'Context CSV' })).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'Anki notes (.txt)' })).toBeInTheDocument();
  });
});
