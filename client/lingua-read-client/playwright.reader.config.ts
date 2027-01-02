import { defineConfig } from '@playwright/test';
import browser from './playwright.config';

// Share the isolated fixture server and diagnostics, replacing the Chromium projects.
export default defineConfig({
  ...browser,
  testMatch: '**/reader-redesign.spec.ts',
  grep: /@reader-cross-browser/,
  outputDir: 'test-results/reader',
  reporter: [['list'], ['html', { open: 'never', outputFolder: 'test-results/reader-report' }]],
  projects: [
    { name: 'firefox-1280', use: { browserName: 'firefox', viewport: { width: 1280, height: 900 } } },
    { name: 'webkit-1280', use: { browserName: 'webkit', viewport: { width: 1280, height: 900 } } },
    {
      name: 'webkit-390',
      use: { browserName: 'webkit', viewport: { width: 390, height: 900 }, isMobile: true, hasTouch: true },
    },
  ],
});
