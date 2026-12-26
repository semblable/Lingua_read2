import { act, renderHook, waitFor } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import { useAudiobookPlayer } from '../hooks/useAudiobookPlayer';
import { bindAccount, invalidateAccount } from '../utils/accountSession';
import { getAudiobookProgress, updateAudiobookProgress } from '../utils/api';

vi.mock('../utils/api', () => ({
  getAudiobookProgress: vi.fn(),
  updateAudiobookProgress: vi.fn(),
  getAudioLessonProgress: vi.fn(),
  updateAudioLessonProgress: vi.fn(),
  logListeningActivity: vi.fn()
}));

test('streams the account track, saves a paused seek and discards buffered media when locked', async () => {
  const context = '11111111-2222-3333-4444-555555555555';
  bindAccount({ accountMode: 'online', isAuthenticated: true, userId: 'owner', sessionContext: context, capabilities: ['audio'] });
  const legacySnapshot = JSON.stringify({ position: 99, trackId: 7 });
  localStorage.setItem('audioPos:book:22', legacySnapshot);
  vi.mocked(getAudiobookProgress).mockResolvedValue(null);
  const audio = document.createElement('audio');
  Object.defineProperty(audio, 'duration', { value: 100 });
  vi.spyOn(audio, 'load').mockImplementation(() => {});
  const pause = vi.spyOn(audio, 'pause').mockImplementation(() => {});
  const play = vi.spyOn(audio, 'play').mockResolvedValue();
  const audioRef = { current: audio };
  const book = { bookId: 22, audiobookTracks: [{ trackId: 7, filePath: 'audiobooks/22/track.mp3' }] };
  const { result } = renderHook(() => useAudiobookPlayer({ type: 'book', book, audioRef }));

  await waitFor(() => expect(result.current.isLoading).toBe(false));
  expect(new URL(audio.src).pathname).toBe('/api/media/audiobooks/22/7');
  expect(new URL(audio.src).searchParams.get('context')).toBe(context);
  expect(audio.currentTime).toBe(0);
  act(() => result.current.seek(37.25));
  expect(updateAudiobookProgress).toHaveBeenLastCalledWith(22,
    { currentAudiobookTrackId: 7, currentAudiobookPosition: 37.25 }, expect.anything());
  expect(localStorage.getItem('audioPos:book:22')).toBe(legacySnapshot);

  act(invalidateAccount);
  expect(pause).toHaveBeenCalled();
  expect(audio.getAttribute('src')).toBeNull();
  act(() => result.current.togglePlayPause());
  expect(play).not.toHaveBeenCalled();
  localStorage.removeItem('audioPos:book:22');
});
