import { StrictMode, useRef } from 'react';
import { createRoot } from 'react-dom/client';
import { BrowserRouter, Route, Routes } from 'react-router-dom';
import 'bootstrap/dist/css/bootstrap.min.css';
import 'bootstrap-icons/font/bootstrap-icons.min.css';
import '@fontsource/inter/400.css';
import '@fontsource/inter/500.css';
import '@fontsource/inter/600.css';
import '@fontsource/inter/700.css';
import '../../src/index.css';
import '../../src/App.css';
import Navigation from '../../src/components/Navigation';
import OfflineIndicator from '../../src/components/offline/OfflineIndicator';
import { SettingsProvider } from '../../src/contexts/SettingsProvider';
import UserSettings from '../../src/pages/UserSettings';
import { productionSyncHandlers } from '../../src/utils/offline/handlers';
import { useAuthStore } from '../../src/utils/store';

// Use the real settings route, offline indicator and app-shell styles with a
// fresh synthetic account. Authentication and the service worker stay inactive.
useAuthStore.setState({
  isAuthenticated: true,
  isLoading: false,
  localMode: new URLSearchParams(window.location.search).has('localMode'),
});

// eslint-disable-next-line react-refresh/only-export-components -- Standalone test entry point.
function SettingsFixture() {
  const offlineIndicatorRef = useRef<HTMLDivElement>(null);
  return (
    <BrowserRouter>
      <SettingsProvider>
        <div className="App">
          <Navigation />
          <div className="app-offline-indicator" ref={offlineIndicatorRef}>
            <OfflineIndicator handlers={productionSyncHandlers} />
          </div>
          <div className="app-route-content">
            <Routes>
              <Route path="/settings-usability.html" element={<UserSettings offlineIndicatorRef={offlineIndicatorRef} />} />
              <Route path="/library" element={<main>Library fixture destination</main>} />
            </Routes>
          </div>
        </div>
      </SettingsProvider>
    </BrowserRouter>
  );
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <SettingsFixture />
  </StrictMode>,
);
