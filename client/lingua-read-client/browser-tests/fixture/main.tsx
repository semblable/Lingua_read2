import React, { lazy, Suspense } from 'react';
import { createRoot } from 'react-dom/client';
import { createBrowserRouter, Route, RouterProvider, Routes, useLocation } from 'react-router-dom';
import 'bootstrap/dist/css/bootstrap.min.css';
import 'bootstrap-icons/font/bootstrap-icons.min.css';
import '@fontsource/inter/400.css';
import '@fontsource/inter/500.css';
import '@fontsource/inter/600.css';
import '@fontsource/inter/700.css';
import '@fontsource/lora/400.css';
import '@fontsource/lora/500.css';
import '@fontsource/lora/600.css';
import '@fontsource/lora/700.css';
import '../../src/index.css';
import '../../src/App.css';
import Home from '../../src/pages/Home';
import Navigation from '../../src/components/Navigation';
import { getInitialSettings, SettingsContext } from '../../src/contexts/SettingsContext';
import { useAuthStore } from '../../src/utils/store';

// eslint-disable-next-line react-refresh/only-export-components -- Standalone test entry point.
const LayoutFixture = lazy(() => import('./LayoutFixture'));
// eslint-disable-next-line react-refresh/only-export-components -- Standalone test entry point.
const SrsDecks = lazy(() => import('../../src/pages/SrsDecks'));
// eslint-disable-next-line react-refresh/only-export-components -- Standalone test entry point.
const SrsDeckBrowser = lazy(() => import('../../src/pages/SrsDeckBrowser'));
// eslint-disable-next-line react-refresh/only-export-components -- Standalone test entry point.
const SrsReview = lazy(() => import('../../src/pages/SrsReview'));

// Playwright supplies a new browser context for every test. Seed this context's
// real store without bootstrapping account sessions or background offline work.
useAuthStore.setState({
  isAuthenticated: true,
  isLoading: false,
  localMode: true,
  user: { id: 'synthetic-browser-learner', username: 'Zoë' },
});

// eslint-disable-next-line react-refresh/only-export-components -- Standalone test entry point.
function RouteDestination() {
  const location = useLocation();
  return <p data-testid="route-destination">{location.pathname}{location.search}</p>;
}

const srsFixtureSettings = {
  ...getInitialSettings(),
  srsCardType: 'mixed',
  srsExampleSentenceDisplay: 'front' as const,
};

// eslint-disable-next-line react-refresh/only-export-components -- Standalone test entry point.
function FixtureApp() {
  const enableSrsBrowser = typeof sessionStorage !== 'undefined' && sessionStorage.getItem('browser-test-srs-browser') === '1';

  return (
    <div className="App">
      <p className="small text-center m-0 p-1">Browser test fixture · synthetic sample data</p>
      <Navigation />
      <div className="app-route-content">
        <Routes>
          <Route path="/" element={<Home />} />
          <Route path="/layout/*" element={<Suspense fallback={<p>Loading layout</p>}><LayoutFixture /></Suspense>} />
          {enableSrsBrowser && (
            <>
              <Route
                path="/srs/decks"
                element={
                  <Suspense fallback={<p>Loading decks</p>}>
                    <SrsDecks />
                  </Suspense>
                }
              />
              <Route
                path="/srs/decks/:languageId"
                element={
                  <SettingsContext.Provider
                    value={{
                      settings: srsFixtureSettings,
                      loadingSettings: false,
                      errorSettings: null,
                      updateSetting: () => {},
                      refetchSettings: async () => {},
                    }}
                  >
                    <Suspense fallback={<p>Loading deck browser</p>}>
                      <SrsDeckBrowser />
                    </Suspense>
                  </SettingsContext.Provider>
                }
              />
              <Route
                path="/srs"
                element={
                  <SettingsContext.Provider
                    value={{
                      settings: srsFixtureSettings,
                      loadingSettings: false,
                      errorSettings: null,
                      updateSetting: () => {},
                      refetchSettings: async () => {},
                    }}
                  >
                    <Suspense fallback={<p>Loading review</p>}>
                      <SrsReview />
                    </Suspense>
                  </SettingsContext.Provider>
                }
              />
            </>
          )}
          <Route path="*" element={<RouteDestination />} />
        </Routes>
      </div>
    </div>
  );
}

const router = createBrowserRouter([{ path: '*', element: <FixtureApp /> }]);

createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <RouterProvider router={router} />
  </React.StrictMode>,
);
