import { test as base, expect, type Route } from '@playwright/test';
import type { UpdateUserSettingsInput } from '../src/utils/api/settings';
import { languages } from './data';

type SaveResponse = (route: Route, persist: () => Promise<void>) => Promise<void>;

type Controls = {
  writes: UpdateUserSettingsInput[];
  interceptNextSave: (respond: SaveResponse) => void;
};

type Options = { localMode?: boolean };

export const test = base.extend<{ openSettings: (options?: Options) => Promise<Controls> }>({
  openSettings: async ({ context, page, baseURL }, runFixture) => {
    const writes: UpdateUserSettingsInput[] = [];
    const unexpectedRequests: string[] = [];
    const browserErrors: string[] = [];
    let customResponse: SaveResponse | undefined;
    page.on('pageerror', error => browserErrors.push(error.message));

    await runFixture(async ({ localMode = false } = {}) => {
      const settings = { theme: 'light', defaultLanguageId: languages[0].languageId, aiProvider: 'none', autoTranslateWords: true };
      const responses: Record<string, unknown> = {
        '/api/usersettings': settings,
        '/api/languages': languages,
        '/api/usersettings/audio-storage-size': { totalSizeBytes: 130023424, totalSizeMB: 124, totalSizeGB: 0.12, totalFiles: 18 },
        '/api/aiproviders': [],
        '/api/aiproviders/prompt-defaults': {},
      };

      await context.addInitScript(() => localStorage.setItem('theme', 'light'));
      await context.route('**/*', async route => {
        const request = route.request();
        const url = new URL(request.url());
        if (url.origin === baseURL && request.method() === 'GET') {
          if (Object.hasOwn(responses, url.pathname)) {
            await route.fulfill({ json: responses[url.pathname] });
            return;
          }
          if (!url.pathname.startsWith('/api') && ['document', 'script', 'stylesheet', 'font', 'image'].includes(request.resourceType())) {
            await route.continue();
            return;
          }
        }
        if (url.origin === baseURL && request.method() === 'PUT' && url.pathname === '/api/usersettings') {
          const patch = request.postDataJSON() as UpdateUserSettingsInput;
          const keys = Object.keys(patch);
          if (keys.length === 1 && (
            (keys[0] === 'autoTranslateWords' && typeof patch.autoTranslateWords === 'boolean')
            || (keys[0] === 'paragraphSpacing' && patch.paragraphSpacing === 1.6)
            || (keys[0] === 'textFont' && (patch.textFont === 'inter' || patch.textFont === 'default'))
          )) {
            writes.push(patch);
            const persist = () => {
              Object.assign(settings, patch);
              return route.fulfill({ json: settings });
            };
            if (customResponse) {
              const respond = customResponse;
              customResponse = undefined;
              await respond(route, persist);
            } else {
              await persist();
            }
            return;
          }
        }
        unexpectedRequests.push(`${request.method()} ${url.href}`);
        await route.abort('blockedbyclient');
      });
      await page.goto(`/settings-usability.html${localMode ? '?localMode=1' : ''}`);
      await expect(page.getByRole('heading', { level: 1, name: 'Settings', exact: true })).toBeVisible();
      await page.evaluate(() => document.fonts.ready);
      return { writes, interceptNextSave: (respond) => { customResponse = respond; } };
    });

    expect(unexpectedRequests, 'Settings tests may only use the synthetic API').toEqual([]);
    expect(browserErrors, 'Settings must render without browser errors').toEqual([]);
  },
});

export { expect };
