import { useAuthStore } from '../utils/store';
import { authStatus, authLogin, authLogout, authSetup } from '../utils/api';
import { clearOfflineState } from '../utils/offline/cleanup';
import { AuthStatusUnavailable } from '../utils/api/auth';
import { LAST_AUTH_USER_KEY, markSignedOut, rememberOfflineAccount } from '../utils/storage';

vi.mock('../utils/api', () => ({
  authStatus: vi.fn(),
  authLogin: vi.fn(),
  authLogout: vi.fn(),
  authSetup: vi.fn()
}));

vi.mock('../utils/offline/cleanup', () => ({
  clearOfflineState: vi.fn(async () => {})
}));

const initialState = {
  isAuthenticated: false,
  user: null,
  isLoading: true,
  needsSetup: false,
  offlineAccess: false,
  logoutWarning: null
};

describe('useAuthStore', () => {
  beforeEach(() => {
    localStorage.clear();
    useAuthStore.setState(initialState);
    vi.clearAllMocks();
  });

  test('initial state has correct defaults', () => {
    const state = useAuthStore.getState();
    expect(state.isAuthenticated).toBe(false);
    expect(state.user).toBeNull();
    expect(state.isLoading).toBe(true);
    expect(state.needsSetup).toBe(false);
  });

  // --- checkAuth ---

  test('checkAuth sets authenticated state from API response', async () => {
    authStatus.mockResolvedValue({
      authenticated: true,
      needsSetup: false,
      user: { id: 'u1', email: 'u@test.com' }
    });

    await useAuthStore.getState().checkAuth();

    const state = useAuthStore.getState();
    expect(state.isAuthenticated).toBe(true);
    expect(state.user).toEqual({ id: 'u1', email: 'u@test.com' });
    expect(state.isLoading).toBe(false);
    expect(state.needsSetup).toBe(false);
  });

  test('checkAuth sets needsSetup when returned by status', async () => {
    authStatus.mockResolvedValue({
      authenticated: false,
      needsSetup: true,
      user: null
    });

    await useAuthStore.getState().checkAuth();

    const state = useAuthStore.getState();
    expect(state.needsSetup).toBe(true);
    expect(state.isAuthenticated).toBe(false);
  });

  test('checkAuth handles API failure gracefully', async () => {
    authStatus.mockRejectedValue(new Error('Network error'));

    await useAuthStore.getState().checkAuth();

    const state = useAuthStore.getState();
    expect(state.isAuthenticated).toBe(false);
    expect(state.user).toBeNull();
    expect(state.isLoading).toBe(false);
    expect(state.needsSetup).toBe(false);
  });

  test('only an unreachable auth endpoint can restore the saved offline account', async () => {
    localStorage.setItem(LAST_AUTH_USER_KEY, 'u1');
    rememberOfflineAccount('u1', false);
    authStatus.mockRejectedValueOnce(new AuthStatusUnavailable());
    await useAuthStore.getState().checkAuth();
    expect(useAuthStore.getState()).toMatchObject({ isAuthenticated: true, offlineAccess: true, user: { id: 'u1' } });

    authStatus.mockResolvedValueOnce({ authenticated: false });
    await useAuthStore.getState().checkAuth({ background: true });
    authStatus.mockRejectedValueOnce(new AuthStatusUnavailable());
    await useAuthStore.getState().checkAuth();
    expect(useAuthStore.getState()).toMatchObject({ isAuthenticated: false, offlineAccess: false, user: null });
  });

  test('offline sign-out survives reconnect even if the cookie was not revoked', async () => {
    localStorage.setItem(LAST_AUTH_USER_KEY, 'u1');
    rememberOfflineAccount('u1', false);
    useAuthStore.setState({ isAuthenticated: true, user: { id: 'u1' }, offlineAccess: true });
    authLogout.mockRejectedValue(new TypeError('Failed to fetch'));
    await useAuthStore.getState().logout();

    authStatus.mockResolvedValue({ authenticated: true, user: { id: 'u1' } });
    await useAuthStore.getState().checkAuth();
    expect(useAuthStore.getState().isAuthenticated).toBe(false);
  });

  test('a sign-out during a background scope change prevents restoring offline access', async () => {
    localStorage.setItem(LAST_AUTH_USER_KEY, 'u1');
    rememberOfflineAccount('u1', false);
    authStatus.mockResolvedValue({ authenticated: true, user: { id: 'u2' } });
    let finishCleanup;
    clearOfflineState.mockImplementationOnce(() => new Promise(resolve => { finishCleanup = resolve; }));
    const status = useAuthStore.getState().checkAuth({ background: true });
    await vi.waitFor(() => expect(finishCleanup).toBeTypeOf('function'));
    markSignedOut();
    finishCleanup();
    await status;
    expect(useAuthStore.getState()).toMatchObject({ isAuthenticated: false, offlineAccess: false, user: null });
  });

  // --- login ---

  test('login calls authLogin then authStatus and sets authenticated', async () => {
    authLogin.mockResolvedValue({ ok: true });
    authStatus.mockResolvedValue({
      authenticated: true,
      needsSetup: false,
      user: { id: 'u1', email: 'u@test.com' }
    });

    await useAuthStore.getState().login('mypassword');

    expect(authLogin).toHaveBeenCalledWith('mypassword');
    expect(authStatus).toHaveBeenCalled();
    const state = useAuthStore.getState();
    expect(state.isAuthenticated).toBe(true);
    expect(state.user).toEqual({ id: 'u1', email: 'u@test.com' });
    expect(state.needsSetup).toBe(false);
  });

  test('login throws on failed response', async () => {
    authLogin.mockResolvedValue({
      ok: false,
      json: () => Promise.resolve({ message: 'Invalid password.' })
    });

    await expect(useAuthStore.getState().login('wrong'))
      .rejects.toThrow('Invalid password.');
  });

  test('login throws with fallback message when JSON parse fails', async () => {
    authLogin.mockResolvedValue({
      ok: false,
      json: () => Promise.reject(new Error('parse error'))
    });

    await expect(useAuthStore.getState().login('wrong'))
      .rejects.toThrow('Login failed.');
  });

  // --- logout ---

  test('logout calls authLogout and clears state', async () => {
    useAuthStore.setState({ isAuthenticated: true, user: { id: 'u1' } });
    authLogout.mockResolvedValue({ ok: true });

    await useAuthStore.getState().logout();

    expect(authLogout).toHaveBeenCalled();
    const state = useAuthStore.getState();
    expect(state.isAuthenticated).toBe(false);
    expect(state.user).toBeNull();
  });

  test('logout clears state even when authLogout throws', async () => {
    useAuthStore.setState({ isAuthenticated: true, user: { id: 'u1' } });
    authLogout.mockRejectedValue(new Error('Network error'));

    await useAuthStore.getState().logout();

    const state = useAuthStore.getState();
    expect(state.isAuthenticated).toBe(false);
    expect(state.user).toBeNull();
  });

  test('logout wipes offline caches and queue (cross-user leak fix)', async () => {
    useAuthStore.setState({ isAuthenticated: true, user: { id: 'u1' } });
    authLogout.mockResolvedValue({ ok: true });

    await useAuthStore.getState().logout();

    expect(clearOfflineState).toHaveBeenCalledTimes(1);
  });

  test('logout still wipes offline state when the server-side logout fails', async () => {
    useAuthStore.setState({ isAuthenticated: true, user: { id: 'u1' } });
    authLogout.mockRejectedValue(new Error('Network error'));

    await useAuthStore.getState().logout();

    expect(clearOfflineState).toHaveBeenCalledTimes(1);
    expect(useAuthStore.getState().isAuthenticated).toBe(false);
    expect(useAuthStore.getState().logoutWarning).toContain('could not be confirmed');
  });

  // --- setup ---

  test('setup calls authSetup then authStatus and sets authenticated', async () => {
    authSetup.mockResolvedValue({ ok: true });
    authStatus.mockResolvedValue({
      authenticated: true,
      needsSetup: false,
      user: { id: 'u1', email: 'u@test.com' }
    });

    await useAuthStore.getState().setup('newpassword');

    expect(authSetup).toHaveBeenCalledWith('newpassword', undefined);
    expect(authStatus).toHaveBeenCalled();
    const state = useAuthStore.getState();
    expect(state.isAuthenticated).toBe(true);
    expect(state.needsSetup).toBe(false);
  });

  test('setup throws on failed response', async () => {
    authSetup.mockResolvedValue({
      ok: false,
      json: () => Promise.resolve({ message: 'Password is already set.' })
    });

    await expect(useAuthStore.getState().setup('pw'))
      .rejects.toThrow('Password is already set.');
  });

  test('setup sets needsSetup to false on success', async () => {
    useAuthStore.setState({ needsSetup: true });
    authSetup.mockResolvedValue({ ok: true });
    authStatus.mockResolvedValue({
      authenticated: true,
      needsSetup: false,
      user: { id: 'u1' }
    });

    await useAuthStore.getState().setup('newpassword');

    expect(useAuthStore.getState().needsSetup).toBe(false);
  });

  test('account switching on login or checkAuth wipes offline state, while same-user re-auth keeps it', async () => {
    authLogin.mockResolvedValue({ ok: true });
    authStatus.mockResolvedValueOnce({ authenticated: true, needsSetup: false, user: { id: 'u1' } });
    await useAuthStore.getState().login('pw1');
    expect(clearOfflineState).not.toHaveBeenCalled();

    // Same user re-checking auth preserves offline state.
    authStatus.mockResolvedValueOnce({ authenticated: true, needsSetup: false, user: { id: 'u1' } });
    await useAuthStore.getState().checkAuth();
    expect(clearOfflineState).not.toHaveBeenCalled();

    // Switching to another account without an explicit logout clears caches and queue.
    authStatus.mockResolvedValueOnce({ authenticated: true, needsSetup: false, user: { id: 'u2' } });
    await useAuthStore.getState().login('pw2');
    expect(clearOfflineState).toHaveBeenCalledTimes(1);
    expect(useAuthStore.getState().user).toEqual({ id: 'u2' });

    // Switching via checkAuth (e.g. session cookie changed in another tab) also clears.
    authStatus.mockResolvedValueOnce({ authenticated: true, needsSetup: false, user: { id: 'u3' } });
    await useAuthStore.getState().checkAuth();
    expect(clearOfflineState).toHaveBeenCalledTimes(2);
    expect(useAuthStore.getState().user).toEqual({ id: 'u3' });
  });

  test('account switch after reload (null store user, persisted LAST_AUTH_USER_KEY) clears via checkAuth and setup', async () => {
    localStorage.setItem(LAST_AUTH_USER_KEY, 'u1');
    authStatus.mockResolvedValueOnce({ authenticated: true, needsSetup: false, user: { id: 'u2' } });
    await useAuthStore.getState().checkAuth();
    expect(clearOfflineState).toHaveBeenCalledTimes(1);
    expect(localStorage.getItem(LAST_AUTH_USER_KEY)).toBe('u2');

    // setup() switching from persisted u2 -> u3 also clears offline state.
    useAuthStore.setState(initialState);
    authSetup.mockResolvedValue({ ok: true });
    authStatus.mockResolvedValueOnce({ authenticated: true, needsSetup: false, user: { id: 'u3' } });
    await useAuthStore.getState().setup('newpassword123');
    expect(clearOfflineState).toHaveBeenCalledTimes(2);
    expect(localStorage.getItem(LAST_AUTH_USER_KEY)).toBe('u3');
  });

  test('login waits for an in-flight logout and a failed logout does not clobber logoutWarning after a newer login', async () => {
    useAuthStore.setState({ isAuthenticated: true, user: { id: 'u1' } });
    let rejectLogout;
    authLogout.mockImplementationOnce(() => new Promise((_, reject) => { rejectLogout = reject; }));
    authLogin.mockResolvedValueOnce({ ok: true });
    authStatus.mockResolvedValueOnce({ authenticated: true, needsSetup: false, user: { id: 'u1' } });

    const logoutPromise = useAuthStore.getState().logout();
    const loginPromise = useAuthStore.getState().login('secret');

    await Promise.resolve();
    expect(authLogin).not.toHaveBeenCalled();

    rejectLogout(new Error('Network error'));
    await Promise.all([logoutPromise, loginPromise]);

    expect(authLogin).toHaveBeenCalledWith('secret');
    expect(useAuthStore.getState().isAuthenticated).toBe(true);
    expect(useAuthStore.getState().logoutWarning).toBeNull();
  });
});
