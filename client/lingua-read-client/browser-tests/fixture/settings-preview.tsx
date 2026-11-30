import { useState } from 'react';
import { createRoot } from 'react-dom/client';
import 'bootstrap/dist/css/bootstrap.min.css';
import '../../src/index.css';
import AppearanceSettings, { type SettingsChangeHandler } from '../../src/components/settings/AppearanceSettings';
import { getInitialSettings } from '../../src/contexts/SettingsContext';
import { DEFAULT_READER_APPEARANCE } from '../../src/utils/readerAppearance';
import { applyReaderStatusMarkers, applyTheme } from '../../src/utils/theme';

// Direct-settings import graph: never import the reader or its lazy stylesheet.
applyTheme('light');
applyReaderStatusMarkers(true);

export default function SettingsPreviewFixture() {
  const [settings, setSettings] = useState(() => ({
    ...getInitialSettings(), theme: 'light', readerStatusMarkersEnabled: true,
  }));
  const handleChange: SettingsChangeHandler = event => {
    const target = event.target as HTMLInputElement;
    const value = target.type === 'checkbox' ? target.checked
      : target.type === 'range' || ['lineSpacing', 'paragraphSpacing'].includes(target.name) ? Number(target.value)
      : target.value;
    setSettings(current => ({ ...current, [target.name]: value }));
  };

  return <main className="container py-3"><h1>Appearance</h1>
    <AppearanceSettings settings={settings} handleChange={handleChange}
      setReaderContentWidth={readerContentWidth => setSettings(current => ({ ...current, readerContentWidth }))}
      resetReadingAppearance={() => setSettings(current => ({ ...current, ...DEFAULT_READER_APPEARANCE }))} />
  </main>;
}

createRoot(document.getElementById('root')!).render(<SettingsPreviewFixture />);
