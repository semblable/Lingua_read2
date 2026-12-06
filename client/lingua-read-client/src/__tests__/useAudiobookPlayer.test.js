import { describe, test, expect, vi, beforeEach, afterEach } from 'vitest';
import { act, renderHook, waitFor } from '@testing-library/react';

vi.mock('../utils/api', () => ({
  getAudiobookProgress: vi.fn(),
  updateAudiobookProgress: vi.fn(),
  getAudioLessonProgress: vi.fn(),
  updateAudioLessonProgress: vi.fn(),
  logListeningActivity: vi.fn()
}));

import {
  getAudiobookProgress,
  getAudioLessonProgress,
  updateAudioLessonProgress,
  logListeningActivity
} from '../utils/api';
import { getAudioPlaybackIntent } from '../audio/mediaSrc';
import { useAudiobookPlayer } from '../hooks/useAudiobookPlayer';

const flushEffects = async () => {
  await act(async () => {});
};

const renderRecoveryPlayer = () => {
  const audio = document.createElement('audio');
  Object.defineProperties(audio, {
    HAVE_METADATA: { configurable: true, value: 1 },
    HAVE_FUTURE_DATA: { configurable: true, value: 3 }
  });
  const media = { currentTime: 0, readyState: 0, paused: true, error: null };
  for (const property of Object.keys(media)) {
    Object.defineProperty(audio, property, {
      configurable: true,
      get: () => media[property],
      set: value => { media[property] = value; }
    });
  }
  const emit = (event, changes) => {
    Object.assign(media, changes);
    audio.dispatchEvent(new Event(event));
  };
  audio.load = vi.fn(() => {
    Object.assign(media, { paused: true, error: null, currentTime: 0, readyState: 0 });
  });
  audio.play = vi.fn(async () => { emit('play', { paused: false }); });
  audio.pause = vi.fn(() => { emit('pause', { paused: true }); });
  const audioRef = { current: audio };
  const result = renderHook(() => useAudiobookPlayer({
    type: 'lesson', textId: 42, audioSrc: 'https://example.com/lesson.mp3', audioRef
  }));
  return { ...result, audio, emit };
};

describe('useAudiobookPlayer', () => {
  test('restores the saved position only after the target track loads', async () => {
    let resolveProgress;
    getAudiobookProgress.mockReturnValue(new Promise(resolve => { resolveProgress = resolve; }));
    const audio = document.createElement('audio');
    Object.defineProperty(audio, 'readyState', { configurable: true, value: 1 });
    const audioRef = { current: audio };
    const seeks = [];
    let currentTime = 0;
    Object.defineProperty(audio, 'currentTime', { configurable: true, get: () => currentTime,
      set: value => { currentTime = value; seeks.push([audio.src, value]); } });
    audio.load = vi.fn(() => { currentTime = 0; Object.defineProperty(audio, 'readyState', { configurable: true, value: 0 }); });
    const book = { bookId: 17, audiobookTracks: [
      { trackId: 1, title: '1', filePath: 'https://example.com/one.mp3' },
      { trackId: 2, title: '2', filePath: 'https://example.com/two.mp3' },
    ] };
    const { result } = renderHook(() => useAudiobookPlayer({ type: 'book', book, audioRef }));
    await flushEffects();
    Object.defineProperty(audio, 'readyState', { configurable: true, value: 1 });
    await act(async () => resolveProgress({ currentAudiobookTrackId: 2, currentAudiobookPosition: 330 }));
    expect(result.current.currentTrackIndex).toBe(1);
    expect(seeks).toEqual([]);
    act(() => {
      Object.defineProperty(audio, 'readyState', { configurable: true, value: 1 });
      audio.dispatchEvent(new Event('loadedmetadata'));
    });
    expect(seeks).toEqual([['https://example.com/two.mp3', 330]]);
    expect(audio.currentTime).toBe(330);
  });
  beforeEach(() => {
    window.HTMLMediaElement.prototype.play = vi.fn().mockResolvedValue();
    window.HTMLMediaElement.prototype.pause = vi.fn();
    window.HTMLMediaElement.prototype.load = vi.fn();

    getAudiobookProgress.mockReset().mockResolvedValue(null);
    getAudioLessonProgress.mockReset().mockResolvedValue(null);
    logListeningActivity.mockReset().mockResolvedValue(undefined);
    localStorage.clear();
  });

  afterEach(() => {
    vi.useRealTimers();
    localStorage.clear();
  });

  test('retries a failed stream from the last position on Play even if the element reports playing', async () => {
    const { result, audio, emit } = renderRecoveryPlayer();
    await flushEffects();
    audio.load.mockClear();
    updateAudioLessonProgress.mockClear();
    act(() => result.current.changeRate(0.25));

    act(() => emit('error', { currentTime: 37, readyState: 1, paused: false, error: { code: 4 } }));
    expect(result.current.error).toContain('Press Play to retry');
    expect(audio.load).not.toHaveBeenCalled();

    act(() => result.current.togglePlayPause());
    expect(audio.load).toHaveBeenCalledOnce();
    expect(audio.play).toHaveBeenCalledOnce();
    expect(audio.defaultPlaybackRate).toBeCloseTo(1.25);
    act(() => emit('timeupdate'));
    expect(updateAudioLessonProgress).toHaveBeenLastCalledWith(42, { currentPosition: 37 }, expect.anything());

    act(() => emit('loadedmetadata', { readyState: 1 }));
    expect(audio.currentTime).toBe(37);
    act(() => emit('playing', { readyState: 4 }));
    expect(result.current.error).toBe('');
    expect(result.current.isPlaying).toBe(true);
  });

  test('lets short stalls recover normally and reloads a prolonged stall only once without progress', async () => {
    vi.useFakeTimers();
    const { result, audio, emit } = renderRecoveryPlayer();
    await flushEffects();
    audio.load.mockClear();
    act(() => {
      result.current.togglePlayPause();
      emit('playing', { readyState: 4, currentTime: 20 });
      emit('waiting', { readyState: 2 });
      vi.advanceTimersByTime(1000);
      emit('playing', { readyState: 4 });
      vi.advanceTimersByTime(12000);
    });
    expect(audio.load).not.toHaveBeenCalled();

    act(() => {
      emit('waiting', { readyState: 2 });
      vi.advanceTimersByTime(12000);
    });
    expect(audio.load).toHaveBeenCalledOnce();
    act(() => {
      emit('loadedmetadata', { readyState: 1 });
      emit('waiting', { readyState: 2 });
      vi.advanceTimersByTime(12000);
    });
    expect(audio.load).toHaveBeenCalledOnce();
    expect(audio.currentTime).toBe(20);
    expect(result.current.error).toContain('Press Play to retry');
    expect(result.current.isPlaying).toBe(false);
  });

  test('retries a stream that failed offline when connectivity returns', async () => {
    const online = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false);
    try {
      const { result, audio, emit } = renderRecoveryPlayer();
      await flushEffects();
      audio.load.mockClear();
      act(() => {
        result.current.togglePlayPause();
        emit('playing', { readyState: 4, currentTime: 17 });
        emit('error', { readyState: 1, paused: true, error: { code: 2 } });
      });
      expect(audio.load).not.toHaveBeenCalled();

      online.mockReturnValue(true);
      act(() => window.dispatchEvent(new Event('online')));
      expect(audio.load).toHaveBeenCalledOnce();
      act(() => emit('loadedmetadata', { readyState: 1 }));
      expect(audio.currentTime).toBe(17);
    } finally {
      online.mockRestore();
    }
  });

  test('a user pause during buffering cancels automatic recovery on reconnect', async () => {
    vi.useFakeTimers();
    const { result, audio, emit } = renderRecoveryPlayer();
    await flushEffects();
    audio.load.mockClear();

    act(() => {
      result.current.togglePlayPause();
      emit('waiting', { readyState: 2 });
      result.current.togglePlayPause();
      window.dispatchEvent(new Event('online'));
      vi.advanceTimersByTime(15000);
    });
    expect(audio.load).not.toHaveBeenCalled();
    expect(audio.pause).toHaveBeenCalledOnce();
    expect(getAudioPlaybackIntent(audio)).toBe(false);
  });

  test('reports an explicit seek before its time update, while automatic repeat seeks stay internal', async () => {
    const audio = document.createElement('audio');
    Object.defineProperty(audio, 'duration', { configurable: true, value: 10 });
    Object.defineProperty(audio, 'seeking', { configurable: true, value: false });
    const audioRef = { current: audio };
    const segmentPlaybackRequest = { requestId: 'replay-repeated', startTime: 2.5, endTime: 5, repeatCount: 2, forcePlay: true };
    const onSeek = vi.fn();
    const onTimeUpdate = vi.fn();
    const { result } = renderHook(() => useAudiobookPlayer({ type: 'lesson', textId: 42,
      audioSrc: 'https://example.com/lesson.mp3', audioRef, onSeek, onTimeUpdate, segmentPlaybackRequest }));
    await flushEffects();
    act(() => {
      audio.currentTime = 4.96;
      audio.dispatchEvent(new Event('timeupdate'));
    });
    expect(audio.currentTime).toBe(2.5);
    expect(onSeek).not.toHaveBeenCalled();
    act(() => { result.current.seek(2.25); });
    expect(onSeek).toHaveBeenCalledOnce();
    expect(onTimeUpdate).toHaveBeenCalledWith(2.25);
    expect(onSeek.mock.invocationCallOrder[0]).toBeLessThan(onTimeUpdate.mock.invocationCallOrder[0]);
    act(() => {
      audio.currentTime = 5.1;
      audio.dispatchEvent(new Event('timeupdate'));
    });
    expect(onTimeUpdate).toHaveBeenLastCalledWith(5.1);
  });

  test('derives a single-entry playlist from audioSrc in lesson mode', async () => {
    const { result } = renderHook(() =>
      useAudiobookPlayer({
        type: 'lesson',
        audioSrc: 'https://example.com/lesson.mp3',
        textId: 42
      })
    );
    await waitFor(() => expect(result.current.playlist.length).toBe(1));

    expect(result.current.playlist[0]).toEqual(
      expect.objectContaining({
        trackId: 'lesson-audio',
        url: 'https://example.com/lesson.mp3',
        isLesson: true
      })
    );
    expect(result.current.isBookMode).toBe(false);
  });

  test('derives a sorted playlist from book.audiobookTracks in book mode', async () => {
    const book = {
      bookId: 10,
      languageId: 3,
      audiobookTracks: [
        { trackId: 't-10', title: 'Chapter 10' },
        { trackId: 't-2', title: 'Chapter 2' },
        { trackId: 't-1', title: 'Chapter 1' }
      ]
    };
    const { result } = renderHook(() =>
      useAudiobookPlayer({ type: 'book', book })
    );
    await waitFor(() => expect(result.current.playlist.length).toBe(3));

    expect(result.current.playlist.map((t) => t.trackId)).toEqual(['t-1', 't-2', 't-10']);
    expect(result.current.isBookMode).toBe(true);
  });

  test('calls getAudioLessonProgress in lesson mode and getAudiobookProgress in book mode', async () => {
    renderHook(() =>
      useAudiobookPlayer({
        type: 'lesson',
        audioSrc: 'https://example.com/lesson.mp3',
        textId: 99
      })
    );
    await waitFor(() => expect(getAudioLessonProgress).toHaveBeenCalledWith(99));
    expect(getAudiobookProgress).not.toHaveBeenCalled();

    getAudioLessonProgress.mockClear();
    getAudiobookProgress.mockClear();

    renderHook(() =>
      useAudiobookPlayer({
        type: 'book',
        book: { bookId: 555, audiobookTracks: [{ trackId: 't-1' }] }
      })
    );
    await waitFor(() => expect(getAudiobookProgress).toHaveBeenCalledWith(555));
    expect(getAudioLessonProgress).not.toHaveBeenCalled();
  });

  test('initialises volume from localStorage when set', () => {
    localStorage.setItem('audioVolume', '0.42');
    const { result } = renderHook(() =>
      useAudiobookPlayer({
        type: 'lesson',
        audioSrc: 'https://example.com/lesson.mp3',
        textId: 1
      })
    );
    expect(result.current.volume).toBeCloseTo(0.42);
  });

  test('handleVolumeChange persists the new volume and updates state', async () => {
    const { result } = renderHook(() =>
      useAudiobookPlayer({
        type: 'lesson',
        audioSrc: 'https://example.com/lesson.mp3',
        textId: 1
      })
    );
    await flushEffects();

    act(() => {
      result.current.handleVolumeChange({ target: { value: '0.55' } });
    });

    expect(result.current.volume).toBeCloseTo(0.55);
    expect(localStorage.getItem('audioVolume')).toBe('0.55');
  });

  test('changeRate adjusts playbackRate by the requested diff and clamps to allowed range', async () => {
    const { result } = renderHook(() =>
      useAudiobookPlayer({
        type: 'lesson',
        audioSrc: 'https://example.com/lesson.mp3',
        textId: 1
      })
    );
    await flushEffects();

    expect(result.current.playbackRate).toBe(1);

    act(() => {
      result.current.changeRate(0.25);
    });
    expect(result.current.playbackRate).toBeCloseTo(1.25);

    // Drive rate back to 1 then well below 0.5 to verify the lower clamp.
    act(() => {
      result.current.changeRate(-0.25);
    });
    expect(result.current.playbackRate).toBeCloseTo(1);
    act(() => {
      result.current.changeRate(-2);
    });
    expect(result.current.playbackRate).toBeGreaterThanOrEqual(0.25);
  });

  test('accepts an external audioRef and exposes it as the returned audioRef', async () => {
    const externalRef = { current: null };
    const { result } = renderHook(() =>
      useAudiobookPlayer({
        type: 'lesson',
        audioSrc: 'https://example.com/lesson.mp3',
        textId: 1,
        audioRef: externalRef
      })
    );
    await flushEffects();

    expect(result.current.audioRef).toBe(externalRef);
  });

  test('logs no listening activity on unmount when nothing was played', async () => {
    const { unmount } = renderHook(() =>
      useAudiobookPlayer({
        type: 'lesson',
        audioSrc: 'https://example.com/lesson.mp3',
        textId: 1,
        languageId: 7
      })
    );
    await flushEffects();
    unmount();
    await flushEffects();

    expect(logListeningActivity).not.toHaveBeenCalled();
  });

  test('contentKey derivation switches APIs when textId or audioSrc changes (lesson)', async () => {
    const { rerender } = renderHook(
      ({ textId, audioSrc }) =>
        useAudiobookPlayer({ type: 'lesson', audioSrc, textId, languageId: 7 }),
      { initialProps: { textId: 1, audioSrc: 'https://example.com/a.mp3' } }
    );
    await waitFor(() => expect(getAudioLessonProgress).toHaveBeenCalledWith(1));

    getAudioLessonProgress.mockClear();

    rerender({ textId: 2, audioSrc: 'https://example.com/b.mp3' });
    await waitFor(() => expect(getAudioLessonProgress).toHaveBeenCalledWith(2));
  });

  test('pausing while audio.paused is true and isPlaying is true clears playing state and allows resuming', async () => {
    const { result, audio, emit } = renderRecoveryPlayer();
    await flushEffects();
    audio.pause = vi.fn(() => {
      if (!audio.paused) emit('pause', { paused: true });
    });

    act(() => emit('error', { currentTime: 25, readyState: 1, paused: false, error: { code: 4 } }));
    expect(result.current.isPlaying).toBe(false);

    audio.play = vi.fn(async () => {});
    act(() => result.current.togglePlayPause());
    expect(audio.paused).toBe(true);
    expect(result.current.isPlaying).toBe(true);

    act(() => result.current.togglePlayPause());
    expect(result.current.isPlaying).toBe(false);
    expect(result.current.isBuffering).toBe(false);
    expect(getAudioPlaybackIntent(audio)).toBe(false);

    audio.play = vi.fn(async () => { emit('play', { paused: false }); });
    act(() => result.current.togglePlayPause());
    expect(audio.play).toHaveBeenCalledOnce();
    expect(result.current.isPlaying).toBe(true);
  });

  test('online recovery retries once after an online recovery failure and does not loop on repeated online events', async () => {
    const online = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(true);
    try {
      const { audio, emit, result } = renderRecoveryPlayer();
      await flushEffects();
      audio.load.mockClear();

      act(() => {
        result.current.togglePlayPause();
        emit('playing', { readyState: 4, currentTime: 17 });
        emit('error', { readyState: 1, paused: true, error: { code: 2 } });
      });
      expect(audio.load).toHaveBeenCalledTimes(1);

      act(() => {
        emit('error', { readyState: 1, paused: true, error: { code: 2 } });
      });
      expect(result.current.error).toContain('Press Play to retry');

      act(() => window.dispatchEvent(new Event('online')));
      expect(audio.load).toHaveBeenCalledTimes(2);

      act(() => {
        emit('error', { readyState: 1, paused: true, error: { code: 2 } });
      });
      expect(result.current.error).toContain('Press Play to retry');

      act(() => window.dispatchEvent(new Event('online')));
      expect(audio.load).toHaveBeenCalledTimes(2);
    } finally {
      online.mockRestore();
    }
  });

  test('seeking backward after a recovery re-enables automatic recovery', async () => {
    const { result, audio, emit } = renderRecoveryPlayer();
    Object.defineProperty(audio, 'duration', { configurable: true, value: 100 });
    Object.defineProperty(audio, 'seeking', { configurable: true, value: false });
    await flushEffects();
    audio.load.mockClear();

    act(() => {
      result.current.togglePlayPause();
      emit('playing', { readyState: 4, currentTime: 50 });
      emit('error', { currentTime: 50, readyState: 1, paused: false, error: { code: 4 } });
    });
    expect(audio.load).toHaveBeenCalledTimes(1);

    act(() => {
      emit('loadedmetadata', { readyState: 1 });
      emit('playing', { readyState: 4 });
      result.current.seek(10);
    });

    act(() => {
      emit('error', { currentTime: 10, readyState: 1, paused: false, error: { code: 4 } });
    });
    expect(audio.load).toHaveBeenCalledTimes(2);
  });
});
