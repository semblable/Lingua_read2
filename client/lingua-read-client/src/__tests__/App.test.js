import 'fake-indexeddb/auto';
import React from 'react';
import '@testing-library/jest-dom';
import { act, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import App from '../App';
import { useAuthStore } from '../utils/store';
import { authStatus, getUserSettings, getRecentTexts, getLibraryContents } from '../utils/api';
import { OFFLINE_ACCOUNT_KEY, SIGNED_OUT_KEY, forgetOfflineAccount, rememberOfflineAccount } from '../utils/storage';

vi.mock('../utils/api', () => ({
  authStatus: vi.fn(),
  authLogin: vi.fn(),
  authLogout: vi.fn(),
  authSetup: vi.fn(),
  getUserSettings: vi.fn(),
  getRecentTexts: vi.fn(),
  // Home now orchestrates a parallel dashboard load + GoalsCard +
  // ResumeAtLevelSection + ContinueLearningCard, so each of those API calls
  // needs a safe default to keep the test from hitting `undefined()`.
  getDashboard: vi.fn(() => Promise.resolve({ languages: [] })),
  getSrsStats: vi.fn(() => Promise.resolve({ dueCount: 0 })),
  getGoals: vi.fn(() => Promise.resolve([])),
  getTexts: vi.fn(() => Promise.resolve([])),
  getText: vi.fn(() => Promise.resolve({})),
  getLibraryContents: vi.fn(() => Promise.resolve({ folders: [], books: [], texts: [], breadcrumbs: [] })),
  getFolders: vi.fn(() => Promise.resolve([])),
}));

// vi.hoisted gives a stable mock reference that both the module mock factory
// AND the test body can assert against (a plain `vi.fn()` inside the factory
// would be created fresh per-call and unreachable from the test file).
//
// Default: resolve to null (no updateSW available — matches dev/test where
// the virtual:pwa-register module isn't loaded).
const { registerServiceWorkerMock } = vi.hoisted(() => ({
  registerServiceWorkerMock: vi.fn(async () => null),
}));

vi.mock('../utils/offline/registerServiceWorker', () => ({
  registerServiceWorker: registerServiceWorkerMock,
}));

vi.mock('../pages/TextDisplay', () => ({
  default: () => <div data-testid="reader-view">Reader</div>,
}));

describe('App', () => {
  beforeEach(() => {
    localStorage.clear();
    useAuthStore.setState({
      isAuthenticated: false,
      user: null,
      isLoading: true,
      needsSetup: false,
      offlineAccess: false,
    });
    authStatus.mockReset();
    getUserSettings.mockReset();
    getRecentTexts.mockReset();
    registerServiceWorkerMock.mockClear();
  });

  afterEach(() => {
    window.history.pushState({}, '', '/');
    localStorage.clear();
  });

  test('renders loading then navigation after auth check', async () => {
    authStatus.mockResolvedValue({
      authenticated: true,
      needsSetup: false,
      user: { id: 'user-1', email: 'user@example.com' }
    });
    getUserSettings.mockResolvedValue({});
    getRecentTexts.mockResolvedValue([]);

    render(
      <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <App />
      </MemoryRouter>
    );

    expect(screen.getByText(/loading/i)).toBeInTheDocument();

    // The navbar brand is the first authenticated-shell element to render.
    await waitFor(() =>
      expect(screen.getByRole('link', { name: /LinguaRead/i })).toBeInTheDocument()
    );
    await waitFor(() => expect(getRecentTexts).toHaveBeenCalled());
    // With no dashboard languages AND no recent texts, the new Home falls
    // through to the OnboardingHome takeover.
    await screen.findByTestId('onboarding-home');
  });

  test('registers the PWA service worker on mount (Feature 3)', async () => {
    authStatus.mockResolvedValue({
      authenticated: true, needsSetup: false,
      user: { id: 'user-1', email: 'user@example.com' }
    });
    getUserSettings.mockResolvedValue({});
    getRecentTexts.mockResolvedValue([]);

    render(
      <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <App />
      </MemoryRouter>
    );

    await waitFor(() => expect(registerServiceWorkerMock).toHaveBeenCalledTimes(1));
  });

  test.each(['/books', '/texts'])('the old %s list redirects to the Library', async (path) => {
    authStatus.mockResolvedValue({
      authenticated: true, needsSetup: false,
      user: { id: 'user-1', email: 'user@example.com' }
    });
    getUserSettings.mockResolvedValue({});
    getRecentTexts.mockResolvedValue([]);

    render(
      <MemoryRouter initialEntries={[path]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <App />
      </MemoryRouter>
    );

    await waitFor(() => expect(getLibraryContents).toHaveBeenCalledWith(null));
    expect(await screen.findByText('Your library is empty')).toBeInTheDocument();
  });

  test('cross-tab removal of OFFLINE_ACCOUNT_KEY on /texts/123 triggers in-place re-auth without unmounting the reader, while SIGNED_OUT_KEY and offlineAccess lock immediately', async () => {
    window.history.pushState({}, '', '/texts/123');
    authStatus.mockResolvedValue({
      authenticated: true,
      needsSetup: false,
      user: { id: 'user-1', email: 'user@example.com' }
    });
    getUserSettings.mockResolvedValue({});

    const authRequiredListener = vi.fn();
    window.addEventListener('lingua-read:offline-events:auth-required', authRequiredListener);
    try {
      render(
        <MemoryRouter initialEntries={['/texts/123']} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <App />
        </MemoryRouter>
      );

      expect(await screen.findByTestId('reader-view')).toBeInTheDocument();

      await act(async () => {
        forgetOfflineAccount();
        window.dispatchEvent(new StorageEvent('storage', { key: OFFLINE_ACCOUNT_KEY, newValue: null }));
      });

      expect(authRequiredListener).toHaveBeenCalledTimes(1);
      expect(useAuthStore.getState().isAuthenticated).toBe(true);
      expect(screen.getByTestId('reader-view')).toBeInTheDocument();
      expect(await screen.findByRole('dialog')).toBeInTheDocument();

      // When offlineAccess is true, cross-tab OFFLINE_ACCOUNT_KEY removal still locks immediately.
      await act(async () => {
        rememberOfflineAccount('user-1', false);
        useAuthStore.setState({ offlineAccess: true, isAuthenticated: true, user: { id: 'user-1' } });
        forgetOfflineAccount();
        window.dispatchEvent(new StorageEvent('storage', { key: OFFLINE_ACCOUNT_KEY, newValue: null }));
      });

      expect(useAuthStore.getState().isAuthenticated).toBe(false);
      await waitFor(() => expect(screen.queryByTestId('reader-view')).not.toBeInTheDocument());

      // Re-mount online on /texts/123 and verify SIGNED_OUT_KEY = '1' still locks immediately.
      authStatus.mockResolvedValue({
        authenticated: true,
        needsSetup: false,
        user: { id: 'user-1', email: 'user@example.com' }
      });
      await act(async () => {
        await useAuthStore.getState().checkAuth();
      });
      expect(await screen.findByTestId('reader-view')).toBeInTheDocument();

      await act(async () => {
        window.dispatchEvent(new StorageEvent('storage', { key: SIGNED_OUT_KEY, newValue: '1' }));
      });
      expect(useAuthStore.getState().isAuthenticated).toBe(false);
      await waitFor(() => expect(screen.queryByTestId('reader-view')).not.toBeInTheDocument());
    } finally {
      window.removeEventListener('lingua-read:offline-events:auth-required', authRequiredListener);
      window.history.pushState({}, '', '/');
    }
  });
});
