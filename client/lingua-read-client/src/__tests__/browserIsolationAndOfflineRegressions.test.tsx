import React, { useEffect } from 'react';
import { describe, test, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, act, fireEvent, waitFor, cleanup } from '@testing-library/react';
import 'fake-indexeddb/auto';

function resetStorage() {
  localStorage.clear();
  sessionStorage.clear();
}

async function clearOfflineDb() {
  await new Promise<void>(resolve => {
    const req = indexedDB.deleteDatabase('lingua-read-offline');
    req.onsuccess = () => resolve();
    req.onerror = () => resolve();
    req.onblocked = () => resolve();
  });
}

describe('browser isolation and offline preservation regressions', () => {
  const originalHidden = Object.getOwnPropertyDescriptor(Document.prototype, 'hidden');

  const setDocumentHidden = (hidden: boolean) => {
    Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden });
  };

  beforeEach(async () => {
    vi.doUnmock('../utils/api/auth');
    vi.doUnmock('../utils/api/audiobook');
    vi.doUnmock('../utils/api');
    vi.doUnmock('../utils/accountLinks');
    vi.doUnmock('../utils/browserTts');
    vi.doUnmock('../utils/store');
    vi.doUnmock('../utils/bookmarkSync');
    vi.doUnmock('../utils/offline/syncQueue');
    vi.doUnmock('../components/Accounts');
    vi.resetModules();
    vi.restoreAllMocks();
    resetStorage();
    await clearOfflineDb();
    setDocumentHidden(false);
  });

  afterEach(() => {
    vi.useRealTimers();
    if (originalHidden) Object.defineProperty(document, 'hidden', originalHidden);
    vi.unstubAllGlobals();
    resetStorage();
  });

  test('SessionGuard retryPanel stops native keydown/keyup bubbling to document shortcuts', async () => {
    const authStatusMock = vi.fn().mockRejectedValue(new (await import('../utils/api/auth')).AuthStatusUnavailable());
    vi.doMock('../utils/api/auth', async () => {
      const actual = await vi.importActual<typeof import('../utils/api/auth')>('../utils/api/auth');
      return { ...actual, authStatus: authStatusMock };
    });
    const sessionMod = await import('../utils/accountSession');
    sessionMod.bindAccount({
      accountMode: 'online',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'user-1',
      sessionContext: 'ctx-retry',
      capabilities: ['study'],
    });
    const { SessionGuard } = await import('../components/Accounts');

    const docShortcuts = vi.fn();
    document.addEventListener('keydown', docShortcuts);
    document.addEventListener('keyup', docShortcuts);
    try {
      render(
        <SessionGuard>
          <div>hidden-reader</div>
        </SessionGuard>
      );

      await act(async () => {
        window.dispatchEvent(new Event('linguaread:unavailable'));
      });

      const retryBtn = await screen.findByRole('button', { name: 'Retry' });
      fireEvent.keyDown(retryBtn, { key: 'a', ctrlKey: true, bubbles: true });
      fireEvent.keyUp(retryBtn, { key: 'Delete', bubbles: true });
      expect(docShortcuts).not.toHaveBeenCalled();
    } finally {
      document.removeEventListener('keydown', docShortcuts);
      document.removeEventListener('keyup', docShortcuts);
    }
  }, 15000);

  test('Library ignores Ctrl+A when wrapped in hidden/inert container or when target is an interactive button', async () => {
    vi.doMock('../utils/api', async () => {
      const actual = await vi.importActual<typeof import('../utils/api')>('../utils/api');
      return {
        ...actual,
        getLibraryContents: vi.fn().mockResolvedValue({
          currentFolder: null,
          breadcrumbs: [],
          folders: [],
          books: [{ bookId: 1, title: 'Hidden Book', languageName: 'Spanish', totalWords: 10, knownWords: 0, learningWords: 0, textCount: 1, isFinished: false }],
          texts: [],
        }),
        getFolders: vi.fn().mockResolvedValue([]),
      };
    });
    const { MemoryRouter } = await import('react-router-dom');
    const storeMod = await import('../utils/store');
    const { default: Library } = await import('../pages/Library');

    const { container } = render(
      <MemoryRouter>
        <div hidden>
          <Library />
        </div>
      </MemoryRouter>
    );
    await screen.findByText('Hidden Book');
    await act(async () => {
      document.dispatchEvent(new KeyboardEvent('keydown', { key: 'a', ctrlKey: true, bubbles: true }));
    });
    expect(storeMod.useLibraryStore.getState().selectedItems).toEqual([]);

    // Unhide wrapper and verify button targets still ignore Ctrl+A, while non-interactive container selects all.
    (container.firstElementChild as HTMLElement).hidden = false;
    const btn = screen.getAllByRole('button')[0];
    await act(async () => {
      btn.dispatchEvent(new KeyboardEvent('keydown', { key: 'a', ctrlKey: true, bubbles: true }));
    });
    expect(storeMod.useLibraryStore.getState().selectedItems).toEqual([]);

    const bookTitle = screen.getByText('Hidden Book');
    await act(async () => {
      bookTitle.dispatchEvent(new KeyboardEvent('keydown', { key: 'a', ctrlKey: true, bubbles: true }));
    });
    expect(storeMod.useLibraryStore.getState().selectedItems).toEqual([{ type: 'book', id: 1 }]);
  });

  test('checkAuth permits genuine rollback from online/shared-local back to legacy-owner without reload loop', async () => {
    localStorage.setItem('linguaReadAccountMode', 'online');
    const replaceSpy = vi.fn();
    const origLoc = window.location;
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: mockWindowLocation(origLoc, { replace: replaceSpy, hash: '', pathname: '/' }),
    });
    try {
      const authStatusMock = vi.fn().mockResolvedValue({
        needsSetup: false,
        authenticated: true,
        user: { id: 'legacy-owner', username: 'owner' },
      });
      vi.doMock('../utils/api/auth', async () => {
        const actual = await vi.importActual<typeof import('../utils/api/auth')>('../utils/api/auth');
        return { ...actual, authStatus: authStatusMock };
      });
      const storeMod = await import('../utils/store');
      await act(async () => {
        await useAuthStoreRef(storeMod).getState().checkAuth();
      });
      expect(replaceSpy).not.toHaveBeenCalled();
      expect(storeMod.hasBootedLegacy()).toBe(true);
      expect(localStorage.getItem('linguaReadAccountMode')).toBe('legacy-owner');
    } finally {
      Object.defineProperty(window, 'location', { configurable: true, value: origLoc });
    }
  });

  test('legacy checkAuth startup race aborts when legacyOfflineRetired becomes true without writing legacy-owner', async () => {
    const replaceSpy = vi.fn();
    const originalLocation = window.location;
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: { ...originalLocation, replace: replaceSpy, hash: '', pathname: '/' },
    });

    try {
      let resolveStatus!: (val: unknown) => void;
      const authStatusMock = vi.fn(() => new Promise(resolve => { resolveStatus = resolve; }));
      vi.doMock('../utils/api/auth', async () => {
        const actual = await vi.importActual<typeof import('../utils/api/auth')>('../utils/api/auth');
        return { ...actual, authStatus: authStatusMock };
      });
      const storeMod = await import('../utils/store');
      const auth = useAuthStoreRef(storeMod);

      const pending = auth.getState().checkAuth();
      await vi.waitFor(() => expect(authStatusMock).toHaveBeenCalledTimes(1));
      // Another tab transitions the browser to multi-user before startup resolves legacy status.
      localStorage.setItem('linguaReadAccountMode', 'online');
      await act(async () => {
        resolveStatus({ needsSetup: false, authenticated: true, user: { id: 'legacy-owner', username: 'owner' } });
        await pending;
      });

      expect(localStorage.getItem('linguaReadAccountMode')).toBe('online');
      expect(storeMod.hasBootedLegacy()).toBe(false);
      expect(replaceSpy).toHaveBeenCalledWith('/');
    } finally {
      Object.defineProperty(window, 'location', { configurable: true, value: originalLocation });
    }
  });

  test('App AccountGate remounts with fresh state when error clears or mode changes', async () => {
    const { AuthStatusUnavailable } = await import('../utils/api/auth');
    const authStatusMock = vi.fn()
      .mockRejectedValueOnce(new AuthStatusUnavailable('offline'))
      .mockResolvedValueOnce({
        needsSetup: false,
        authenticated: false,
        account: { accountMode: 'online', setupState: 'ready', isAuthenticated: false },
      });
    vi.doMock('../utils/api/auth', async () => {
      const actual = await vi.importActual<typeof import('../utils/api/auth')>('../utils/api/auth');
      return { ...actual, authStatus: authStatusMock };
    });

    const mountCount = vi.fn();
    vi.doMock('../components/Accounts', async () => {
      const actual = await vi.importActual<typeof import('../components/Accounts')>('../components/Accounts');
      const TrackedGate = ({ error }: { error?: string }) => {
        // eslint-disable-next-line react-hooks/exhaustive-deps
        useEffect(() => { mountCount(error ?? 'ok'); }, []);
        return <actual.AccountGate error={error} />;
      };
      return { ...actual, AccountGate: TrackedGate };
    });

    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(JSON.stringify([]), {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
    })));

    const { MemoryRouter } = await import('react-router-dom');
    const { default: App } = await import('../App');
    const storeMod = await import('../utils/store');

    render(<MemoryRouter><App /></MemoryRouter>);
    await waitFor(() => expect(mountCount).toHaveBeenCalledWith('offline'));

    await act(async () => {
      await storeMod.useAuthStore.getState().checkAuth({ background: true });
    });
    expect(mountCount).toHaveBeenCalledTimes(2);
    expect(mountCount).toHaveBeenLastCalledWith('ok');
  });

  test('syncQueue.drain acknowledges audiobook/lesson positions and preserves request_boundary/stale_context edits', async () => {
    localStorage.setItem('linguaReadAccountMode', 'legacy-owner');
    const syncQueue = await import('../utils/offline/syncQueue');
    const { readUnsyncedAudioPositions } = await import('../utils/legacyAudioPositions');

    const bookRaw = JSON.stringify({ position: 120, trackId: 5, timestamp: 1700000000000 });
    const lessonRaw = JSON.stringify({ position: 45, timestamp: 1700000001000 });
    localStorage.setItem('audioPos:book:9', bookRaw);
    localStorage.setItem('audioPos:lesson:12', lessonRaw);

    await syncQueue.enqueue({ type: 'audiobookProgress', payload: { bookId: 9, position: 120, trackId: 5, clientUpdatedAt: '2026-01-01T00:00:00Z' } });
    await syncQueue.enqueue({ type: 'audioLessonProgress', payload: { textId: 12, position: 45, clientUpdatedAt: '2026-01-01T00:00:01Z' } });
    await syncQueue.enqueue({ type: 'srsReview', payload: { cardId: 99, grade: 2 } });

    const handlers = {
      audiobookProgress: vi.fn().mockResolvedValue({ message: 'Audiobook progress updated successfully.' }),
      audioLessonProgress: vi.fn().mockResolvedValue({ message: 'Audio lesson progress updated successfully.' }),
      srsReview: vi.fn().mockRejectedValue({ status: 403, body: { code: 'request_boundary' } }),
    } as unknown as Parameters<typeof syncQueue.drain>[0];

    const result = await syncQueue.drain(handlers);
    expect(result.failed).toBe(1);
    expect(result.succeeded).toBe(2);
    expect(readUnsyncedAudioPositions()).toEqual([]);

    const remaining = await syncQueue.listPending();
    expect(remaining).toHaveLength(1);
    expect(remaining[0].type).toBe('srsReview');
  });

  test('BrowserPreparation reconciles matching, newer, 404, and stale PUT audio positions after drain', async () => {
    const owner = 'legacy-owner';
    localStorage.setItem('linguaReadAccountMode', 'legacy-owner');
    localStorage.setItem('linguaReadLastAuthUserId', owner);

    const exactRaw = JSON.stringify({ position: 10, trackId: 1, timestamp: 1700000000000 });
    const serverNewerRaw = JSON.stringify({ position: 20, timestamp: 1700000000000 });
    const deletedRaw = JSON.stringify({ position: 30, timestamp: 1700000000000 });
    const uploadRaw = JSON.stringify({ position: 40, trackId: 2, timestamp: 1700000005000 });

    localStorage.setItem(`audioPos:book:${owner}:1`, exactRaw);
    localStorage.setItem(`audioPos:lesson:${owner}:2`, serverNewerRaw);
    localStorage.setItem(`audioPos:lesson:${owner}:3`, deletedRaw);
    localStorage.setItem(`audioPos:book:${owner}:4`, uploadRaw);

    vi.doMock('../utils/store', async () => {
      const actual = await vi.importActual<typeof import('../utils/store')>('../utils/store');
      return {
        ...actual,
        verifySyncSession: vi.fn().mockResolvedValue(true),
        useAuthStore: { getState: () => ({ user: { id: owner } }) },
      };
    });
    vi.doMock('../utils/bookmarkSync', () => ({ migrateLegacyBookmarks: vi.fn().mockResolvedValue(undefined) }));
    vi.doMock('../utils/offline/syncQueue', async () => {
      const actual = await vi.importActual<typeof import('../utils/offline/syncQueue')>('../utils/offline/syncQueue');
      return { ...actual, drain: vi.fn().mockResolvedValue({ attempted: 0, succeeded: 0, failed: 0 }) };
    });

    const getAudiobookProgress = vi.fn()
      .mockResolvedValueOnce({ currentAudiobookPosition: 10, currentAudiobookTrackId: 1 })
      .mockResolvedValueOnce({ currentAudiobookPosition: 5, currentAudiobookTrackId: 1, updatedAt: new Date(1700000001000).toISOString() });
    const updateAudiobookProgress = vi.fn().mockResolvedValue({ message: 'Audiobook progress updated successfully.' });
    const getAudioLessonProgress = vi.fn()
      .mockResolvedValueOnce({ currentPosition: 5, updatedAt: new Date(1700000005000).toISOString() })
      .mockResolvedValueOnce({ currentPosition: null, updatedAt: null });
    const updateAudioLessonProgress = vi.fn()
      .mockRejectedValueOnce(Object.assign(new Error('Not found'), { status: 404 }));

    vi.doMock('../utils/api/audiobook', async () => {
      const actual = await vi.importActual<typeof import('../utils/api/audiobook')>('../utils/api/audiobook');
      return {
        ...actual,
        getAudiobookProgress,
        updateAudiobookProgress,
        getAudioLessonProgress,
        updateAudioLessonProgress,
      };
    });

    const { BrowserPreparation } = await import('../components/BrowserPreparation');
    const { readUnsyncedAudioPositions } = await import('../utils/legacyAudioPositions');
    render(<BrowserPreparation />);

    const syncBtn = await screen.findByRole('button', { name: /Sync/i });
    await act(async () => { fireEvent.click(syncBtn); });

    await waitFor(() => expect(updateAudiobookProgress).toHaveBeenCalledWith('4', {
      currentAudiobookTrackId: 2,
      currentAudiobookPosition: 40,
    }, { clientUpdatedAt: new Date(1700000005000).toISOString() }));
    await waitFor(() => expect(readUnsyncedAudioPositions()).toEqual([]));
  });

  test('clearRetiredLegacyStorage removes non-allowlisted keys, survives QuotaExceeded mode write, and preserves grant on SW takeover', async () => {
    localStorage.setItem('customAiPrompt', 'secret-prompt');
    localStorage.setItem('linguaReadProviderUrl', 'https://private.provider');
    localStorage.setItem('linguaReadAccountMode', 'legacy-owner');
    sessionStorage.setItem('custom-tab-secret', 'abc');

    const { modeKey, sessionEvent } = await import('../utils/accountSession');
    localStorage.setItem(sessionEvent, 'keep');

    vi.doMock('../utils/accountLinks', () => ({ hasGrant: () => true }));
    const reloadSpy = vi.fn();
    const origLoc = window.location;
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: mockWindowLocation(origLoc, { reload: reloadSpy }),
    });
    const origNavSw = Object.getOwnPropertyDescriptor(Navigator.prototype, 'serviceWorker');
    Object.defineProperty(navigator, 'serviceWorker', {
      configurable: true,
      value: {
        controller: {},
        getRegistration: vi.fn().mockResolvedValue({ scope: 'http://localhost/', unregister: vi.fn().mockResolvedValue(true) }),
      },
    });

    try {
      const { prepareAccountBrowser } = await import('../utils/accountBootstrap');
      await expect(prepareAccountBrowser({ accountMode: 'online', setupState: 'ready', isAuthenticated: false }))
        .rejects.toThrow('reopen your account link');
      expect(reloadSpy).not.toHaveBeenCalled();

      // Re-run without SW controller to verify allowlist wipe and QuotaExceeded fallback.
      Object.defineProperty(navigator, 'serviceWorker', {
        configurable: true,
        value: { controller: null, getRegistration: vi.fn().mockResolvedValue(undefined) },
      });
      // QuotaExceededError on initial modeKey write still allows inspection before retry succeeds.
      const origSetItem = Storage.prototype.setItem;
      let failFirstModeWrite = true;
      const setItemSpy = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(function (this: Storage, k: string, v: string) {
        if (k === modeKey && failFirstModeWrite) {
          failFirstModeWrite = false;
          throw new DOMException('QuotaExceededError');
        }
        return origSetItem.call(this, k, v);
      });
      try {
        await prepareAccountBrowser({ accountMode: 'online', setupState: 'ready', isAuthenticated: false });
      } finally {
        setItemSpy.mockRestore();
      }
      expect(localStorage.getItem('customAiPrompt')).toBeNull();
      expect(localStorage.getItem('linguaReadProviderUrl')).toBeNull();
      expect(sessionStorage.length).toBe(0);
      expect(localStorage.getItem(modeKey)).toBe('online');
      expect(localStorage.getItem(sessionEvent)).toBe('keep');
    } finally {
      Object.defineProperty(window, 'location', { configurable: true, value: origLoc });
      if (origNavSw) Object.defineProperty(Navigator.prototype, 'serviceWorker', origNavSw);
    }
  });

  test('SessionGuard handles background expiry, Date header clock skew, TTS cancel, in-flight logout, sibling retry, and 502', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: false });
    const trueServerNow = Date.parse('2026-12-14T12:00:00Z');
    vi.setSystemTime(trueServerNow + 120_000); // Client clock is 120s AHEAD of server.

    const cancelSpeechMock = vi.fn();
    vi.doMock('../utils/browserTts', () => ({ cancelSpeech: cancelSpeechMock }));

    const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({
      accountMode: 'online', setupState: 'ready', isAuthenticated: true,
      userId: 'user-1', sessionContext: 'ctx-1', capabilities: ['study'],
    }), {
      status: 200,
      headers: { 'Content-Type': 'application/json', Date: new Date(trueServerNow).toUTCString() },
    }));
    vi.stubGlobal('fetch', fetchMock);

    const authApi = await import('../utils/api/auth');
    await authApi.authStatus();
    expect(Math.abs(authApi.serverNow() - trueServerNow)).toBeLessThan(1000);

    const sessionMod = await import('../utils/accountSession');
    sessionMod.bindAccount({
      accountMode: 'online',
      setupState: 'ready',
      isAuthenticated: true,
      userId: 'user-1',
      sessionContext: 'ctx-1',
      idleExpiresAt: new Date(trueServerNow - 10_000).toISOString(),
      capabilities: ['study'],
    });

    const { SessionGuard } = await import('../components/Accounts');
    const { accountRequest, signOutAccount } = await import('../utils/api/accounts');

    // Background expiry unmounts children when deadlineExpired() is true while document.hidden is true.
    setDocumentHidden(true);
    render(<SessionGuard><div>secret-content</div></SessionGuard>);
    expect(cancelSpeechMock).toHaveBeenCalled();
    expect(screen.queryByText('secret-content')).toBeNull();
    expect(screen.getByText('Study session closed')).toBeVisible();

    // accountRequest dispatches linguaread:unavailable on 502 and network TypeError.
    vi.resetModules();
    const sModErr = await import('../utils/accountSession');
    const aModErr = await import('../utils/api/accounts');
    sModErr.bindAccount({
      accountMode: 'online', setupState: 'ready', isAuthenticated: true,
      userId: 'user-1', sessionContext: 'ctx-2', capabilities: ['study'],
    });
    const unavailableSpy = vi.fn();
    window.addEventListener('linguaread:unavailable', unavailableSpy);
    try {
      fetchMock.mockResolvedValueOnce(new Response('bad gateway', { status: 502 }));
      await expect(aModErr.accountRequest('/auth/profiles')).rejects.toThrow();
      fetchMock.mockRejectedValueOnce(new TypeError('network down'));
      await expect(aModErr.accountRequest('/auth/profiles')).rejects.toThrow();
      expect(unavailableSpy).toHaveBeenCalledTimes(2);
    } finally {
      window.removeEventListener('linguaread:unavailable', unavailableSpy);
    }

    // In-flight logout shows "Signing out..." without Continue link, and sibling retry hydrates via authStatus.
    let resolveLogout!: (r: Response) => void;
    fetchMock.mockImplementationOnce(() => new Promise<Response>(r => { resolveLogout = r; }));
    const origLoc = window.location;
    const replaceSpy = vi.fn();
    Object.defineProperty(window, 'location', { configurable: true, value: mockWindowLocation(origLoc, { replace: replaceSpy }) });
    try {
      setDocumentHidden(false);
      cleanup();
      vi.resetModules();
      const sMod = await import('../utils/accountSession');
      const aMod = await import('../utils/api/accounts');
      const { SessionGuard: Guard2 } = await import('../components/Accounts');
      sMod.bindAccount({
        accountMode: 'online', setupState: 'ready', isAuthenticated: true,
        userId: 'user-1', sessionContext: 'ctx-3', capabilities: ['study'],
      });
      render(<Guard2><div>body</div></Guard2>);

      let logoutPromise!: Promise<boolean>;
      await act(async () => {
        logoutPromise = aMod.signOutAccount();
      });
      expect(screen.getByText('Signing out…')).toBeVisible();
      expect(screen.queryByRole('link', { name: 'Continue' })).toBeNull();

      await act(async () => {
        resolveLogout(new Response(null, { status: 200 }));
        await logoutPromise;
      });
      expect(replaceSpy).toHaveBeenCalledWith('/');

      // Sibling tab Retry sign-out when lockedContext was already cleared checks authStatus().
      replaceSpy.mockClear();
      localStorage.removeItem(sMod.lockedContext);
      fetchMock.mockResolvedValueOnce(new Response(JSON.stringify({
        accountMode: 'online', setupState: 'ready', isAuthenticated: false,
      }), { status: 200, headers: { 'Content-Type': 'application/json' } }));
      expect(await aMod.signOutAccount(true)).toBe(true);
      expect(replaceSpy).toHaveBeenCalledWith('/');
    } finally {
      Object.defineProperty(window, 'location', { configurable: true, value: origLoc });
    }
  });

  test('SessionGuard keeps active visible session alive across stale idleExpiresAt and clears unconfirmedLogout on retry', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: false });
    const now = Date.parse('2026-12-14T12:00:00Z');
    vi.setSystemTime(now);
    setDocumentHidden(false);

    const fetchMock = vi.fn().mockResolvedValueOnce(new Response(JSON.stringify({
      accountMode: 'shared-local', setupState: 'ready', isAuthenticated: true,
      userId: 'user-1', sessionContext: 'ctx-active',
      idleExpiresAt: new Date(now + 1_800_000).toISOString(),
      absoluteExpiresAt: new Date(now + 3_600_000).toISOString(),
      capabilities: ['study'],
    }), { status: 200, headers: { 'Content-Type': 'application/json', Date: new Date(now).toUTCString() } }));
    vi.stubGlobal('fetch', fetchMock);

    const sMod = await import('../utils/accountSession');
    const { SessionGuard } = await import('../components/Accounts');
    sMod.bindAccount({
      accountMode: 'shared-local', setupState: 'ready', isAuthenticated: true,
      userId: 'user-1', sessionContext: 'ctx-active',
      // Client captured an older idle deadline, but server slid the session via activity.
      idleExpiresAt: new Date(now - 5_000).toISOString(),
      absoluteExpiresAt: new Date(now + 3_600_000).toISOString(),
      capabilities: ['study'],
    });

    render(<SessionGuard><div>active-reader</div></SessionGuard>);
    await act(async () => { window.dispatchEvent(new Event('linguaread:recheck')); });
    expect(screen.getByText('active-reader')).toBeVisible();
    expect(screen.queryByText('Study session closed')).toBeNull();

    // Unconfirmed logout retry switches immediately to "Signing out…".
    await act(async () => { window.dispatchEvent(new Event('linguaread:logout-unconfirmed')); });
    expect(screen.getByText('Sign-out unconfirmed')).toBeVisible();
    await act(async () => { window.dispatchEvent(new Event('linguaread:signing-out')); });
    expect(screen.getByText('Signing out…')).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Retry sign-out' })).toBeNull();
  });
});

function mockWindowLocation(origLoc: Location, overrides: Partial<Location>): Location {
  return {
    ...origLoc,
    hash: origLoc.hash,
    href: origLoc.href,
    origin: origLoc.origin,
    pathname: origLoc.pathname,
    search: origLoc.search,
    assign: origLoc.assign.bind(origLoc),
    reload: origLoc.reload.bind(origLoc),
    replace: origLoc.replace.bind(origLoc),
    ...overrides,
  };
}

function useAuthStoreRef(storeMod: typeof import('../utils/store')) {
  return storeMod.useAuthStore;
}
