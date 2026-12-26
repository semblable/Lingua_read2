import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { chromium, expect, test } from '@playwright/test';

const profile = 'Offline study fixture';
const passphrase = 'synthetic offline study passphrase';
const title = 'La plaza';
const studyWord = 'reloj';
const audioTitle = 'The moonlit lesson';
const translation = 'a synthetic definition';
const protocol = { 'X-LinguaRead-Protocol': '1' };

function silentWav(seconds: number): Buffer {
  const sampleRate = 8_000;
  const audio = Buffer.alloc(44 + 2 * sampleRate * seconds);
  audio.write('RIFF', 0);
  audio.writeUInt32LE(audio.length - 8, 4);
  audio.write('WAVEfmt ', 8);
  audio.writeUInt32LE(16, 16);
  audio.writeUInt16LE(1, 20);
  audio.writeUInt16LE(1, 22);
  audio.writeUInt32LE(sampleRate, 24);
  audio.writeUInt32LE(2 * sampleRate, 28);
  audio.writeUInt16LE(2, 32);
  audio.writeUInt16LE(16, 34);
  audio.write('data', 36);
  audio.writeUInt32LE(audio.length - 44, 40);
  return audio;
}

test('a shared-local profile reopens its EPUB, reviews and audio after a cold offline browser restart', async ({ baseURL, locale, timezoneId, viewport, reducedMotion }) => {
  const directory = await mkdtemp(join(tmpdir(), 'linguaread-offline-'));
  const launch = () => chromium.launchPersistentContext(directory, { baseURL, locale, timezoneId, viewport, reducedMotion });
  let context = await launch();
  try {
    const page = context.pages()[0];
    await page.goto('/');
    await page.getByRole('button', { name: 'Create profile' }).click();
    await page.getByLabel('Profile name').fill(profile);
    await page.getByRole('button', { name: 'Create profile' }).click();
    await expect(page.getByRole('button', { name: profile, exact: true })).toBeVisible();
    const status = await (await context.request.get('/api/auth/status', { headers: protocol })).json();
    const headers = { ...protocol, 'X-LinguaRead-Context': status.sessionContext, 'X-Requested-With': 'XMLHttpRequest' };

    await expect.poll(() => page.evaluate(async () => (await navigator.serviceWorker.getRegistration())?.active?.scriptURL)).toContain('/lingua-read-sw.js');
    await page.goto('/settings');
    await page.getByLabel('Offline passphrase', { exact: true }).fill(passphrase);
    await page.getByLabel('Confirm offline passphrase', { exact: true }).fill(passphrase);
    await page.getByRole('button', { name: 'Enable offline study' }).click();
    await expect(page.getByText('Offline study is unlocked.', { exact: false })).toBeVisible();
    await expect.poll(() => page.evaluate(() => navigator.serviceWorker.controller?.scriptURL)).toContain('/lingua-read-sw.js');

    await page.getByRole('button', { name: 'Add', exact: true }).click();
    await page.getByRole('link', { name: 'Add Book', exact: true }).click();
    await page.getByLabel('Book Title', { exact: true }).fill(title);
    await page.getByLabel('Language', { exact: true }).selectOption({ label: 'Spanish' });
    const language = await page.getByLabel('Language', { exact: true }).inputValue();
    await page.getByRole('tab', { name: 'Upload File (.txt, .epub)' }).click();
    await page.getByLabel('Select Book File').setInputFiles('app-smoke/plaza.epub');
    const uploaded = page.waitForResponse(response => response.url().endsWith('/api/books/upload'));
    await page.getByRole('button', { name: 'Create Book from File' }).click();
    expect((await uploaded).status()).toBe(201);
    await page.getByRole('button', { name: 'Start Reading' }).click();
    await page.waitForURL(/\/texts\/\d+$/);
    const chapterPath = new URL(page.url()).pathname;
    const illustration = (target: typeof page) => target.getByRole('img', { name: title, exact: true });
    const imageWidth = (target: typeof page) => illustration(target).evaluate(img => (img as HTMLImageElement).naturalWidth);
    await expect(illustration(page)).toHaveAttribute('src', /^blob:/);
    await expect.poll(() => imageWidth(page)).toBeGreaterThan(0);
    await page.locator('.clickable-word').filter({ hasText: new RegExp(`^${studyWord}$`) }).first().click();
    await page.getByRole('textbox', { name: 'Translation', exact: true }).fill(translation);
    const saved = page.waitForResponse(r => /\/api\/words\/\d+$/.test(r.url()) && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Learning (2)', exact: true }).click();
    expect((await saved).status()).toBe(204);

    const uploadAudio = await context.request.post('/api/texts/audio', {
      headers,
      multipart: {
        Title: audioTitle, LanguageId: language,
        AudioFile: { name: 'lesson.wav', mimeType: 'audio/wav', buffer: silentWav(32) },
        SrtFile: { name: 'lesson.srt', mimeType: 'text/plain', buffer: Buffer.from('1\n00:00:00,000 --> 00:00:15,000\nLa primera parada.\n\n2\n00:00:15,000 --> 00:00:31,000\nMiramos la luna.') },
      },
    });
    expect(uploadAudio.status()).toBe(201);
    const { textId } = await uploadAudio.json();
    const paths = { audio: `/texts/${textId}`, reviews: `/srs?languageId=${language}` };
    // Use in-document navigation so the verified unlock stays in memory.
    await page.evaluate(path => history.pushState(null, '', path), paths.audio);
    await page.evaluate(() => window.dispatchEvent(new PopStateEvent('popstate')));
    await page.getByRole('button', { name: 'Download for offline' }).click();
    await expect(page.getByRole('link', { name: 'Available offline' })).toBeVisible();

    await page.evaluate(path => history.pushState(null, '', path), paths.reviews);
    await page.evaluate(() => window.dispatchEvent(new PopStateEvent('popstate')));
    await page.getByRole('button', { name: 'Start Review' }).click();
    await expect(page.getByTestId('translation-review-card')).toContainText(studyWord);

    // Restart Chromium with the same profile and open the shell without a network.
    await context.close();
    context = await launch();
    await context.clearCookies();
    await context.setOffline(true);
    let offline = context.pages()[0];
    expect((await offline.goto('/downloads'))?.fromServiceWorker()).toBe(true);
    await expect(offline.getByRole('heading', { name: 'Unlock offline study' })).toBeVisible();
    await offline.getByLabel('Offline passphrase').fill(passphrase);
    await offline.getByRole('button', { name: 'Open offline study' }).click();
    await offline.locator(`a[href="${chapterPath}"]`).click();
    await expect(offline.locator('.clickable-word').filter({ hasText: new RegExp(`^${studyWord}$`) }).first()).toBeVisible();
    await expect(illustration(offline)).toHaveAttribute('src', /^blob:/);
    await expect.poll(() => imageWidth(offline)).toBeGreaterThan(0);
    await offline.getByRole('navigation', { name: 'Offline study' }).getByRole('link', { name: 'Downloads' }).click();
    await offline.getByRole('link', { name: audioTitle, exact: true }).click();
    const media = offline.locator('audio');
    await expect.poll(() => media.evaluate(audio => (audio as HTMLAudioElement).currentSrc)).toMatch(/^blob:/);
    await expect.poll(() => media.evaluate(audio => (audio as HTMLAudioElement).duration)).toBeCloseTo(32, 0);
    await offline.getByTitle('Play/Pause (Space)').click();
    await expect.poll(() => media.evaluate(audio => (audio as HTMLAudioElement).paused)).toBe(false);
    await offline.getByTitle('+10s').click();
    await offline.getByTitle('+10s').click();
    await offline.getByTitle('Play/Pause (Space)').click();
    await expect(offline.getByText('Miramos la luna.', { exact: true })).toHaveAttribute('aria-current', 'true');
    await expect(offline.getByRole('button', { name: /Offline.*queued/ })).toBeVisible();

    await offline.getByRole('link', { name: 'Reviews', exact: true }).click();
    await offline.getByRole('combobox', { name: 'Language', exact: true }).selectOption(language);
    await offline.getByRole('button', { name: 'Start Review' }).click();
    const card = offline.getByTestId('translation-review-card');
    await card.click();
    await expect(card).toContainText(translation);
    await offline.getByRole('button', { name: /^Good/ }).click();
    await expect(offline.getByRole('heading', { name: 'Session Complete', exact: true })).toBeVisible();
    await offline.getByRole('button', { name: 'Lock', exact: true }).click();
    await expect(offline.getByRole('heading', { name: 'Offline study locked' })).toBeVisible();
    await expect(card).toHaveCount(0);

    await context.close();
    context = await launch();
    await context.setOffline(true);
    offline = context.pages()[0];
    expect((await offline.goto(`/downloads/${textId}`))?.fromServiceWorker()).toBe(true);
    await offline.getByLabel('Offline passphrase').fill(passphrase);
    await offline.getByRole('button', { name: 'Open offline study' }).click();
    await expect.poll(() => offline.locator('audio').evaluate(audio => (audio as HTMLAudioElement).currentTime)).toBeGreaterThan(19);

    await context.setOffline(false);
    await offline.goto('/');
    await expect(offline.getByRole('heading', { name: 'Choose a profile' })).toBeVisible();
    await offline.getByRole('button', { name: new RegExp(profile) }).click();
    await expect(offline.getByRole('button', { name: profile, exact: true })).toBeVisible();
    await offline.goto('/settings');
    const verified = await (await context.request.get('/api/auth/status', { headers: protocol })).json();
    expect(verified.userId).toBe(status.userId);
    expect(verified.sessionContext).not.toBe(status.sessionContext);
    const review = offline.waitForResponse(response => new URL(response.url()).pathname === '/api/srs/review' && response.request().method() === 'POST');
    await offline.getByLabel('Offline passphrase').fill(passphrase);
    await offline.getByRole('button', { name: 'Unlock offline study' }).click();
    expect((await review).ok()).toBe(true);
    await expect.poll(async () => {
      const response = await context.request.get(`/api/activity/audiolessonprogress/${textId}`, {
        headers: { ...protocol, 'X-LinguaRead-Context': verified.sessionContext },
      });
      expect(response.ok()).toBe(true);
      return (await response.json()).currentPosition;
    }).toBeGreaterThan(19);
  } finally {
    await context.close();
    await rm(directory, { recursive: true, force: true });
  }
});
