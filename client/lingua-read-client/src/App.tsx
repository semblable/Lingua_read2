import { accountSession, can, isAccountMode, isMultiUser, modeKey, privateStorage } from './utils/accountSession';
import { AccountGate, SessionGuard } from './components/Accounts';
import { AccountOfflineSession, AccountOfflineUnlock } from './components/AccountOffline';
import { hasGrant } from './utils/accountLinks';
import { OFFLINE_ACCOUNT_KEY, SIGNED_OUT_KEY, readOfflineAccount, safeLocalStorageSetItem } from './utils/storage';
import { DEFAULT_READER_APPEARANCE } from './utils/readerAppearance';
import { loginReturnPath } from './utils/helpers';
import React, { useContext, useEffect, useRef, Suspense, lazy } from 'react';
import { Routes, Route, Navigate, Outlet, useLocation } from 'react-router-dom';
import { hasBootedLegacy, lockOfflineSession, normalizeAuthUserId, useAuthStore, verifySyncSession } from './utils/store';
import './App.css';
import { getInitialSettings, SettingsContext } from './contexts/SettingsContext';
import { SettingsProvider } from './contexts/SettingsProvider';
import { applyReaderStatusMarkers, readCachedTheme, watchTheme } from './utils/theme';

// Components (always needed)
import Navigation from './components/Navigation';
import ErrorBoundary from './components/ErrorBoundary';
import OfflineIndicator from './components/offline/OfflineIndicator';
import { productionSyncHandlers } from './utils/offline/handlers';
import { registerServiceWorker } from './utils/offline/registerServiceWorker';
import { migrateLegacyBookmarks } from './utils/bookmarkSync';
import { notifyOfflineEvent, subscribeOfflineEvent } from './utils/offline/events';

// Pages needed on initial render (eager)
import Home from './pages/Home';
import Login from './pages/Login';
import Setup from './pages/Setup';

// Pages loaded on-demand (lazy)
const TextCreate = lazy(() => import('./pages/TextCreate'));
const TextDisplay = lazy(() => import('./pages/TextDisplay'));
const BookCreate = lazy(() => import('./pages/BookCreate'));
const BookDetail = lazy(() => import('./pages/BookDetail'));
const Statistics = lazy(() => import('./pages/Statistics'));
const UserSettings = lazy(() => import('./pages/UserSettings'));
const CreateAudioLesson = lazy(() => import('./pages/CreateAudioLesson'));
const LanguagesPage = lazy(() => import('./components/settings/LanguagesPage'));
const BatchAudioCreate = lazy(() => import('./pages/BatchAudioCreate'));
const TermsPage = lazy(() => import('./pages/TermsPage'));
const SrsReview = lazy(() => import('./pages/SrsReview'));
const SrsDecks = lazy(() => import('./pages/SrsDecks'));
const SrsDeckBrowser = lazy(() => import('./pages/SrsDeckBrowser'));
const SrsStoryReview = lazy(() => import('./pages/SrsStoryReview'));
const Library = lazy(() => import('./pages/Library'));
const Dashboard = lazy(() => import('./pages/Dashboard'));
const Goals = lazy(() => import('./pages/Goals'));
const HomeLite = lazy(() => import('./pages/HomeLite'));
const Downloads = lazy(() => import('./pages/Downloads'));

// Simple loading component
const Loading = () => <div className="d-flex justify-content-center align-items-center vh-100">Loading...</div>;

// Protected Route Component
const ProtectedRoute = ({ isAuthenticated, isLoading }: { isAuthenticated: boolean; isLoading: boolean }) => {
  if (isLoading) {
    return <Loading />;
  }
  return isAuthenticated ? <Outlet /> : <Navigate to="/login" />;
};

// Inner component that has access to SettingsContext (only rendered when authenticated)
const AuthenticatedApp = () => {
  const location = useLocation();
  const { isAuthenticated, isLoading, offlineAccess } = useAuthStore();
  const settingsContext = useContext(SettingsContext);
  const offlineIndicatorRef = useRef<HTMLDivElement>(null);

  // Bookmarks used to live only in this browser; upload them once so they sync.
  useEffect(() => {
    if (isAuthenticated && !isMultiUser() && !offlineAccess) void migrateLegacyBookmarks();
  }, [isAuthenticated, offlineAccess]);

  // Apply line spacing from settings
  useEffect(() => {
    if (settingsContext && settingsContext.settings && settingsContext.settings.lineSpacing) {
      document.body.style.setProperty('--reading-line-height', String(settingsContext.settings.lineSpacing));
      safeLocalStorageSetItem('lineSpacing', String(settingsContext.settings.lineSpacing));
    } else {
      const savedLineSpacing = privateStorage.getItem('lineSpacing') || String(DEFAULT_READER_APPEARANCE.lineSpacing);
      document.body.style.setProperty('--reading-line-height', savedLineSpacing);
    }
  }, [settingsContext]);

  // Load initial line spacing from localStorage on mount
  useEffect(() => {
    const initialLineSpacing = privateStorage.getItem('lineSpacing') || String(DEFAULT_READER_APPEARANCE.lineSpacing);
    document.body.style.setProperty('--reading-line-height', initialLineSpacing);
  }, []);

  // Apply paragraph spacing from settings
  useEffect(() => {
    if (settingsContext && settingsContext.settings && settingsContext.settings.paragraphSpacing) {
      document.body.style.setProperty('--reader-paragraph-spacing', settingsContext.settings.paragraphSpacing + 'em');
      safeLocalStorageSetItem('paragraphSpacing', String(settingsContext.settings.paragraphSpacing));
    } else {
      const saved = privateStorage.getItem('paragraphSpacing') || '1.0';
      document.body.style.setProperty('--reader-paragraph-spacing', saved + 'em');
    }
  }, [settingsContext]);

  // Load initial paragraph spacing from localStorage on mount
  useEffect(() => {
    const initial = privateStorage.getItem('paragraphSpacing') || '1.0';
    document.body.style.setProperty('--reader-paragraph-spacing', initial + 'em');
  }, []);

  return (
    <div className="App">
      <Navigation />
      {(!isMultiUser() || can('offline-study')) && <div className="app-offline-indicator" ref={offlineIndicatorRef}>
        <OfflineIndicator handlers={productionSyncHandlers} verifySession={verifySyncSession} />
      </div>}
      <div className="app-route-content">
        <ErrorBoundary key={location.pathname}>
          <Suspense fallback={<Loading />}>
            <Routes>
              <Route path="/" element={offlineAccess ? <Navigate to="/downloads" replace /> :
                settingsContext.settings.minimalHome ? <HomeLite /> : <Home />} />
              <Route path="/login" element={<Navigate to={loginReturnPath(location.search)} replace />} />

              <Route element={<ProtectedRoute isAuthenticated={isAuthenticated} isLoading={isLoading} />}>
                {(!isMultiUser() || can('offline-study')) && <Route path="/downloads" element={<Downloads />} />}
                {(!isMultiUser() || can('offline-study')) && <Route path="/downloads/:textId" element={<Downloads />} />}
                <Route path="/library" element={<Library />} />
                <Route path="/library/:folderId" element={<Library />} />

                {/* The old book and text lists live on in the Library. */}
                <Route path="/books" element={<Navigate to="/library" replace />} />
                <Route path="/books/create" element={<BookCreate />} />
                <Route path="/books/:bookId" element={<BookDetail />} />

                <Route path="/texts" element={<Navigate to="/library" replace />} />
                <Route path="/texts/create" element={<TextCreate />} />
                <Route path="/texts/:textId" element={<TextDisplay />} />
                {(!isMultiUser() || can('audio')) && <Route path="/texts/create-audio" element={<CreateAudioLesson />} />}
                {(!isMultiUser() || can('audio')) && <Route path="/texts/create-batch-audio" element={<BatchAudioCreate />} />}

                <Route path="/dashboard" element={<Dashboard />} />
                <Route path="/goals" element={<Goals />} />
                <Route path="/statistics" element={<Statistics />} />
                <Route path="/terms" element={<TermsPage />} />
                <Route path="/srs" element={<SrsReview />} />
                {(!isMultiUser() || can('decks')) && <Route path="/srs/decks" element={<SrsDecks />} />}
                {(!isMultiUser() || can('decks')) && <Route path="/srs/decks/:languageId" element={<SrsDeckBrowser />} />}
                {(!isMultiUser() || can('decks')) && <Route path="/srs/story" element={<SrsStoryReview />} />}

                <Route path="/settings/preferences" element={<Navigate to="/settings" replace />} />
                <Route path="/settings" element={<UserSettings offlineIndicatorRef={offlineIndicatorRef} sectionHash={location.hash} navigationKey={location.key} />} />
                <Route path="/settings/languages" element={!isMultiUser() || can("manage-presets") ? <LanguagesPage /> : <Navigate to="/" replace />} />
              </Route>

              <Route path="*" element={<Navigate to="/" />} />
            </Routes>
          </Suspense>
        </ErrorBoundary>
      </div>
    </div>
  );
};

// Top-level component: gates auth, wraps authenticated content with SettingsProvider
function App() {
  const { statusError, isAuthenticated, isLoading, needsSetup, offlineAccess, offlineUnlockAvailable, user, checkAuth } = useAuthStore();

  useEffect(() => {
    checkAuth();
  }, [checkAuth]);

  useEffect(() => {
    const handleModeChange = (event: StorageEvent) => {
      if (event.key !== modeKey || !isAccountMode(event.newValue) || isMultiUser()) return;
      if (hasBootedLegacy()) {
        lockOfflineSession();
        window.location.replace('/');
        return;
      }
      // Reusing the document keeps a scrubbed recovery link in memory.
      const duringStartup = useAuthStore.getState().isLoading;
      void checkAuth({ background: true }).then(() => {
        if (hasBootedLegacy()) {
          lockOfflineSession();
          window.location.replace('/');
          return;
        }
        if (duringStartup && !isMultiUser()) return checkAuth({ background: true });
      });
    };
    window.addEventListener('storage', handleModeChange);
    return () => window.removeEventListener('storage', handleModeChange);
  }, [checkAuth]);

  useEffect(() => {
    // The unlock screen has no bound account yet. Its offline session must
    // reconnect explicitly, never through a legacy tab's online handler.
    if (isLoading || offlineUnlockAvailable || isMultiUser()) return;
    const recheck = () => {
      const keepReader = /^\/texts\/\d+$/.test(window.location.pathname);
      void checkAuth({ background: true, keepReader });
    };
    const handleStorage = (event: StorageEvent) => {
      if (event.key === SIGNED_OUT_KEY && event.newValue === '1') {
        lockOfflineSession();
        return;
      }
      if (event.key !== OFFLINE_ACCOUNT_KEY && event.key !== null) return;
      const owner = readOfflineAccount()?.id;
      const activeOwner = normalizeAuthUserId(useAuthStore.getState().user?.id);
      if (owner === activeOwner) return;
      if (!owner && activeOwner && !useAuthStore.getState().offlineAccess && /^\/texts\/\d+$/.test(window.location.pathname)) {
        notifyOfflineEvent('auth-required');
        return;
      }
      if (activeOwner) lockOfflineSession();
      if (owner) recheck();
    };
    const stop = subscribeOfflineEvent('auth-required', () => {
      if (useAuthStore.getState().offlineAccess || /^\/downloads(?:\/|$)/.test(window.location.pathname)) recheck();
    });
    const onVisible = () => {
      if (!document.hidden && navigator.onLine) recheck();
    };
    const onPageShow = (event: PageTransitionEvent) => { if (event.persisted) recheck(); };
    window.addEventListener('online', recheck);
    window.addEventListener('pageshow', onPageShow);
    window.addEventListener('storage', handleStorage);
    document.addEventListener('visibilitychange', onVisible);
    return () => {
      stop();
      window.removeEventListener('online', recheck);
      window.removeEventListener('pageshow', onPageShow);
      window.removeEventListener('storage', handleStorage);
      document.removeEventListener('visibilitychange', onVisible);
    };
  }, [checkAuth, isLoading, offlineUnlockAvailable]);

  // Register the PWA service worker once on mount. Safe in tests — the
  // wrapper silently skips when the virtual module isn't available.
  //
  // With `registerType: 'autoUpdate'` a new service worker takes over by
  // itself; the page reloads only if it is from an older build (see
  // registerServiceWorker.ts) — no manual prompt needed.
  useEffect(() => {
    if (!isLoading && !statusError && !offlineAccess && (!isMultiUser() || can('offline-study'))) void registerServiceWorker();
  }, [isLoading, statusError, offlineAccess]);

  // Apply theme early (even before auth) so login/setup pages respect saved theme
  useEffect(() => {
    if (isLoading || statusError || isMultiUser()) return;
    applyReaderStatusMarkers(getInitialSettings().readerStatusMarkersEnabled);
    return watchTheme(readCachedTheme);
  }, [isLoading, statusError]);

  if (isLoading) {
    return <Loading />;
  }

  if (offlineUnlockAvailable && statusError) return <AccountOfflineUnlock />;
  if (statusError) return <AccountGate key="error" error={statusError} />;
  if (accountSession() && (!isAuthenticated || (accountSession()?.accountMode === 'online' && hasGrant()))) {
    const gateKey = `${accountSession()!.accountMode}:${accountSession()!.setupState ?? ''}:${hasGrant() ? 'grant' : 'std'}`;
    return <AccountGate key={gateKey} />;
  }
  if (needsSetup) {
    return <Setup />;
  }

  if (!isAuthenticated) {
    return <Login />;
  }

  return (
    <SettingsProvider key={normalizeAuthUserId(user?.id)} loadRemote={!offlineAccess}>
      {isMultiUser() && offlineAccess ? <AccountOfflineSession>
        <OfflineIndicator handlers={productionSyncHandlers} verifySession={verifySyncSession} />
        <Suspense fallback={<Loading />}>
          <Routes>
            <Route path="/downloads" element={<Downloads />} />
            <Route path="/downloads/:textId" element={<Downloads />} />
            <Route path="/texts/:textId" element={<TextDisplay />} />
            <Route path="/srs" element={<SrsReview />} />
            <Route path="*" element={<Navigate to="/downloads" replace />} />
          </Routes>
        </Suspense>
      </AccountOfflineSession> : isMultiUser() ? <SessionGuard><AuthenticatedApp /></SessionGuard> : <AuthenticatedApp />}
    </SettingsProvider>
  );
}

export default App;
