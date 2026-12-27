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

  test('lockAccountOfflineWithFlush awaits registered async flush while key is open, broadcasts vault-locked, and avoids session-ended in connected mode', async () => {
    const session = await import('../utils/accountSession');
    const offline = await import('../utils/offline/accountOffline');
    const events = await import('../utils/offline/events');

    session.bindAccount(makeAccount('user-a'));
    await offline.openVerifiedOfflineVault('correct-horse-passphrase', true);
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
    await offline.openVerifiedOfflineVault('correct-horse-passphrase', false);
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
    await offline.openVerifiedOfflineVault('sync-passphrase-1234', true);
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
    await offline.openVerifiedOfflineVault('sync-passphrase-1234', false);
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
    await offline.openVerifiedOfflineVault('user-a-passphrase-1', true);
    const scopeA = offline.captureAccountOffline()!;
    await offline.writeVaultJson(scopeA, 'pending-study', 'queue', { next: 1, ops: [] });
    expect(await offline.accountOfflineIsEnrolled()).toBe(true);
    offline.lockAccountOffline(false);

    // Switch to a fresh module instance for User B, enroll, lock, and reset from the locked tab.
    vi.resetModules();
    const sessionB = await import('../utils/accountSession');
    const offlineB = await import('../utils/offline/accountOffline');
    sessionB.bindAccount(makeAccount('user-b'));
    await offlineB.openVerifiedOfflineVault('user-b-passphrase-2', true);
    const scopeB = offlineB.captureAccountOffline()!;
    await offlineB.writeVaultJson(scopeB, 'pending-study', 'queue', { next: 7, ops: [] });
    offlineB.lockAccountOffline(false);

    const beforeResetMarker = localStorage.getItem(sessionB.vaultLockedEvent);
    await offlineB.resetAccountOfflineVault();
    expect(localStorage.getItem(sessionB.vaultLockedEvent)).not.toBe(beforeResetMarker);
    expect(await offlineB.accountOfflineIsEnrolled()).toBe(false);

    // User A's enrollment and encrypted record remain intact.
    vi.resetModules();
    const sessionA2 = await import('../utils/accountSession');
    const offlineA2 = await import('../utils/offline/accountOffline');
    sessionA2.bindAccount(makeAccount('user-a'));
    expect(await offlineA2.accountOfflineIsEnrolled()).toBe(true);
    await offlineA2.openVerifiedOfflineVault('user-a-passphrase-1', false);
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
