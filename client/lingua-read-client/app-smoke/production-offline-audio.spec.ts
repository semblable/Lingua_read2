import { expect, test, type BrowserContext, type Page } from '@playwright/test';

const password = 'synthetic-learner-password';
const headers = { 'X-Requested-With': 'XMLHttpRequest' };
const title = 'The park after dark';
const transcript = [
  '1\n00:00:00,000 --> 00:00:10,000\nLa primera parada.',
  '2\n00:00:10,000 --> 00:00:25,000\nLa puerta del parque.',
  '3\n00:00:25,000 --> 00:00:42,000\nCaminamos bajo la luna.',
].join('\n\n');

test.use({ viewport: { width: 390, height: 844 } });

function toneWav(seconds: number): Buffer {
  const sampleRate = 8_000;
  const samples = sampleRate * seconds;
  const wav = Buffer.alloc(44 + samples * 2);
  wav.write('RIFF', 0);
  wav.writeUInt32LE(wav.length - 8, 4);
  wav.write('WAVEfmt ', 8);
  wav.writeUInt32LE(16, 16);
  wav.writeUInt16LE(1, 20);
  wav.writeUInt16LE(1, 22);
  wav.writeUInt32LE(sampleRate, 24);
  wav.writeUInt32LE(sampleRate * 2, 28);
  wav.writeUInt16LE(2, 32);
  wav.writeUInt16LE(16, 34);
  wav.write('data', 36);
  wav.writeUInt32LE(samples * 2, 40);
  for (let i = 0; i < samples; i++) wav.writeInt16LE(Math.round(600 * Math.sin(i * 2 * Math.PI * 330 / sampleRate)), 44 + i * 2);
  return wav;
}

async function startFromHomeOffline(context: BrowserContext): Promise<Page> {
  await Promise.all(context.pages().map(page => page.close({ runBeforeUnload: true })));
  await expect.poll(() => context.pages().length).toBe(0);
  await context.setOffline(true);
  const reopened = await context.newPage();
  const navigation = await reopened.goto('/');
  expect(navigation?.fromServiceWorker()).toBe(true);
  await expect(reopened.getByRole('heading', { name: 'Downloads', exact: true })).toBeVisible();
  const menu = reopened.getByRole('button', { name: 'Toggle navigation' });
  await menu.click();
  await expect(reopened.getByRole('navigation').getByRole('link', { name: 'Downloads' })).toBeVisible();
  await menu.click();
  return reopened;
}

test('production audio downloads resume and seek through cold offline launches, then sync', async ({ context, page }) => {
  const auth = await context.request.get('/api/auth/status');
  const { needsSetup } = await auth.json();
  const signedIn = needsSetup
    ? await context.request.post('/api/auth/setup', { headers, data: { password, setupToken: 'synthetic-operator-token' } })
    : await context.request.post('/api/auth/login', { headers, data: { password } });
  expect(signedIn.ok()).toBe(true);

  const languages = await context.request.get('/api/languages');
  const spanish = (await languages.json()).find((language: { name: string }) => language.name === 'Spanish');
  expect(spanish).toBeTruthy();
  const uploaded = await context.request.post('/api/texts/audio', {
    headers,
    multipart: {
      Title: title,
      LanguageId: String(spanish.languageId),
      AudioFile: { name: 'park.wav', mimeType: 'audio/wav', buffer: toneWav(42) },
      SrtFile: { name: 'park.srt', mimeType: 'text/plain', buffer: Buffer.from(transcript) },
    },
  });
  expect(uploaded.status()).toBe(201);
  const { textId } = await uploaded.json();
  const progressPath = `/api/activity/audiolessonprogress/${textId}`;

  const details = await context.request.get(`/api/texts/${textId}`);
  const { audioFilePath } = await details.json();
  const range = await context.request.get(`/${audioFilePath}`, { headers: { Range: 'bytes=100-199' } });
  expect(range.status()).toBe(206);
  expect((await range.body()).length).toBe(100);

  await page.goto(`/texts/${textId}`);
  const control = page.getByTitle('Play/Pause (Space)');
  const streamedAudio = page.locator('audio');
  await expect.poll(() => page.evaluate(() => navigator.serviceWorker.controller?.scriptURL)).toContain('/lingua-read-sw.js');
  await expect.poll(() => streamedAudio.evaluate(audio => (audio as HTMLAudioElement).duration)).toBeCloseTo(42, 0);
  await control.click();
  await expect.poll(() => streamedAudio.evaluate(audio => (audio as HTMLAudioElement).currentTime)).toBeGreaterThan(0.3);
  expect(await streamedAudio.evaluate(audio => (audio as HTMLAudioElement).currentSrc)).toContain('/audio_lessons/');
  await control.click();
  await expect.poll(() => streamedAudio.evaluate(audio => (audio as HTMLAudioElement).paused)).toBe(true);
  await page.getByTitle('+10s').click();
  await control.click();
  await expect.poll(() => streamedAudio.evaluate(audio => (audio as HTMLAudioElement).currentTime)).toBeGreaterThan(10);
  await control.click();
  await page.getByRole('button', { name: 'Download for offline' }).click();
  await expect(page.getByRole('link', { name: 'Available offline' })).toBeVisible();

  let reopened = await startFromHomeOffline(context);
  await reopened.getByRole('link', { name: title, exact: true }).click();
  let local = reopened.locator('audio');
  await expect.poll(() => local.evaluate(audio => (audio as HTMLAudioElement).currentSrc)).toMatch(/^blob:/);
  await expect.poll(() => local.evaluate(audio => (audio as HTMLAudioElement).currentTime)).toBeGreaterThan(9);
  await reopened.getByTitle('Faster').click();
  await expect.poll(() => local.evaluate(audio => (audio as HTMLAudioElement).playbackRate)).toBeCloseTo(1.05, 2);
  await reopened.getByTitle('Play/Pause (Space)').click();
  await expect.poll(() => local.evaluate(audio => (audio as HTMLAudioElement).paused)).toBe(false);
  await reopened.getByTitle('+10s').click();
  await reopened.getByTitle('+10s').click();
  await reopened.getByTitle('Play/Pause (Space)').click();
  await expect.poll(() => local.evaluate(audio => (audio as HTMLAudioElement).paused)).toBe(true);
  await expect(reopened.getByText('Caminamos bajo la luna.', { exact: true })).toHaveAttribute('aria-current', 'true');
  const position = await local.evaluate(audio => (audio as HTMLAudioElement).currentTime);
  expect(position).toBeGreaterThan(28);

  reopened = await startFromHomeOffline(context);
  await reopened.getByRole('link', { name: title, exact: true }).click();
  local = reopened.locator('audio');
  await expect.poll(() => local.evaluate(audio => (audio as HTMLAudioElement).currentTime)).toBeCloseTo(position, 0);
  await context.setOffline(false);
  await expect.poll(async () => {
    const response = await context.request.get(progressPath);
    expect(response.ok()).toBe(true);
    return (await response.json()).currentPosition;
  }).toBeCloseTo(position, 0);

  await reopened.getByRole('button', { name: `Remove download for ${title}` }).click();
  await expect(reopened.getByText(/No downloaded lessons yet/)).toBeVisible();
});
