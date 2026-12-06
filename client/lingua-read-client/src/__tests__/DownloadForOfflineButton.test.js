import React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import DownloadForOfflineButton from '../components/offline/DownloadForOfflineButton';
import { getDownloadedLesson, saveDownloadedLesson } from '../utils/offline/audioLessons';
import { getAudioLessonProgress } from '../utils/api/audiobook';

vi.mock('../utils/store', () => ({
  normalizeAuthUserId: id => id,
  useAuthStore: select => select({ user: { id: 'account-a' }, offlineAccess: false }),
  verifySyncSession: async () => true,
}));
vi.mock('../utils/offline/audioLessons', () => ({
  getDownloadedLesson: vi.fn(),
  saveDownloadedLesson: vi.fn(),
}));
vi.mock('../utils/api/audiobook', () => ({ getAudioLessonProgress: vi.fn() }));

const lesson = {
  textId: 7,
  title: 'The park',
  languageName: 'Spanish',
  transcript: [{ id: 1, startTime: 0, endTime: 2, text: 'Hola.' }],
};

const mount = () => render(
  <MemoryRouter>
    <DownloadForOfflineButton lesson={lesson} hasTranscript audioSrc="/audio_lessons/7.wav" />
  </MemoryRouter>
);

const response = (status = 200, length = 4) => new Response(new Uint8Array([0, 1, 2, 3]), {
  status,
  headers: { 'Content-Type': 'audio/wav', 'Content-Length': String(length) },
});

beforeEach(() => {
  getDownloadedLesson.mockResolvedValue(undefined);
  saveDownloadedLesson.mockResolvedValue(7);
  getAudioLessonProgress.mockResolvedValue({ currentPosition: 12, updatedAt: '2026-04-04T00:00:00Z' });
  vi.stubGlobal('fetch', vi.fn(async () => response()));
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.resetAllMocks();
});

test('saves the complete file with account, details, transcript, and initial progress', async () => {
  mount();
  fireEvent.click(screen.getByRole('button', { name: 'Download for offline' }));
  expect(await screen.findByRole('link', { name: 'Available offline' })).toHaveAttribute('href', '/downloads/7');
  expect(saveDownloadedLesson).toHaveBeenCalledWith(expect.objectContaining({
    ...lesson, owner: 'account-a', audio: expect.objectContaining({ size: 4, type: 'audio/wav' }),
    initialProgress: { position: 12, timestamp: Date.parse('2026-04-04T00:00:00Z') },
  }), expect.any(AbortSignal));
});

test.each([[206, 4], [200, 8]])('does not save partial audio (HTTP %s, expected %s bytes)', async (status, length) => {
  fetch.mockResolvedValue(response(status, length));
  mount();
  fireEvent.click(screen.getByRole('button', { name: 'Download for offline' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('Could not save this lesson');
  expect(saveDownloadedLesson).not.toHaveBeenCalled();
});

test('cancel aborts a pending transfer and leaves the lesson available to retry', async () => {
  fetch.mockImplementation((_url, { signal }) => new Promise((_resolve, reject) => {
    signal.addEventListener('abort', () => reject(signal.reason));
  }));
  mount();
  fireEvent.click(screen.getByRole('button', { name: 'Download for offline' }));
  await waitFor(() => expect(fetch).toHaveBeenCalled());
  fireEvent.click(screen.getByRole('button', { name: 'Cancel download' }));
  expect(await screen.findByRole('button', { name: 'Download for offline' })).toBeEnabled();
  expect(saveDownloadedLesson).not.toHaveBeenCalled();
});

test('reports quota errors and never marks the lesson ready', async () => {
  saveDownloadedLesson.mockRejectedValue(new DOMException('Quota exceeded', 'QuotaExceededError'));
  mount();
  fireEvent.click(screen.getByRole('button', { name: 'Download for offline' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('not enough space');
  expect(screen.queryByRole('link', { name: 'Available offline' })).not.toBeInTheDocument();
});

test('accepts uppercase Content-Type: AUDIO/MPEG', async () => {
  fetch.mockResolvedValue(new Response(new Uint8Array([0, 1, 2, 3]), {
    status: 200,
    headers: { 'Content-Type': 'AUDIO/MPEG', 'Content-Length': '4' },
  }));
  mount();
  fireEvent.click(screen.getByRole('button', { name: 'Download for offline' }));
  expect(await screen.findByRole('link', { name: 'Available offline' })).toHaveAttribute('href', '/downloads/7');
  expect(saveDownloadedLesson).toHaveBeenCalledTimes(1);
});

test('resets ready state when textId changes', async () => {
  getDownloadedLesson.mockImplementation(async (_owner, id) => (
    id === 7 ? { ...lesson, owner: 'account-a', audio: new Blob(['x']), savedAt: 1 } : undefined
  ));
  const { rerender } = render(
    <MemoryRouter>
      <DownloadForOfflineButton lesson={lesson} hasTranscript audioSrc="/audio_lessons/7.wav" />
    </MemoryRouter>
  );
  expect(await screen.findByRole('link', { name: 'Available offline' })).toHaveAttribute('href', '/downloads/7');

  rerender(
    <MemoryRouter>
      <DownloadForOfflineButton lesson={{ ...lesson, textId: 8 }} hasTranscript audioSrc="/audio_lessons/8.wav" />
    </MemoryRouter>
  );
  expect(await screen.findByRole('button', { name: 'Download for offline' })).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'Available offline' })).not.toBeInTheDocument();
});
