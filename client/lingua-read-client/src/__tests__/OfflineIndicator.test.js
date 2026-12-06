import 'fake-indexeddb/auto';
import React from 'react';
import '@testing-library/jest-dom';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import OfflineIndicator from '../components/offline/OfflineIndicator';
import { enqueue, drain, clearAll, pending, listWordConflicts } from '../utils/offline/syncQueue';
import { authLogin, authStatus } from '../utils/api/auth';
import { LAST_AUTH_USER_KEY, forgetOfflineAccount, rememberOfflineAccount } from '../utils/storage';
import { notifyOfflineEvent } from '../utils/offline/events';
import { useAuthStore, verifySyncSession } from '../utils/store';
vi.mock('../utils/api/auth', async importOriginal => ({
  ...await importOriginal(),
  authLogin: vi.fn(),
  authStatus: vi.fn(async () => ({ authenticated: true, user: { id: 'user-1' } })),
}));

const setOnline = (value) => {
  Object.defineProperty(window.navigator, 'onLine', {
    configurable: true,
    get: () => value,
  });
};

const noopHandlers = {
  srsReview: vi.fn(async () => {}),
  wordStatusUpdate: vi.fn(async () => {}),
  wordCreate: vi.fn(async () => {}),
};

describe('OfflineIndicator', () => {
  test('opens a stored vocabulary conflict and keeps the saved version on request', async () => {
    await enqueue({ type: 'wordStatusUpdate', payload: { wordId: 42, status: 3, translation: 'queued gloss' } });
    const handlers = {
      ...noopHandlers,
      wordStatusUpdate: vi.fn().mockRejectedValue({
        status: 409, body: { word: { wordId: 42, term: 'chat', status: 5, translation: 'saved gloss' } },
      }),
    };
    await drain(handlers);
    render(<OfflineIndicator handlers={handlers} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Review offline edits (1)' }));
    expect(screen.getByRole('dialog')).toBeVisible();
    expect(screen.getByText(/queued gloss/)).toBeVisible();
    expect(screen.getByText(/saved gloss/)).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Keep saved version' }));
    await waitFor(() => expect(screen.queryByRole('button', { name: /Review offline edits/ })).not.toBeInTheDocument());
    expect(await listWordConflicts()).toEqual([]);
    expect(handlers.wordStatusUpdate).toHaveBeenCalledOnce();
  });

  test('applying a draft refreshes an unversioned snapshot before overwriting a later change', async () => {
    await enqueue({ type: 'wordStatusUpdate', payload: { wordId: 42, status: 3, translation: 'queued gloss' } });
    const saved = { wordId: 42, term: 'chat', status: 5, translation: 'first gloss' };
    const write = vi.fn()
      .mockRejectedValueOnce({ status: 409, body: { word: saved } })
      .mockRejectedValueOnce({ status: 409, body: { word: { ...saved, translation: 'intervening gloss' }, revision: 'updated' } })
      .mockResolvedValue(undefined);
    const handlers = { ...noopHandlers, wordStatusUpdate: write };
    await drain(handlers);
    render(<OfflineIndicator handlers={handlers} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Review offline edits (1)' }));
    fireEvent.click(screen.getByRole('button', { name: 'Apply offline edit' }));
    expect(await screen.findByText(/intervening gloss/)).toBeVisible();
    expect(screen.getByText(/queued gloss/)).toBeVisible();
    expect(write.mock.lastCall[0].payload.expectedRevision).toBe('unknown');
    const apply = screen.getByRole('button', { name: 'Apply offline edit' });
    await waitFor(() => expect(apply).toBeEnabled());
    fireEvent.click(apply);
    await waitFor(() => expect(screen.queryByRole('button', { name: /Review offline edits/ })).not.toBeInTheDocument());
    expect(write.mock.lastCall[0].payload.expectedRevision).toBe('updated');
    expect(await listWordConflicts()).toEqual([]);
  });

  test('signs back in and syncs without replacing the active reader', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 9, grade: 2 } });
    const review = vi.fn().mockRejectedValueOnce({ status: 401 }).mockResolvedValue(undefined);
    authLogin.mockResolvedValue(new Response('{}'));
    render(<><textarea aria-label="Reader note" defaultValue="unsaved note" />
      <OfflineIndicator handlers={{ ...noopHandlers, srsReview: review }} /></>);
    fireEvent.click(await screen.findByTestId('offline-indicator'));
    await screen.findByRole('dialog');
    expect(screen.getByLabelText('Reader note')).toHaveValue('unsaved note');
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'secret' } });
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));
    await waitFor(() => expect(review).toHaveBeenCalledTimes(2));
    expect(authLogin).toHaveBeenCalledWith('secret');
    expect(screen.getByLabelText('Reader note')).toHaveValue('unsaved note');
  });

  test('accepts an owner recovery code in the sync dialog during lockout', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 9, grade: 2 } });
    const review = vi.fn().mockRejectedValueOnce({ status: 401 }).mockResolvedValue(undefined);
    authLogin.mockResolvedValueOnce(new Response(JSON.stringify({
      message: 'Sign-in is temporarily locked.', recoveryAvailable: true,
    }), { status: 401 })).mockResolvedValueOnce(new Response('{}'));
    render(<OfflineIndicator handlers={{ ...noopHandlers, srsReview: review }} />);
    fireEvent.click(await screen.findByTestId('offline-indicator'));
    await screen.findByRole('dialog');
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'owner-password' } });
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    fireEvent.change(await screen.findByLabelText(/owner recovery code/i), { target: { value: 'owner-code' } });
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    await waitFor(() => expect(review).toHaveBeenCalledTimes(2));
    expect(authLogin).toHaveBeenLastCalledWith('owner-password', 'owner-code');
  });
  beforeEach(async () => {
    setOnline(true);
    localStorage.removeItem(LAST_AUTH_USER_KEY);
    useAuthStore.setState({
      isAuthenticated: false,
      user: null,
      isLoading: false,
      needsSetup: false,
      localMode: false,
      logoutWarning: null,
    });
    vi.clearAllMocks();
    authStatus.mockResolvedValue({ authenticated: true, user: { id: 'user-1' } });
    try {
      await clearAll();
    } catch {
      // Ignore.
    }
  });

  test('renders nothing when online and the queue is empty', async () => {
    setOnline(true);
    const { container } = render(<OfflineIndicator handlers={noopHandlers} />);
    // Allow effect-triggered pending() to settle.
    await waitFor(() => {
      expect(container.firstChild).toBeNull();
    });
  });

  test('shows the offline badge when navigator is offline', async () => {
    setOnline(false);
    render(<OfflineIndicator handlers={noopHandlers} />);
    await act(async () => { window.dispatchEvent(new Event('offline')); });
    const indicator = await screen.findByTestId('offline-indicator');
    expect(indicator).toHaveAttribute('data-online', 'false');
    expect(indicator).toHaveTextContent(/Offline/);
  });

  test('shows the pending count when there are queued ops while online', async () => {
    setOnline(true);
    await enqueue({ type: 'srsReview', payload: { cardId: 1, grade: 2 } });
    await enqueue({ type: 'srsReview', payload: { cardId: 2, grade: 2 } });

    render(<OfflineIndicator handlers={noopHandlers} pollIntervalMs={50} />);
    const indicator = await screen.findByTestId('offline-indicator');
    await waitFor(() => {
      expect(indicator).toHaveAttribute('data-pending-count', '2');
    });
    expect(indicator).toHaveTextContent(/2 changes pending sync/);
  });

  test('clicking the badge while online triggers drain()', async () => {
    setOnline(true);
    await enqueue({ type: 'srsReview', payload: { cardId: 9, grade: 2 } });

    render(<OfflineIndicator handlers={noopHandlers} pollIntervalMs={50} />);
    const indicator = await screen.findByTestId('offline-indicator');

    fireEvent.click(indicator);

    await waitFor(() => {
      expect(noopHandlers.srsReview).toHaveBeenCalledTimes(1);
    });
  });

  test('reconnect (offline → online) auto-drains the queue', async () => {
    setOnline(false);
    await enqueue({ type: 'srsReview', payload: { cardId: 50, grade: 3 } });

    render(<OfflineIndicator handlers={noopHandlers} pollIntervalMs={50} />);
    await act(async () => { window.dispatchEvent(new Event('offline')); });

    setOnline(true);
    await act(async () => { window.dispatchEvent(new Event('online')); });

    await waitFor(() => {
      expect(noopHandlers.srsReview).toHaveBeenCalledTimes(1);
    });
  });

  test('signing back in as a different user wipes the previous user queued mutations without replaying them', async () => {
    localStorage.setItem(LAST_AUTH_USER_KEY, 'user-1');
    await enqueue({ type: 'srsReview', payload: { cardId: 9, grade: 2 } });
    const review = vi.fn().mockRejectedValueOnce({ status: 401 }).mockResolvedValue(undefined);
    authLogin.mockResolvedValue(new Response('{}'));
    authStatus.mockResolvedValueOnce({ authenticated: true, user: { id: 'user-2' } });

    render(<OfflineIndicator handlers={{ ...noopHandlers, srsReview: review }} />);
    fireEvent.click(await screen.findByTestId('offline-indicator'));
    await screen.findByRole('dialog');

    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'user2-secret' } });
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(async () => expect(await pending()).toBe(0));
    expect(review).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(useAuthStore.getState().user).toEqual({ id: 'user-2' }));
    expect(localStorage.getItem(LAST_AUTH_USER_KEY)).toBe('user-2');
    expect(screen.queryByTestId('offline-indicator')).not.toBeInTheDocument();
  });

  test('keeps sign-in dialog open and avoids replaying queued ops when authStatus reports authenticated: false', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 9, grade: 2 } });
    const review = vi.fn().mockRejectedValueOnce({ status: 401 }).mockResolvedValue(undefined);
    const restoredListener = vi.fn();
    window.addEventListener('lingua-read:offline-events:auth-restored', restoredListener);
    authLogin.mockResolvedValue(new Response('{}'));
    authStatus.mockResolvedValueOnce({ authenticated: false, user: null });

    try {
      render(<OfflineIndicator handlers={{ ...noopHandlers, srsReview: review }} />);
      fireEvent.click(await screen.findByTestId('offline-indicator'));
      await screen.findByRole('dialog');

      fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'secret' } });
      fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

      expect(await screen.findByRole('alert')).toHaveTextContent('Sign in failed.');
      expect(screen.getByRole('dialog')).toBeVisible();
      expect(restoredListener).not.toHaveBeenCalled();
      expect(review).toHaveBeenCalledTimes(1);
      expect(await pending()).toBe(1);
    } finally {
      window.removeEventListener('lingua-read:offline-events:auth-restored', restoredListener);
    }
  });

  test('reconnect while authRequired or mid-signIn for a different user never replays the previous user queue', async () => {
    localStorage.setItem(LAST_AUTH_USER_KEY, 'user-1');
    await enqueue({ type: 'srsReview', payload: { cardId: 9, grade: 2 } });
    const review = vi.fn().mockRejectedValueOnce({ status: 401 }).mockResolvedValue(undefined);
    let resolveStatus;
    const statusPromise = new Promise((resolve) => { resolveStatus = resolve; });
    authLogin.mockResolvedValue(new Response('{}'));
    authStatus.mockReturnValueOnce(statusPromise);

    render(<OfflineIndicator handlers={{ ...noopHandlers, srsReview: review }} />);
    fireEvent.click(await screen.findByTestId('offline-indicator'));
    await screen.findByRole('dialog');

    // Reconnect while authRequired is active before signing in must not drain.
    setOnline(false);
    await act(async () => { window.dispatchEvent(new Event('offline')); });
    setOnline(true);
    await act(async () => { window.dispatchEvent(new Event('online')); });
    expect(review).toHaveBeenCalledTimes(1);

    // Start signIn as a different user, then fire a reconnect while authStatus is still in flight.
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'user2-secret' } });
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));
    await waitFor(() => expect(authStatus).toHaveBeenCalledTimes(1));

    setOnline(false);
    await act(async () => { window.dispatchEvent(new Event('offline')); });
    setOnline(true);
    await act(async () => { window.dispatchEvent(new Event('online')); });
    expect(review).toHaveBeenCalledTimes(1);

    await act(async () => {
      resolveStatus({ authenticated: true, user: { id: 'user-2' } });
    });
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(async () => expect(await pending()).toBe(0));
    expect(review).toHaveBeenCalledTimes(1);
  });

  test('fails closed when authStatus omits authenticated: true', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 9, grade: 2 } });
    const review = vi.fn().mockRejectedValueOnce({ status: 401 }).mockResolvedValue(undefined);
    const restoredListener = vi.fn();
    window.addEventListener('lingua-read:offline-events:auth-restored', restoredListener);
    authLogin.mockResolvedValue(new Response('{}'));
    authStatus.mockResolvedValueOnce({});

    try {
      render(<OfflineIndicator handlers={{ ...noopHandlers, srsReview: review }} />);
      fireEvent.click(await screen.findByTestId('offline-indicator'));
      await screen.findByRole('dialog');

      fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'secret' } });
      fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

      expect(await screen.findByRole('alert')).toHaveTextContent('Sign in failed.');
      expect(screen.getByRole('dialog')).toBeVisible();
      expect(restoredListener).not.toHaveBeenCalled();
      expect(review).toHaveBeenCalledTimes(1);
      expect(await pending()).toBe(1);
    } finally {
      window.removeEventListener('lingua-read:offline-events:auth-restored', restoredListener);
    }
  });

  test('session-ended clears authRequired modal, form fields, and pending badge', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 9, grade: 2 } });
    const review = vi.fn().mockRejectedValueOnce({ status: 401 });
    authLogin.mockResolvedValueOnce(new Response(JSON.stringify({ message: 'Wrong password.' }), { status: 401 }));

    render(<OfflineIndicator handlers={{ ...noopHandlers, srsReview: review }} pollIntervalMs={60_000} />);
    fireEvent.click(await screen.findByTestId('offline-indicator'));
    await screen.findByRole('dialog');
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'user1-secret' } });
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Wrong password.');
    expect(screen.getByText('Sign in to sync', { selector: 'span.badge' })).toBeInTheDocument();

    await act(async () => {
      await clearAll();
      notifyOfflineEvent('session-ended');
    });

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.queryByTestId('offline-indicator')).not.toBeInTheDocument();

    // Re-opening authRequired later must not retain User 1's password or error alert.
    await act(async () => {
      notifyOfflineEvent('auth-required');
    });
    await screen.findByRole('dialog');
    expect(screen.getByLabelText('Password')).toHaveValue('');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  test.each([
    { authenticated: true, user: null },
    { authenticated: true, user: {} },
    { authenticated: true, user: { id: '   ' } },
  ])('fails closed when authStatus omits a usable user id: %j', async (statusPayload) => {
    localStorage.setItem(LAST_AUTH_USER_KEY, 'user-1');
    await enqueue({ type: 'srsReview', payload: { cardId: 9, grade: 2 } });
    const review = vi.fn().mockRejectedValueOnce({ status: 401 }).mockResolvedValue(undefined);
    const restoredListener = vi.fn();
    window.addEventListener('lingua-read:offline-events:auth-restored', restoredListener);
    authLogin.mockResolvedValue(new Response('{}'));
    authStatus.mockResolvedValueOnce(statusPayload);

    try {
      render(<OfflineIndicator handlers={{ ...noopHandlers, srsReview: review }} />);
      fireEvent.click(await screen.findByTestId('offline-indicator'));
      await screen.findByRole('dialog');

      fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'secret' } });
      fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

      expect(await screen.findByRole('alert')).toHaveTextContent('Sign in failed.');
      expect(screen.getByRole('dialog')).toBeVisible();
      expect(restoredListener).not.toHaveBeenCalled();
      expect(review).toHaveBeenCalledTimes(1);
      expect(await pending()).toBe(1);
      expect(useAuthStore.getState().isAuthenticated).toBe(false);
    } finally {
      window.removeEventListener('lingua-read:offline-events:auth-restored', restoredListener);
    }
  });

  test('in-place sign-in invalidates a pre-login in-flight checkAuth so stale unauthenticated status cannot wipe the restored session', async () => {
    localStorage.setItem(LAST_AUTH_USER_KEY, 'user-1');
    rememberOfflineAccount('user-1', false);
    useAuthStore.setState({ isAuthenticated: true, user: { id: 'user-1' }, offlineAccess: false });
    await enqueue({ type: 'srsReview', payload: { cardId: 9, grade: 2 } });
    const review = vi.fn().mockRejectedValueOnce({ status: 401 }).mockResolvedValue(undefined);
    let resolveStaleCheck;
    const staleCheckPromise = new Promise((resolve) => { resolveStaleCheck = resolve; });
    authLogin.mockResolvedValue(new Response('{}'));
    authStatus
      .mockResolvedValueOnce({ authenticated: true, user: { id: 'user-1' } })
      .mockReturnValueOnce(staleCheckPromise)
      .mockResolvedValue({ authenticated: true, user: { id: 'user-1' } });

    try {
      render(<OfflineIndicator handlers={{ ...noopHandlers, srsReview: review }} verifySession={verifySyncSession} />);
      fireEvent.click(await screen.findByTestId('offline-indicator'));
      await screen.findByRole('dialog');

      const preLoginCheck = useAuthStore.getState().checkAuth({ background: true, keepReader: false });

      fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'secret' } });
      fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

      await waitFor(() => expect(review).toHaveBeenCalledTimes(2));
      expect(useAuthStore.getState()).toMatchObject({ isAuthenticated: true, user: { id: 'user-1' } });

      await act(async () => {
        resolveStaleCheck({ authenticated: false, user: null });
        await preLoginCheck;
      });

      expect(useAuthStore.getState()).toMatchObject({ isAuthenticated: true, user: { id: 'user-1' } });
      await expect(verifySyncSession()).resolves.toBe(true);
    } finally {
      forgetOfflineAccount();
      localStorage.removeItem(LAST_AUTH_USER_KEY);
    }
  });
});
