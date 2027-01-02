import 'fake-indexeddb/auto';
import React, { useState } from 'react';
import '@testing-library/jest-dom';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';

const originalLocation = window.location;
const originalBroadcastChannel = globalThis.BroadcastChannel;
const originalHiddenDescriptor = Object.getOwnPropertyDescriptor(document, 'hidden');

function mockLocationReplace() {
  const replace = vi.fn();
  Object.defineProperty(window, 'location', {
    configurable: true,
    writable: true,
    value: {
      ...originalLocation,
      pathname: '/app',
      hash: '',
      replace,
      reload: vi.fn(),
    },
  });
  return replace;
}

function setDocumentHidden(hidden: boolean) {
  Object.defineProperty(document, 'hidden', {
    configurable: true,
    get: () => hidden,
  });
}

describe('multi-user security & isolation regressions', () => {
  beforeEach(() => {
    vi.resetModules();
    localStorage.clear();
    sessionStorage.clear();
    setDocumentHidden(false);
  });

  afterEach(() => {
    cleanup();
    vi.doUnmock('../utils/api');
    vi.doUnmock('../utils/api/auth');
    vi.doUnmock('../utils/accountBootstrap');
    vi.doUnmock('../utils/accountLinks');
    vi.doUnmock('../utils/browserTts');
    vi.doUnmock('../utils/store');
    vi.restoreAllMocks();
    vi.useRealTimers();
    localStorage.clear();
    sessionStorage.clear();
    Object.defineProperty(window, 'location', {
      configurable: true,
      writable: true,
      value: originalLocation,
    });
    if (originalBroadcastChannel) {
      globalThis.BroadcastChannel = originalBroadcastChannel;
    } else {
      delete (globalThis as { BroadcastChannel?: unknown }).BroadcastChannel;
    }
    if (originalHiddenDescriptor) {
      Object.defineProperty(document, 'hidden', originalHiddenDescriptor);
    }
  });

  test('live legacy tab transitioning to multi-user reloads and aborts stale settings flushes', async () => {
    const replaceSpy = mockLocationReplace();
    const authStatusMock = vi.fn()
      .mockResolvedValueOnce({ authenticated: true, localMode: true, needsSetup: false, user: { id: 'owner' } })
      .mockResolvedValueOnce({
        authenticated: false,
        account: {
          accountMode: 'shared-local',
          setupState: 'ready',
          isAuthenticated: false,
        },
      });

    vi.doMock('../utils/api', () => ({
      authStatus: authStatusMock,
      authLogin: vi.fn(),
      authLogout: vi.fn(),
      authSetup: vi.fn(),
    }));
    vi.doMock('../utils/accountBootstrap', () => ({
      prepareAccountBrowser: vi.fn().mockResolvedValue(undefined),
    }));

    const { useAuthStore, useLibraryStore } = await import('../utils/store');
    await useAuthStore.getState().checkAuth();
    expect(useAuthStore.getState().localMode).toBe(true);

    useLibraryStore.setState({
      texts: [{ textId: 9, title: 'Legacy Text', languageName: 'Spanish', createdAt: '', tag: null, isAudioLesson: false, isFinished: false, readCount: 0, listenCount: 0, totalWords: 10, knownWords: 2, imagePath: null, unknownWords: 8, unknownWordPercentage: 80 }],
    });

    await useAuthStore.getState().checkAuth();

    expect(replaceSpy).toHaveBeenCalledWith('/');
    expect(useLibraryStore.getState().texts).toHaveLength(0);
    expect(useAuthStore.getState().isAuthenticated).toBe(false);
    expect(localStorage.getItem('linguaReadAccountMode')).toBe('shared-local');

    // Queued settings update captured under Profile A must abort after bindAccount switches context to Profile B.
    vi.resetModules();
    const fetchSpy = vi.fn().mockResolvedValue(new Response(null, { status: 204 }));
    vi.stubGlobal('fetch', fetchSpy);
    const sessionMod = await import('../utils/accountSession');
    sessionMod.bindAccount({
      accountMode: 'shared-local',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'user-a',
      sessionContext: 'ctx-a',
      capabilities: ['study'],
    });
    const { updateUserSettings } = await import('../utils/api/settings');

    // Queue patch while Profile A is active (queued promise awaits inside), or trigger switch before fetch fires.
    let resolveFirst!: () => void;
    const firstGate = new Promise<void>(r => { resolveFirst = r; });
    fetchSpy.mockImplementationOnce(async () => {
      await firstGate;
      return new Response(JSON.stringify({}), { status: 200 });
    });

    const p1 = updateUserSettings({ textSize: 18 });
    const p2 = updateUserSettings({ textSize: 22 });

    await vi.waitFor(() => {
      expect(fetchSpy).toHaveBeenCalledTimes(1);
    });
    sessionMod.invalidateAccount();
    resolveFirst();
    await Promise.allSettled([p1, p2]);

    // p2 captured ctx-a when enqueued and must NOT send after session invalidation/switch.
    expect(fetchSpy).toHaveBeenCalledTimes(1);
    vi.unstubAllGlobals();
  });

  test('syncQueue.drain preserves audioLessonProgress and audioPos:pending:* on 403 capability_unavailable', async () => {
    const syncQueue = await import('../utils/offline/syncQueue');
    const { ApiError } = await import('../utils/api/client');
    const { pendingDownloadPositions, rememberDownloadPosition } = await import('../utils/offline/downloadProgress');

    await syncQueue.clearAll();
    rememberDownloadPosition('user-1', 42, { position: 120, clientUpdatedAt: '2026-12-13T10:00:00Z' });
    await syncQueue.enqueue({
      type: 'audioLessonProgress',
      payload: { textId: 42, position: 120, clientUpdatedAt: '2026-12-13T10:00:00Z' },
    });

    const audioHandler = vi.fn().mockRejectedValue(
      new ApiError('Unavailable', 403, { code: 'capability_unavailable' })
    );

    const result = await syncQueue.drain({
      srsReview: vi.fn(),
      wordStatusUpdate: vi.fn(),
      wordCreate: vi.fn(),
      logListening: vi.fn(),
      audiobookProgress: vi.fn(),
      audioLessonProgress: audioHandler,
      sentenceRead: vi.fn(),
      lastRead: vi.fn(),
      bookmarkSet: vi.fn(),
    });

    expect(result.succeeded).toBe(0);
    expect(await syncQueue.pending()).toBe(1);
    expect(pendingDownloadPositions('user-1')).toEqual([
      expect.objectContaining({ textId: 42, position: 120 }),
    ]);
  });

  test('SessionGuard hides content synchronously on pagehide/bfcache return, blocks capture keydown while checking, and keeps TermsImport state across unavailable', async () => {
    let resolveAuth!: (v: unknown) => void;
    const authPending = new Promise(r => { resolveAuth = r; });
    const authStatusMock = vi.fn().mockReturnValue(authPending);

    vi.doMock('../utils/api/auth', () => ({
      authStatus: authStatusMock,
      AuthStatusUnavailable: class extends Error {},
      serverNow: () => Date.now(),
    }));

    const sessionMod = await import('../utils/accountSession');
    sessionMod.bindAccount({
      accountMode: 'online',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'user-1',
      sessionContext: 'ctx-1',
      capabilities: ['study'],
    });
    const { SessionGuard } = await import('../components/Accounts');

    function StatefulProbe() {
      const [draft, setDraft] = useState('unsaved-import');
      return (
        <div>
          <input aria-label="draft" value={draft} onChange={e => setDraft(e.target.value)} />
        </div>
      );
    }

    render(
      <SessionGuard>
        <StatefulProbe />
      </SessionGuard>
    );

    const input = screen.getByLabelText('draft') as HTMLInputElement;
    fireEvent.change(input, { target: { value: 'edited-before-outage' } });

    // Trigger pagehide/pageshow bfcache return + keydown capture BEFORE offlineCheck outage activates.
    const pageShowPersisted = Object.assign(new Event('pageshow'), { persisted: true });
    act(() => {
      window.dispatchEvent(new Event('pagehide'));
      window.dispatchEvent(pageShowPersisted);
    });

    expect(input.closest('[hidden]')).not.toBeNull();

    const keySpy = vi.fn();
    input.addEventListener('keydown', keySpy);
    const keyEvt = new KeyboardEvent('keydown', { key: 'a', bubbles: true, cancelable: true });
    input.dispatchEvent(keyEvt);
    expect(keySpy).not.toHaveBeenCalled();

    // Transient server outage puts SessionGuard into offlineCheck while keeping StatefulProbe mounted.
    act(() => {
      window.dispatchEvent(new Event('linguaread:unavailable'));
    });
    expect(screen.getByText('Unable to verify session')).toBeInTheDocument();
    expect((screen.getByLabelText('draft') as HTMLInputElement).value).toBe('edited-before-outage');

    // Resolve initial check + click Retry to settle after outage -> Study session closed.
    resolveAuth({
      account: {
        accountMode: 'online',
        setupState: 'ready',
        needsSetup: false,
        isAuthenticated: false,
      },
    });
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    });
    await waitFor(() => {
      expect(screen.getByText('Study session closed')).toBeInTheDocument();
    });
  });

  test('announceChange succeeds and notifies BroadcastChannel when localStorage throws QuotaExceededError', async () => {
    const posted: unknown[] = [];
    class FakeBroadcastChannel {
      name: string;
      constructor(name: string) { this.name = name; }
      postMessage(msg: unknown) { posted.push(msg); }
      addEventListener() {}
      removeEventListener() {}
      close() {}
    }
    globalThis.BroadcastChannel = FakeBroadcastChannel as unknown as typeof BroadcastChannel;

    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new DOMException('Quota exceeded', 'QuotaExceededError');
    });

    const { announceChange } = await import('../utils/accountSession');
    expect(() => announceChange()).not.toThrow();
    expect(posted).toEqual([{ type: 'session-changed' }]);
  });

  test('signOutAccount offline keeps lock UI without replace, dispatches unconfirmed logout, and completes retry when localStorage throws', async () => {
    const replaceSpy = mockLocationReplace();
    const { bindAccount, accountHeaders } = await import('../utils/accountSession');
    bindAccount({
      accountMode: 'online',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'u1',
      sessionContext: 'ctx-logout',
      capabilities: ['study'],
    });

    const { SessionGuard } = await import('../components/Accounts');
    render(
      <SessionGuard>
        <div>Protected study body</div>
      </SessionGuard>
    );

    const fetchMock = vi.fn().mockRejectedValueOnce(new TypeError('Failed to fetch'));
    vi.stubGlobal('fetch', fetchMock);
    const { signOutAccount } = await import('../utils/api/accounts');

    await act(async () => {
      await signOutAccount();
    });

    expect(replaceSpy).not.toHaveBeenCalled();
    expect(() => accountHeaders()).toThrow(/Session ended/);
    expect(await screen.findByText('Sign-out unconfirmed')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Retry sign-out' })).toBeInTheDocument();

    // Retry while localStorage throws; POST /api/auth/logout succeeds with context and reloads.
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => { throw new Error('blocked'); });
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new Error('blocked'); });
    vi.spyOn(Storage.prototype, 'removeItem').mockImplementation(() => { throw new Error('blocked'); });
    fetchMock.mockResolvedValueOnce(new Response(null, { status: 204 }));

    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Retry sign-out' }));
    });

    await waitFor(() => {
      expect(replaceSpy).toHaveBeenCalledWith('/');
    });
    expect(fetchMock).toHaveBeenCalledTimes(2);
    vi.unstubAllGlobals();
  });

  test('a reset for another account keeps a failed sign-out visible and retries its original context with storage blocked', async () => {
    const replaceSpy = mockLocationReplace();
    vi.doMock('../utils/accountLinks', () => ({ grantAction: 'reset-password', grantToken: 'reset-link', hasGrant: () => true }));
    const account = { accountMode: 'online' as const, setupState: 'ready', isAuthenticated: true,
      sessionContext: 'original-reader', userId: 'original-user' };
    const { bindAccount } = await import('../utils/accountSession');
    bindAccount(account);
    const logout = vi.fn().mockResolvedValueOnce(new Response(null, { status: 503 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }));
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, options: RequestInit) => {
      const path = String(input);
      if (path.endsWith('/auth/online/preview')) return Response.json({ email: 'another-reader@example.test' });
      if (path.endsWith('/auth/online/reset-password')) return new Response(null, { status: 204 });
      if (path.endsWith('/auth/status')) return Response.json(account);
      if (path.endsWith('/auth/logout')) return logout(options);
      return new Response(null, { status: 404 });
    }));

    const { AccountGate } = await import('../components/Accounts');
    render(<AccountGate />);
    await screen.findByText('another-reader@example.test');
    fireEvent.change(screen.getByLabelText('New password', { exact: false }), { target: { value: 'synthetic-new-password' } });
    fireEvent.click(screen.getByRole('button', { name: 'Reset password' }));
    const signOut = await screen.findByRole('button', { name: 'Sign out to switch accounts' });
    for (const method of ['getItem', 'setItem', 'removeItem'] as const) {
      vi.spyOn(Storage.prototype, method).mockImplementation(() => { throw new Error('Storage unavailable'); });
    }
    fireEvent.click(signOut);
    expect(await screen.findByRole('heading', { name: 'Sign-out unconfirmed' })).toBeVisible();
    expect(screen.queryByRole('link', { name: 'Return to LinguaRead' })).not.toBeInTheDocument();
    expect(replaceSpy).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Retry sign-out' }));
    await waitFor(() => expect(replaceSpy).toHaveBeenCalledWith('/'));
    expect(logout.mock.calls.map(([options]) => options.headers['X-LinguaRead-Context']))
      .toEqual(['original-reader', 'original-reader']);
  });

  test('StudyImage rejects image/svg+xml without calling URL.createObjectURL', async () => {
    const createObjectUrlSpy = vi.fn(() => 'blob:should-not-happen');
    Object.defineProperty(URL, 'createObjectURL', { configurable: true, writable: true, value: createObjectUrlSpy });
    Object.defineProperty(URL, 'revokeObjectURL', { configurable: true, writable: true, value: vi.fn() });

    const { bindAccount } = await import('../utils/accountSession');
    bindAccount({
      accountMode: 'online',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'u1',
      sessionContext: 'ctx-img',
      capabilities: ['study'],
    });

    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(
      new Response(new Blob(['<svg xmlns="http://www.w3.org/2000/svg"/>'], { type: 'image/svg+xml' }), {
        status: 200,
        headers: { 'Content-Type': 'image/svg+xml' },
      })
    ));

    const { StudyImage } = await import('../components/StudyImage');
    render(<StudyImage src="/epub_assets/u1/1/evil.svg" alt="evil" />);

    await waitFor(() => {
      expect(globalThis.fetch).toHaveBeenCalled();
    });
    expect(createObjectUrlSpy).not.toHaveBeenCalled();
    vi.unstubAllGlobals();
  });

  test('AccountGate handles verify conflict, expired reset link, resend debounce, and Retry grant preservation', async () => {
    // 1) Startup outage with grant -> Retry calls checkAuth() preserving grant instead of reloading
    vi.doMock('../utils/accountLinks', () => ({
      grantAction: 'verify',
      grantToken: 'verify-tok-1',
      hasGrant: () => true,
    }));
    const checkAuthMock = vi.fn().mockResolvedValue(undefined);
    vi.doMock('../utils/store', () => ({
      useAuthStore: { getState: () => ({ checkAuth: checkAuthMock }) },
    }));
    const { bindAccount } = await import('../utils/accountSession');
    bindAccount({
      accountMode: 'online',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'u1',
      sessionContext: 'ctx-active',
      capabilities: ['study'],
    });

    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(
      new Response(JSON.stringify({ email: 'other@example.test' }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      })
    ));

    const { AccountGate } = await import('../components/Accounts');
    render(<AccountGate error="Temporary outage" />);
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(checkAuthMock).toHaveBeenCalledTimes(1);

    // 2) verify link while unrelated session is active warns and renders Sign out to switch accounts after submit
    cleanup();
    const fetchMock2 = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/auth/online/preview')) {
        return new Response(JSON.stringify({ email: 'other@example.test' }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        });
      }
      if (url.endsWith('/auth/online/verify')) {
        return new Response(null, { status: 204 });
      }
      if (url.endsWith('/auth/status')) {
        return new Response(JSON.stringify({
          authenticated: true,
          account: {
            accountMode: 'online',
            setupState: 'ready',
            needsSetup: false,
            isAuthenticated: true,
            userId: 'u1',
            sessionContext: 'ctx-active',
            capabilities: ['study'],
          },
        }), { status: 200, headers: { 'Content-Type': 'application/json' } });
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock2);
    render(<AccountGate />);
    const pwdInput = await screen.findByLabelText(/New password/i);
    fireEvent.change(pwdInput, { target: { value: 'CorrectHorseBattery1!' } });
    fireEvent.click(screen.getByRole('button', { name: 'Verify and set password' }));
    expect(await screen.findByText('Sign out to switch accounts')).toBeInTheDocument();

    // 2) expired reset-password renders Request a new reset link + resend verification debounces double clicks
    cleanup();
    vi.resetModules();
    vi.doMock('../utils/accountLinks', () => ({
      grantAction: 'reset-password',
      grantToken: 'reset-tok-1',
      hasGrant: () => true,
    }));
    const sessionMod2 = await import('../utils/accountSession');
    sessionMod2.bindAccount({
      accountMode: 'online',
      setupState: 'ready',
      isAuthenticated: false,
    });
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(
      new Response(JSON.stringify({ message: 'This link has expired.' }), {
        status: 400,
        headers: { 'Content-Type': 'application/json' },
      })
    ));
    const accounts2 = await import('../components/Accounts');
    render(<accounts2.AccountGate />);
    expect(await screen.findByText('Request a new reset link')).toBeInTheDocument();

    // Resend verification double-click debounce
    cleanup();
    vi.resetModules();
    vi.doMock('../utils/accountLinks', () => ({
      grantAction: 'verify',
      grantToken: 'verify-tok-2',
      hasGrant: () => true,
    }));
    const sessionMod3 = await import('../utils/accountSession');
    sessionMod3.bindAccount({
      accountMode: 'online',
      setupState: 'ready',
      isAuthenticated: false,
    });
    let resolveResend!: (r: Response) => void;
    const resendPending = new Promise<Response>(r => { resolveResend = r; });
    const fetchSpy3 = vi.fn()
      .mockResolvedValueOnce(new Response(JSON.stringify({ message: 'Expired token' }), { status: 400, headers: { 'Content-Type': 'application/json' } }))
      .mockReturnValueOnce(resendPending);
    vi.stubGlobal('fetch', fetchSpy3);
    const accounts3 = await import('../components/Accounts');
    render(<accounts3.AccountGate />);
    const resendBtn = await screen.findByRole('button', { name: 'Resend verification' });
    fireEvent.click(resendBtn);
    fireEvent.click(resendBtn);
    expect(fetchSpy3).toHaveBeenCalledTimes(2); // 1 preview + 1 resend, not 3
    resolveResend(new Response(null, { status: 204 }));
    vi.unstubAllGlobals();
  });

  test('OperatorPanel refreshes invitation list on 503 failure and renders revoked + Reissue', async () => {
    const { bindAccount } = await import('../utils/accountSession');
    bindAccount({
      accountMode: 'online',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'op-1',
      sessionContext: 'ctx-op',
      capabilities: ['manage-accounts', 'study'],
    });

    let postCount = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url.endsWith('/accounts/controls')) {
        return new Response(JSON.stringify({ issuanceEnabled: true, redemptionEnabled: true, learnerAccessEnabled: true }), { status: 200, headers: { 'Content-Type': 'application/json' } });
      }
      if (url.endsWith('/accounts/learners')) {
        return new Response(JSON.stringify([]), { status: 200, headers: { 'Content-Type': 'application/json' } });
      }
      if (url.endsWith('/accounts/invites') && method === 'GET') {
        const list = postCount > 0 ? [{ id: 'inv-1', email: 'learner@example.test', expiresAt: '2026-12-20T00:00:00Z', state: 'revoked' }] : [];
        return new Response(JSON.stringify(list), { status: 200, headers: { 'Content-Type': 'application/json' } });
      }
      if (url.endsWith('/accounts/invites') && method === 'POST') {
        postCount++;
        return new Response(JSON.stringify({ code: 'mail_unavailable', message: 'SMTP unavailable' }), { status: 503, headers: { 'Content-Type': 'application/json' } });
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    const { OperatorPanel } = await import('../components/OperatorPanel');
    render(<OperatorPanel />);
    const emailInput = await screen.findByPlaceholderText('Learner email');
    fireEvent.change(emailInput, { target: { value: 'learner@example.test' } });
    fireEvent.click(screen.getByRole('button', { name: 'Invite' }));

    expect(await screen.findByText(/revoked/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reissue' })).toBeInTheDocument();
    vi.unstubAllGlobals();
  });

  test('accountHeaders omits X-LinguaRead-Activity after 15s and on background requests; getTextSrt aborts on invalidateAccount', async () => {
    vi.useFakeTimers();
    const { bindAccount, accountHeaders, noteActivity, invalidateAccount } = await import('../utils/accountSession');
    bindAccount({
      accountMode: 'online',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'u1',
      sessionContext: 'ctx-act',
      capabilities: ['study'],
    });

    noteActivity();
    expect(accountHeaders(true)['X-LinguaRead-Activity']).toBe('1');
    vi.advanceTimersByTime(16_000);
    expect(accountHeaders(true)['X-LinguaRead-Activity']).toBeUndefined();

    noteActivity();
    const fetchSpy = vi.fn().mockResolvedValue(new Response(JSON.stringify({ wordLinkingStatus: 'completed' }), { status: 200, headers: { 'Content-Type': 'application/json' } }));
    vi.stubGlobal('fetch', fetchSpy);
    const { getWordLinkingStatus, getTextSrt } = await import('../utils/api/texts');
    await getWordLinkingStatus(7);
    const bgHeaders = fetchSpy.mock.calls[0]?.[1]?.headers as Record<string, string>;
    expect(bgHeaders['X-LinguaRead-Activity']).toBeUndefined();

    let capturedSignal: AbortSignal | undefined;
    fetchSpy.mockImplementationOnce((_u: RequestInfo | URL, init?: RequestInit) => {
      capturedSignal = init?.signal ?? undefined;
      return new Promise(() => {});
    });
    void getTextSrt(7);
    expect(capturedSignal?.aborted).toBe(false);
    invalidateAccount();
    expect(capturedSignal?.aborted).toBe(true);
    vi.unstubAllGlobals();
  });

  test('prepareAccountBrowser clears retired legacy keys only when no pending work exists and cleans obsolete lockedContext', async () => {
    const syncQueue = await import('../utils/offline/syncQueue');
    await syncQueue.clearAll();
    const { prepareAccountBrowser } = await import('../utils/accountBootstrap');
    const { lockedContext } = await import('../utils/accountSession');

    // Pending legacy bookmark exists -> preserve retired storage and reject onboarding.
    localStorage.setItem('linguaReadBookmarks', JSON.stringify([{ textId: 1 }]));
    localStorage.setItem('cachedSettings', '{"textSize":18}');
    localStorage.setItem(lockedContext, 'old-stale-context');

    await expect(prepareAccountBrowser({
      accountMode: 'shared-local',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'u2',
      sessionContext: 'ctx-new',
      capabilities: ['study'],
    })).rejects.toThrow(/unsynced work/i);

    expect(localStorage.getItem('cachedSettings')).toBe('{"textSize":18}');
    expect(localStorage.getItem(lockedContext)).toBeNull();

    // Clear pending legacy work -> retired keys and obsolete lockedContext are cleaned on bootstrap.
    localStorage.removeItem('linguaReadBookmarks');
    localStorage.setItem('linguaReadSentenceProgress:1', '5');
    localStorage.setItem(lockedContext, 'other-old-context');

    await prepareAccountBrowser({
      accountMode: 'shared-local',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'u2',
      sessionContext: 'ctx-new',
      capabilities: ['study'],
    });

    expect(localStorage.getItem('cachedSettings')).toBeNull();
    expect(localStorage.getItem('linguaReadSentenceProgress:1')).toBeNull();
    expect(localStorage.getItem(lockedContext)).toBeNull();
  });

  test.each(['manual retry', 'another tab switching mode'])('%s after a startup outage preserves the grant in the mounted app', async cause => {
    window.history.replaceState(null, '', '/#account=verify&token=verify-unmocked-tok');
    const replaceSpy = vi.fn();
    const originalLocation = window.location;
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: {
        ...originalLocation,
        pathname: '/',
        hash: '#account=verify&token=verify-unmocked-tok',
        replace: replaceSpy,
        reload: vi.fn(),
      },
    });
    try {
      let attempt = 0;
      const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input);
        if (url.endsWith('/auth/status')) {
          attempt++;
          if (attempt === 1) {
            return new Response('Unavailable', { status: 503 });
          }
          return new Response(JSON.stringify({
            authenticated: false,
            account: {
              accountMode: 'online',
              setupState: 'ready',
              needsSetup: false,
              isAuthenticated: false,
            },
          }), { status: 200, headers: { 'Content-Type': 'application/json' } });
        }
        if (url.endsWith('/auth/online/preview')) {
          return new Response(JSON.stringify({ email: 'alice@example.test' }), {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          });
        }
        return new Response(null, { status: 404 });
      });
      vi.stubGlobal('fetch', fetchMock);

      const links = await import('../utils/accountLinks');
      expect(links.hasGrant()).toBe(true);
      expect(links.grantAction).toBe('verify');
      expect(links.grantToken).toBe('verify-unmocked-tok');

      const { default: App } = await import('../App');
      const { MemoryRouter } = await import('react-router-dom');
      render(<MemoryRouter><App /></MemoryRouter>);
      const retry = await screen.findByRole('button', { name: 'Retry' });
      await act(async () => {
        if (cause === 'manual retry') fireEvent.click(retry);
        else {
          localStorage.setItem('linguaReadAccountMode', 'online');
          window.dispatchEvent(new StorageEvent('storage', { key: 'linguaReadAccountMode', newValue: 'online' }));
        }
      });

      expect(await screen.findByText('alice@example.test')).toBeVisible();
      expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining('/auth/online/preview'),
        expect.objectContaining({ body: expect.stringContaining('verify-unmocked-tok') }));
      expect(replaceSpy).not.toHaveBeenCalled();
      expect(links.grantToken).toBe('verify-unmocked-tok');
      expect(JSON.stringify({ ...localStorage, ...sessionStorage })).not.toContain('verify-unmocked-tok');
    } finally {
      Object.defineProperty(window, 'location', { configurable: true, value: originalLocation });
      vi.unstubAllGlobals();
    }
  });

  test('SessionGuard clears contentRef.hidden after fast batched pagehide and immediate pageshow recheck', async () => {
    let resolveStatus!: (value: unknown) => void;
    const authStatusMock = vi.fn(() => new Promise(resolve => { resolveStatus = resolve; }));
    vi.doMock('../utils/api/auth', () => ({
      authStatus: authStatusMock,
      AuthStatusUnavailable: class extends Error {},
      serverNow: () => Date.now(),
    }));
    const sessionMod = await import('../utils/accountSession');
    sessionMod.bindAccount({
      accountMode: 'online',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'user-1',
      sessionContext: 'ctx-fast',
      capabilities: ['study'],
    });
    const { SessionGuard } = await import('../components/Accounts');
    const { container } = render(
      <SessionGuard>
        <div>reader-visible</div>
      </SessionGuard>
    );

    const wrapper = container.firstElementChild as HTMLElement;
    await act(async () => {
      window.dispatchEvent(new Event('pagehide'));
    });
    expect(wrapper.hidden).toBe(true);
    expect(wrapper.inert).toBe(true);

    await act(async () => {
      window.dispatchEvent(Object.assign(new Event('pageshow'), { persisted: true }));
      resolveStatus({
        authenticated: true,
        account: {
          accountMode: 'online',
          setupState: 'ready',
          needsSetup: false,
          isAuthenticated: true,
          userId: 'user-1',
          sessionContext: 'ctx-fast',
          capabilities: ['study'],
        },
      });
      await Promise.resolve();
    });

    expect(wrapper.hidden).toBe(false);
    expect(wrapper.inert).toBe(false);
  });

  test('SessionGuard keeps reader visible during tab switch, focus, and periodic recheck, coalesces visibilitychange + focus, and still locks on revocation', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: false });
    const cancelSpeechMock = vi.fn();
    vi.doMock('../utils/browserTts', () => ({ cancelSpeech: cancelSpeechMock }));

    let resolveStatus!: (value: unknown) => void;
    const authStatusMock = vi.fn(() => new Promise(resolve => { resolveStatus = resolve; }));
    vi.doMock('../utils/api/auth', () => ({
      authStatus: authStatusMock,
      AuthStatusUnavailable: class extends Error {},
      serverNow: () => Date.now(),
    }));

    const sessionMod = await import('../utils/accountSession');
    sessionMod.bindAccount({
      accountMode: 'online',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'user-1',
      sessionContext: 'ctx-visible',
      capabilities: ['study'],
    });
    const { SessionGuard } = await import('../components/Accounts');
    const { container } = render(
      <SessionGuard>
        <div>reader-visible</div>
      </SessionGuard>
    );

    const wrapper = container.firstElementChild as HTMLElement;
    const validAccount = {
      authenticated: true,
      account: {
        accountMode: 'online',
        setupState: 'ready',
        needsSetup: false,
        isAuthenticated: true,
        userId: 'user-1',
        sessionContext: 'ctx-visible',
        capabilities: ['study'],
      },
    };

    // Initial non-persisted pageshow should not hide or trigger an extra status check.
    act(() => {
      window.dispatchEvent(Object.assign(new Event('pageshow'), { persisted: false }));
    });
    expect(wrapper.hidden).toBe(false);
    expect(authStatusMock).toHaveBeenCalledTimes(0);

    // Tab switch away and back + immediate focus: content never blanks and only one status request runs.
    act(() => {
      setDocumentHidden(true);
      document.dispatchEvent(new Event('visibilitychange'));
      setDocumentHidden(false);
      document.dispatchEvent(new Event('visibilitychange'));
      window.dispatchEvent(new Event('focus'));
    });
    expect(wrapper.hidden).toBe(false);
    expect(wrapper.inert).toBe(false);
    expect(cancelSpeechMock).not.toHaveBeenCalled();
    expect(authStatusMock).toHaveBeenCalledTimes(1);

    await act(async () => {
      resolveStatus(validAccount);
      await Promise.resolve();
    });

    // Focus firing right after visibilitychange settled is also deduplicated.
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    expect(authStatusMock).toHaveBeenCalledTimes(1);
    expect(wrapper.hidden).toBe(false);

    // After the dedupe window, Alt+Tab focus rechecks in the background without blanking.
    vi.advanceTimersByTime(2500);
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    expect(authStatusMock).toHaveBeenCalledTimes(2);
    expect(wrapper.hidden).toBe(false);
    expect(cancelSpeechMock).not.toHaveBeenCalled();

    await act(async () => {
      resolveStatus(validAccount);
      await Promise.resolve();
    });

    // 5-minute periodic recheck also stays visible while checking, then locks immediately if revoked.
    vi.advanceTimersByTime(300000);
    expect(authStatusMock).toHaveBeenCalledTimes(3);
    expect(wrapper.hidden).toBe(false);

    await act(async () => {
      resolveStatus({
        authenticated: false,
        account: {
          accountMode: 'online',
          setupState: 'ready',
          needsSetup: false,
          isAuthenticated: false,
        },
      });
      await Promise.resolve();
    });

    expect(screen.getByText('Study session closed')).toBeVisible();
    expect(cancelSpeechMock).toHaveBeenCalledTimes(1);
    vi.useRealTimers();
  });

  test('SessionGuard enforces background expiry past 5m while hidden, hides on return after deadline expiry, and honors forced rechecks over dedupe/in-flight checks', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: false });
    const now = Date.parse('2026-12-14T12:00:00Z');
    vi.setSystemTime(now);
    const cancelSpeechMock = vi.fn();
    vi.doMock('../utils/browserTts', () => ({ cancelSpeech: cancelSpeechMock }));

    const pendingResolvers: Array<(value: unknown) => void> = [];
    const authStatusMock = vi.fn(() => new Promise(resolve => { pendingResolvers.push(resolve); }));
    vi.doMock('../utils/api/auth', () => ({
      authStatus: authStatusMock,
      AuthStatusUnavailable: class extends Error {},
      serverNow: () => Date.now(),
    }));

    const sessionMod = await import('../utils/accountSession');
    const makeSharedSession = (idleMs: number) => ({
      accountMode: 'shared-local' as const,
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'user-1',
      sessionContext: 'ctx-shared',
      idleExpiresAt: new Date(Date.now() + idleMs).toISOString(),
      capabilities: ['study'],
    });
    sessionMod.bindAccount(makeSharedSession(10 * 60_000));
    const { SessionGuard } = await import('../components/Accounts');

    // 1) Mount hidden with a valid session: stays unhidden, no eager status call until visible.
    setDocumentHidden(true);
    const { container, unmount } = render(
      <SessionGuard>
        <div>shared-reader</div>
      </SessionGuard>
    );
    const wrapper = container.firstElementChild as HTMLElement;
    expect(wrapper.hidden).toBe(false);
    expect(authStatusMock).toHaveBeenCalledTimes(0);

    // First becoming visible rechecks in background without blanking.
    act(() => {
      setDocumentHidden(false);
      document.dispatchEvent(new Event('visibilitychange'));
      window.dispatchEvent(new Event('focus'));
    });
    expect(wrapper.hidden).toBe(false);
    expect(authStatusMock).toHaveBeenCalledTimes(1);

    // credentials-changed while a background check is in flight forces a new request and ignores the stale response.
    act(() => {
      window.dispatchEvent(new StorageEvent('storage', { key: sessionMod.credentialsChangedEvent, newValue: 'cred-1' }));
    });
    expect(authStatusMock).toHaveBeenCalledTimes(2);
    await act(async () => {
      // Stale request #1 returns unauthenticated and must be ignored once request #2 superseded it.
      pendingResolvers[0]({ authenticated: false, account: { accountMode: 'shared-local', isAuthenticated: false } });
      await Promise.resolve();
    });
    expect(screen.queryByText('Study session closed')).toBeNull();
    await act(async () => {
      pendingResolvers[1]({ authenticated: true, account: makeSharedSession(10 * 60_000) });
      await Promise.resolve();
    });
    expect(wrapper.hidden).toBe(false);

    // Retry (linguaread:recheck) and online bypass the 2s dedupe window immediately.
    act(() => {
      window.dispatchEvent(new Event('linguaread:recheck'));
    });
    expect(authStatusMock).toHaveBeenCalledTimes(3);
    await act(async () => {
      pendingResolvers[2]({ authenticated: true, account: makeSharedSession(10 * 60_000) });
      await Promise.resolve();
    });
    act(() => {
      window.dispatchEvent(new Event('online'));
    });
    expect(authStatusMock).toHaveBeenCalledTimes(4);
    await act(async () => {
      pendingResolvers[3]({ authenticated: true, account: makeSharedSession(10 * 60_000) });
      await Promise.resolve();
    });

    // credentials-changed while hidden invalidates the 2s dedupe window so returning rechecks immediately.
    act(() => {
      setDocumentHidden(true);
      document.dispatchEvent(new Event('visibilitychange'));
      window.dispatchEvent(new StorageEvent('storage', { key: sessionMod.credentialsChangedEvent, newValue: 'cred-2' }));
      setDocumentHidden(false);
      document.dispatchEvent(new Event('visibilitychange'));
    });
    expect(authStatusMock).toHaveBeenCalledTimes(5);
    await act(async () => {
      pendingResolvers[4]({ authenticated: true, account: makeSharedSession(10 * 60_000) });
      await Promise.resolve();
    });

    // 2) Returning after OS sleep past the local deadline hides content during verification,
    //    and unhides if the server confirms a slid session.
    act(() => {
      setDocumentHidden(true);
      document.dispatchEvent(new Event('visibilitychange'));
    });
    vi.setSystemTime(Date.now() + 15 * 60_000);
    act(() => {
      setDocumentHidden(false);
      document.dispatchEvent(new Event('visibilitychange'));
    });
    expect(wrapper.hidden).toBe(true);
    expect(authStatusMock).toHaveBeenCalledTimes(6);
    await act(async () => {
      pendingResolvers[5]({ authenticated: true, account: makeSharedSession(10 * 60_000) });
      await Promise.resolve();
    });
    expect(wrapper.hidden).toBe(false);

    // 3) Hidden tab survives the 5m tick and still expires at its 10m deadline while hidden.
    act(() => {
      setDocumentHidden(true);
      document.dispatchEvent(new Event('visibilitychange'));
    });
    act(() => {
      vi.advanceTimersByTime(5 * 60_000);
    });
    expect(screen.queryByText('Study session closed')).toBeNull();
    act(() => {
      vi.advanceTimersByTime(5 * 60_000);
    });
    expect(screen.getByText('Study session closed')).toBeVisible();
    expect(cancelSpeechMock).toHaveBeenCalled();

    unmount();
    vi.useRealTimers();
  });

  test.each(['hidden', 'unreachable'])('a local deadline locks the %s tab without revoking device offline access', async reason => {
    vi.useFakeTimers();
    const session = await import('../utils/accountSession');
    const auth = await import('../utils/api/auth');
    const status = vi.spyOn(auth, 'authStatus').mockRejectedValue(new auth.AuthStatusUnavailable());
    session.bindAccount({
      accountMode: 'shared-local', isAuthenticated: true, userId: 'reader', installationId: 'local',
      sessionContext: 'shared', capabilities: ['offline-study'], idleExpiresAt: new Date(Date.now() + 1000).toISOString(),
    });
    const admission = JSON.stringify({ lease: { owner: 'reader', installation: 'local', context: 'shared', mode: 'shared-local' } });
    localStorage.setItem(session.offlineLeaseKey, admission);
    setDocumentHidden(reason === 'hidden');
    const { SessionGuard } = await import('../components/Accounts');
    render(<SessionGuard><div>private lesson</div></SessionGuard>);
    await act(async () => { await vi.advanceTimersByTimeAsync(1000); });
    expect(status).toHaveBeenCalledTimes(reason === 'hidden' ? 0 : 1);
    expect(screen.getByText('Study session closed')).toBeVisible();
    expect(screen.queryByText('private lesson')).toBeNull();
    expect(localStorage.getItem(session.offlineLeaseKey)).toBe(admission);
  });

  test('SessionGuard hides visible tab when local deadline timer fires and re-arms 5m timer after hidden settlement + fast return', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: false });
    const now = Date.parse('2026-12-14T12:00:00Z');
    vi.setSystemTime(now);
    const cancelSpeechMock = vi.fn();
    vi.doMock('../utils/browserTts', () => ({ cancelSpeech: cancelSpeechMock }));

    const pendingResolvers: Array<(value: unknown) => void> = [];
    const authStatusMock = vi.fn(() => new Promise(resolve => { pendingResolvers.push(resolve); }));
    vi.doMock('../utils/api/auth', () => ({
      authStatus: authStatusMock,
      AuthStatusUnavailable: class extends Error {},
      serverNow: () => Date.now(),
    }));

    const sessionMod = await import('../utils/accountSession');
    const makeOnlineSession = (idleMs?: number) => ({
      accountMode: 'online' as const,
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'user-1',
      sessionContext: 'ctx-timers',
      ...(idleMs !== undefined ? { idleExpiresAt: new Date(Date.now() + idleMs).toISOString() } : {}),
      capabilities: ['study'],
    });
    sessionMod.bindAccount(makeOnlineSession(2 * 60_000));
    const { SessionGuard } = await import('../components/Accounts');

    const { container } = render(
      <SessionGuard>
        <div>timer-reader</div>
      </SessionGuard>
    );
    const wrapper = container.firstElementChild as HTMLElement;

    // 1) Visible tab hits its 2m local deadline: must hide and cancel speech synchronously while authStatus is pending.
    act(() => {
      vi.advanceTimersByTime(2 * 60_000);
    });
    expect(authStatusMock).toHaveBeenCalledTimes(1);
    expect(wrapper.hidden).toBe(true);
    expect(wrapper.inert).toBe(true);
    expect(cancelSpeechMock).toHaveBeenCalledTimes(1);

    // Server confirms a slid session (no idle deadline): content unhides.
    await act(async () => {
      pendingResolvers[0]({ authenticated: true, account: makeOnlineSession() });
      await Promise.resolve();
    });
    expect(wrapper.hidden).toBe(false);

    // 2) In-flight authStatus settles while hidden, then tab returns within <2s (hitting recentlyVerified):
    //    5-minute periodic timer must be re-armed for visible mode.
    vi.advanceTimersByTime(3000);
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    expect(authStatusMock).toHaveBeenCalledTimes(2);
    act(() => {
      setDocumentHidden(true);
      document.dispatchEvent(new Event('visibilitychange'));
    });
    await act(async () => {
      pendingResolvers[1]({ authenticated: true, account: makeOnlineSession() });
      await Promise.resolve();
    });
    // Return within 500ms (inside 2s dedupe window).
    vi.advanceTimersByTime(500);
    act(() => {
      setDocumentHidden(false);
      document.dispatchEvent(new Event('visibilitychange'));
    });
    expect(authStatusMock).toHaveBeenCalledTimes(2);
    // 5 minutes later while visible, the periodic recheck must still fire.
    act(() => {
      vi.advanceTimersByTime(300_000);
    });
    expect(authStatusMock).toHaveBeenCalledTimes(3);

    vi.useRealTimers();
  });
});
