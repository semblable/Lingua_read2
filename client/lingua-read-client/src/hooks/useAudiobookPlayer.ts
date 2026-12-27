import { safeLocalStorageSetItem } from '../utils/storage';
import { accountAbortSignal, isMultiUser, privateStorage } from '../utils/accountSession';
import { isInteractiveKeyboardTarget } from '../utils/keyboard';
import { normalizeAuthUserId, useAuthStore } from '../utils/store';
import type { DownloadedLesson } from '../utils/offline/audioLessons';
import { registerOfflineVaultFlush } from '../utils/offline/accountOffline';
import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  accountAudioSrc,
  createEmptySourceSwap,
  getAudioPlaybackIntent,
  getTrackDisplayName,
  isAbortLikeError,
  normalizeMediaSrc,
  isSourceSwapAbort,
  setAudioPlaybackIntent
} from '../audio/mediaSrc';
import {
  isStaleSegmentRequest,
  type SegmentPlaybackRequest
} from '../audio/segmentPlayback';
import { useAudiobookListeningActivity } from './audio/useAudiobookListeningActivity';
import { useAudiobookProgress, type LatestPlaybackStateSnapshot } from './audio/useAudiobookProgress';
import { useAudiobookSegmentPlayback } from './audio/useAudiobookSegmentPlayback';

// --- Public types ----------------------------------------------------------

export type AudiobookTrackLike = {
  trackId?: number | string;
  title?: string | null;
  url?: string | null;
  filePath?: string | null;
  isLesson?: boolean;
  trackNumber?: number;
  duration?: number | null;
};

export type AudiobookBookLike = {
  bookId?: number | string | null;
  languageId?: number | string | null;
  audiobookTracks?: AudiobookTrackLike[] | null;
};

export type AudioElementRef =
  | React.RefObject<HTMLAudioElement>
  | React.MutableRefObject<HTMLAudioElement | null>;

export type UseAudiobookPlayerArgs = {
  type?: 'book' | 'lesson';
  book?: AudiobookBookLike | null;
  audioSrc?: string | null;
  downloadedLesson?: Pick<DownloadedLesson, 'owner' | 'initialProgress'>;
  textId?: number | string | null;
  sourceRevision?: string;
  languageId?: number | string | null;
  audioRef?: AudioElementRef;
  onTimeUpdate?: (newTime: number) => void;
  onSeek?: () => void;
  onPlaybackStateChange?: (isPlaying: boolean) => void;
  segmentPlaybackRequest?: SegmentPlaybackRequest | null;
  autoAdvanceTracks?: boolean;
};

export type UseAudiobookPlayerResult = {
  audioRef: AudioElementRef;
  progressBarRef: React.MutableRefObject<HTMLDivElement | null>;
  isPlaying: boolean;
  isLoading: boolean;
  isBuffering: boolean;
  isBookMode: boolean;
  currentTime: number;
  duration: number;
  error: string;
  playbackRate: number;
  volume: number;
  playlist: AudiobookTrackLike[];
  currentTrackIndex: number;
  currentTrack: AudiobookTrackLike | undefined;
  currentTrackDisplayName: string;
  togglePlayPause: () => void;
  seek: (time: number) => void;
  goToNextTrack: () => void;
  goToPrevTrack: () => void;
  changeRate: (diff: number) => void;
  handleVolumeChange: (e: React.ChangeEvent<HTMLInputElement>) => void;
};

const AUDIO_STALL_TIMEOUT_MS = 12000;

// --- Hook -------------------------------------------------------------------
//
// HOOK ORDER MATTERS. The three sub-hooks are called in a fixed order:
//   1. useAudiobookListeningActivity (G3) — self-contained, owns tracker refs
//   2. useAudiobookProgress (G1)         — owns content-key tracking refs
//   3. useAudiobookSegmentPlayback (G2)  — needs G1.userPositionIntentContentKeyRef
// Reordering would break ref ownership and effect-ordering invariants — e.g.
// G1's progress-load effect must run before G4's audio-event-listener effect
// so initialSeekRef is populated by the time `loadedmetadata` fires.
//
// All state setters and the audio element live in this orchestrator. The
// sub-hooks own no React state — only refs and effects. This keeps render-
// batch shape identical to the pre-split implementation.

export const useAudiobookPlayer = ({
  type = 'book',
  book,
  audioSrc,
  downloadedLesson,
  textId,
  sourceRevision,
  languageId,
  audioRef: externalAudioRef,
  onTimeUpdate,
  onSeek,
  onPlaybackStateChange,
  segmentPlaybackRequest,
  autoAdvanceTracks
}: UseAudiobookPlayerArgs): UseAudiobookPlayerResult => {
  // --- Orchestrator refs ---
  const internalAudioRef = useRef<HTMLAudioElement | null>(null);
  const audioRef: AudioElementRef = externalAudioRef ?? internalAudioRef;
  const onTimeUpdateRef = useRef(onTimeUpdate);
  const onSeekRef = useRef(onSeek);
  const onPlaybackStateChangeRef = useRef(onPlaybackStateChange);
  const progressBarRef = useRef<HTMLDivElement | null>(null);
  const sourceSwapRef = useRef(createEmptySourceSwap());
  const lifecycleSaveRef = useRef(false);
  const latestAudioElementRef = useRef<HTMLAudioElement | null>(null);
  const latestPlaybackStateRef = useRef<LatestPlaybackStateSnapshot>({
    isBookMode: type === 'book',
    bookId: book?.bookId ?? null,
    textId: textId ?? null,
    currentTrackIndex: 0,
    playlist: [] as AudiobookTrackLike[],
    isInitialized: false,
    isPlaying: false
  });
  const wasPlayingRef = useRef(false);
  const listeningSuspendedRef = useRef(false);
  const autoAdvanceRef = useRef(autoAdvanceTracks ?? true);
  const pendingAutoAdvanceRef = useRef(false);
  const needsReloadRef = useRef(false);
  const lastRecoveryRef = useRef<{ position: number; fromOnline: boolean } | null>(null);
  const stallTimerRef = useRef<number | undefined>(undefined);
  const clearStallTimer = useCallback(() => {
    window.clearTimeout(stallTimerRef.current);
    stallTimerRef.current = undefined;
  }, []);
  const playRequestRef = useRef(0);
  const playerLockedRef = useRef(false);

  useEffect(() => {
    autoAdvanceRef.current = autoAdvanceTracks ?? true;
  }, [autoAdvanceTracks]);

  useEffect(() => {
    onTimeUpdateRef.current = onTimeUpdate;
  }, [onTimeUpdate]);

  useEffect(() => {
    onSeekRef.current = onSeek;
  }, [onSeek]);

  useEffect(() => {
    onPlaybackStateChangeRef.current = onPlaybackStateChange;
  }, [onPlaybackStateChange]);

  useEffect(() => {
    if (audioRef.current) {
      latestAudioElementRef.current = audioRef.current;
    }
  });

  // --- Derivations ---
  const isBookMode = type === 'book';
  const owner = useAuthStore(state => normalizeAuthUserId(state.user?.id));
  const effectiveLanguageId = languageId ?? book?.languageId ?? null;
  const contentKey = useMemo(() => {
    if (isBookMode) {
      return `book:${book?.bookId || 'none'}`;
    }
    return `lesson:${textId || 'none'}:${audioSrc || 'none'}`;
  }, [audioSrc, book?.bookId, isBookMode, textId]);

  const lessonOwner = downloadedLesson?.owner ?? owner;
  const lessonPositionPrefix = lessonOwner ? `audioPos:lesson:${encodeURIComponent(lessonOwner)}` : 'audioPos:lesson';
  const positionStorageKey = isMultiUser() ? null : isBookMode
    ? (book?.bookId ? `audioPos:book:${book.bookId}` : null)
    : (textId ? `${lessonPositionPrefix}:${textId}` : null);

  // --- State ---
  const [isPlaying, setIsPlaying] = useState(false);
  const [currentTime, setCurrentTime] = useState(0);
  const [duration, setDuration] = useState(0);
  const [error, setError] = useState('');
  const [isLoading, setIsLoading] = useState(true);
  const [isBuffering, setIsBuffering] = useState(false);
  const [playbackRate, setPlaybackRate] = useState(1.0);
  const [volume, setVolume] = useState(() => {
    const saved = privateStorage.getItem('audioVolume');
    return saved ? parseFloat(saved) : 1.0;
  });

  const isPlayingRef = useRef(isPlaying);
  useEffect(() => {
    isPlayingRef.current = isPlaying;
  }, [isPlaying]);

  const [playlist, setPlaylist] = useState<AudiobookTrackLike[]>([]);
  const [currentTrackIndex, setCurrentTrackIndex] = useState(0);
  const [isInitialized, setIsInitialized] = useState(false);

  useEffect(() => {
    latestPlaybackStateRef.current = {
      isBookMode,
      bookId: book?.bookId ?? null,
      textId: textId ?? null,
      currentTrackIndex,
      playlist,
      isInitialized,
      isPlaying
    };
  }, [book?.bookId, currentTrackIndex, isBookMode, isInitialized, isPlaying, playlist, textId]);

  // --- G3: Listening activity ---
  const {
    listeningTrackerRef,
    flushListeningActivity,
    flushListeningActivityRef
  } = useAudiobookListeningActivity({
    effectiveLanguageId,
    isPlayingRef,
    lifecycleSaveRef,
    audioRef,
    textId: isBookMode ? null : textId,
    sourceRevision
  });

  // Stop accrual at a playback boundary (seek, buffering, source swap): credit
  // the time played so far, then wait for `playing`/`seeked` evidence to resume.
  const suspendListening = useCallback(() => {
    const tracker = listeningTrackerRef.current;
    listeningSuspendedRef.current = true;
    tracker.markStalling();
    flushListeningActivityRef.current?.(false);
    tracker.clearCheckpoint();
    tracker.stopPlayback();
  }, [flushListeningActivityRef, listeningTrackerRef]);

  // --- Source tracks + playlist sync ---
  const sourceTracks = useMemo<AudiobookTrackLike[]>(() => {
    if (isBookMode && book?.audiobookTracks) {
      return [...book.audiobookTracks].sort((a, b) => {
        const nameA = a.title || a.filePath || '';
        const nameB = b.title || b.filePath || '';
        return nameA.localeCompare(nameB, undefined, { numeric: true, sensitivity: 'base' });
      });
    }
    if (!isBookMode && audioSrc) {
      return [{
        trackId: 'lesson-audio',
        title: 'Lesson Audio',
        url: audioSrc,
        isLesson: true
      }];
    }
    return [];
  }, [isBookMode, book, audioSrc]);

  useEffect(() => {
    const newTracks = sourceTracks;
    setPlaylist(prev => {
      const tracksChanged =
        prev.length !== newTracks.length ||
        prev.some((track, index) => (
          track.trackId !== newTracks[index]?.trackId ||
          track.url !== newTracks[index]?.url ||
          track.filePath !== newTracks[index]?.filePath
        ));

      if (!tracksChanged) {
        return prev;
      }

      if (isBookMode) {
        setIsInitialized(false);
      }

      return newTracks;
    });
  }, [isBookMode, sourceTracks]);

  // --- Stable callbacks needed by G2 + audio event handlers ---
  const logPlaybackInterruption = useCallback((context: string, errorLike: unknown) => {
    if (isAbortLikeError(errorLike)) {
      console.debug(`[AudioPlayer] Ignoring interrupted playback during ${context}.`, errorLike);
      return;
    }
    console.warn(context, errorLike);
  }, []);

  const requestAudioPlay = useCallback((context: string, options: {
    forceIntent?: boolean;
    onFailure?: () => void;
  } = {}) => {
    const audio = audioRef.current;
    if (!audio || playerLockedRef.current || accountAbortSignal()?.aborted) return;

    if (options.forceIntent) {
      setAudioPlaybackIntent(audio, true);
    }

    if (!getAudioPlaybackIntent(audio)) {
      console.debug(`[AudioPlayer] Skipping play for ${context} because playback is paused by intent.`);
      return;
    }

    const requestId = ++playRequestRef.current;
    audio.play().catch((e: unknown) => {
      logPlaybackInterruption(context, e);
      if (requestId === playRequestRef.current && !isAbortLikeError(e)) options.onFailure?.();
    });
  }, [audioRef, logPlaybackInterruption]);

  // --- G1: Progress persistence + cross-device sync ---
  const {
    saveProgress,
    saveProgressRef,
    queueInitialSeek,
    applyInitialSeekIfReady,
    restoredContentKeyRef,
    playbackStartedContentKeyRef,
    userPositionIntentContentKeyRef,
    initialSeekRef,
    lastServerUpdateRef,
    justStartedPlayingRef
  } = useAudiobookProgress({
    downloadedLesson,
    isBookMode,
    book,
    textId,
    contentKey,
    positionStorageKey,
    sourceTracks,
    audioRef,
    latestAudioElementRef,
    latestPlaybackStateRef,
    lifecycleSaveRef,
    isPlaying,
    isInitialized,
    currentTrackIndex,
    flushListeningActivityRef,
    listeningTrackerRef,
    setCurrentTrackIndex,
    setCurrentTime,
    setIsInitialized,
    setIsLoading
  });

  // --- G2: Segment playback ---
  const {
    segmentPlaybackRef,
    resetSegmentPlayback,
    handleSegmentBoundary
  } = useAudiobookSegmentPlayback({
    audioRef,
    contentKey,
    segmentPlaybackRequest,
    requestAudioPlay,
    userPositionIntentContentKeyRef,
    setCurrentTime
  });

  // --- Reset on contentKey change ---
  // Note: G2 owns its own contentKey-tied segment reset, so this effect does
  // not call resetSegmentPlayback (which would otherwise undo the segment
  // applied by G2's apply effect, since G2's hook is called before this
  // effect is registered).
  useEffect(() => {
    initialSeekRef.current = null;
    restoredContentKeyRef.current = '';
    playbackStartedContentKeyRef.current = '';
    userPositionIntentContentKeyRef.current = '';
    lastServerUpdateRef.current = null;
    justStartedPlayingRef.current = false;
    wasPlayingRef.current = false;
    pendingAutoAdvanceRef.current = false;
    needsReloadRef.current = false;
    lastRecoveryRef.current = null;
    setCurrentTrackIndex(0);
    setCurrentTime(0);
    setDuration(0);
    setError('');

    if (sourceTracks.length === 0) {
      setIsInitialized(false);
      setIsLoading(false);
      return;
    }

    if (isBookMode) {
      setIsInitialized(false);
      setIsLoading(true);
      return;
    }

    setIsInitialized(true);
    setIsLoading(false);
  }, [contentKey, isBookMode, sourceTracks.length, initialSeekRef, restoredContentKeyRef, playbackStartedContentKeyRef, userPositionIntentContentKeyRef, lastServerUpdateRef, justStartedPlayingRef]);

  // --- Current track derivations ---
  const currentTrack = playlist[currentTrackIndex];
  const currentTrackDisplayName = getTrackDisplayName(currentTrack);

  const buildTrackSrc = useCallback((track: AudiobookTrackLike | undefined): string => {
    let src: string | null | undefined = track?.isLesson ? track.url : track?.filePath;
    if (isMultiUser()) {
      if (track?.isLesson) return src ?? '';
      return book?.bookId != null && track?.trackId != null
        ? accountAudioSrc('audiobooks', book.bookId, track.trackId)
        : '';
    }

    if (src && !src.startsWith('http') && !src.startsWith('blob:')) {
      src = src.startsWith('/') ? src : `/${src}`;

      const envBaseUrl = import.meta.env.VITE_API_URL;
      if (envBaseUrl && envBaseUrl.startsWith('http')) {
        src = `${envBaseUrl}${src}`;
      }
    }

    return src || '';
  }, [book?.bookId]);

  // --- Source-swap effect ---
  // Sets audio.src as soon as we have a currentTrack. Intentionally NOT gated
  // on `isInitialized`: for book mode, isInitialized waits for loadProgress to
  // resolve, which would leave the audio element source-less for the duration
  // of the API roundtrip. The player needs a source for an early Play tap.
  // If loadProgress selects a different saved track, this effect swaps the source.
  useEffect(() => {
    const audio = audioRef.current;
    if (!audio || !currentTrack || playerLockedRef.current || accountAbortSignal()?.aborted) return;

    // Consume the auto-advance intent at the top so it can't leak past an
    // early-return path (e.g. two playlist tracks pointing at the same file).
    const hadPendingAutoAdvance = pendingAutoAdvanceRef.current;
    pendingAutoAdvanceRef.current = false;

    const src = buildTrackSrc(currentTrack);
    if (!src) return;
    const currentSrc = normalizeMediaSrc(audio.currentSrc || audio.src);
    const nextSrc = normalizeMediaSrc(src);
    const isSameSrc = currentSrc && currentSrc === nextSrc;

    if (isSameSrc) {
      setIsBuffering(false);
      return;
    }

    if (isStaleSegmentRequest(segmentPlaybackRef.current, segmentPlaybackRequest)) {
      resetSegmentPlayback();
    }
    sourceSwapRef.current = {
      previousSrc: currentSrc,
      nextSrc
    };

    needsReloadRef.current = false;
    lastRecoveryRef.current = null;

    // The next source has to load before it plays; don't credit that time.
    suspendListening();
    setError('');
    audio.src = src;
    audio.load();
    setIsBuffering(true);

    if (isPlayingRef.current || hadPendingAutoAdvance) {
      requestAudioPlay('Auto-play on track change failed', { forceIntent: true });
    }
  }, [currentTrack, audioRef, buildTrackSrc, requestAudioPlay, resetSegmentPlayback, segmentPlaybackRequest, segmentPlaybackRef, suspendListening]);

  // --- Audio event handlers ---
  const handleLoadedMetadata = useCallback(() => {
    const audio = audioRef.current;
    if (!audio || (initialSeekRef.current && audio.readyState < audio.HAVE_METADATA)) return;
    sourceSwapRef.current = createEmptySourceSwap();
    setDuration(audio.duration);
    setIsBuffering(false);
    applyInitialSeekIfReady(audio);
  }, [applyInitialSeekIfReady, audioRef, initialSeekRef]);

  const handleTimeUpdate = useCallback(() => {
    const audio = audioRef.current;
    if (!audio || audio.seeking || (initialSeekRef.current && audio.readyState < audio.HAVE_METADATA)) return;
    const time = audio.currentTime;
    if (lastRecoveryRef.current && time >= lastRecoveryRef.current.position + 1) {
      lastRecoveryRef.current = null;
    }
    listeningTrackerRef.current.samplePlayback(time, audio.duration);
    setCurrentTime(time);

    const boundary = handleSegmentBoundary(time);
    if (boundary.action === 'replay') {
      audio.currentTime = boundary.seekTo;
      setCurrentTime(boundary.seekTo);
      requestAudioPlay('Segment replay failed');
      return;
    }
    if (boundary.action === 'stop') {
      audio.pause();
      audio.currentTime = boundary.seekTo;
      setCurrentTime(boundary.seekTo);
      if (onTimeUpdateRef.current) {
        onTimeUpdateRef.current(boundary.seekTo);
      }
      return;
    }

    if (onTimeUpdateRef.current) {
      onTimeUpdateRef.current(time);
    }
  }, [audioRef, handleSegmentBoundary, requestAudioPlay, listeningTrackerRef, initialSeekRef]);

  const syncPlaybackState = useCallback((nextIsPlaying: boolean) => {
    isPlayingRef.current = nextIsPlaying;
    setIsPlaying(nextIsPlaying);
    if (onPlaybackStateChangeRef.current) {
      onPlaybackStateChangeRef.current(nextIsPlaying);
    }
  }, []);

  const handleEnded = useCallback(() => {
    const hasNext = isBookMode && currentTrackIndex < playlist.length - 1;
    const shouldAdvance = hasNext && autoAdvanceRef.current;
    if (shouldAdvance) {
      // Some mobile browsers fire `pause` before `ended` at natural end-of-track,
      // which flips isPlayingRef to false and would skip auto-play in the
      // source-swap effect. Mark the intent here so the swap effect resumes
      // playback regardless of pause/ended ordering, and force the playback
      // intent flag in case the `pause` handler tripped autoplay restrictions.
      const audio = audioRef.current;
      if (audio) setAudioPlaybackIntent(audio, true);
      pendingAutoAdvanceRef.current = true;
      // Suspend before isPlaying flips back on so the next track's load time
      // isn't credited; its `playing` event resumes accrual.
      suspendListening();
      syncPlaybackState(true);
      setCurrentTrackIndex(prev => prev + 1);
    } else {
      pendingAutoAdvanceRef.current = false;
      syncPlaybackState(false);
    }
  }, [isBookMode, currentTrackIndex, playlist.length, audioRef, syncPlaybackState, suspendListening]);

  const markPlaybackFailed = useCallback(() => {
    needsReloadRef.current = true;
    setError('Audio interrupted. Press Play to retry.');
    setIsBuffering(false);
    pendingAutoAdvanceRef.current = false;
    suspendListening();
    resetSegmentPlayback();
    syncPlaybackState(false);
    if (isMultiUser() && !downloadedLesson && !playerLockedRef.current && navigator.onLine !== false)
      window.dispatchEvent(new Event('linguaread:recheck'));
  }, [suspendListening, resetSegmentPlayback, syncPlaybackState, downloadedLesson]);

  const reloadPlayback = useCallback((audio: HTMLAudioElement, options: { fromOnline?: boolean } = {}) => {
    if (playerLockedRef.current || accountAbortSignal()?.aborted) return;
    const pendingSeek = initialSeekRef.current;
    const position = pendingSeek?.trackIndex === currentTrackIndex ? pendingSeek.position : audio.currentTime;
    const recovery = { position, fromOnline: Boolean(options.fromOnline) };
    lastRecoveryRef.current = recovery;
    needsReloadRef.current = false;
    suspendListening();

    // Save before load() clears currentTime. Block saves until metadata restores the seek.
    if (audio.currentTime > 0) saveProgressRef.current?.(true);
    initialSeekRef.current = { position, trackIndex: currentTrackIndex, initial: false };
    setError('');
    setIsBuffering(true);
    syncPlaybackState(true);
    audio.load();

    // Keep play() in the tap handler when the retry comes from a user gesture.
    requestAudioPlay('Audio retry failed', {
      onFailure: () => {
        if (lastRecoveryRef.current === recovery && getAudioPlaybackIntent(audio)) {
          markPlaybackFailed();
        }
      }
    });
  }, [currentTrackIndex, initialSeekRef, markPlaybackFailed, requestAudioPlay, saveProgressRef, suspendListening, syncPlaybackState]);

  const handleError = useCallback((e: Event) => {
    if (playerLockedRef.current) return false;
    const audio = e?.target as HTMLAudioElement | null;
    const mediaErr = audio?.error ?? null;
    const currentSrc = normalizeMediaSrc(audio?.currentSrc ?? audio?.src);

    if (isSourceSwapAbort(sourceSwapRef.current, currentSrc, mediaErr)) {
      if (!isMultiUser()) console.debug('[AudioPlayer] Ignoring media abort during source transition.', {
        src: audio?.currentSrc ?? audio?.src,
        mediaErrorCode: mediaErr?.code,
        mediaErrorMessage: mediaErr?.message
      });
      return false;
    }

    if (!isMultiUser()) console.error('Audio Error:', {
      event: e,
      src: audio?.currentSrc ?? audio?.src,
      networkState: audio?.networkState,
      readyState: audio?.readyState,
      mediaErrorCode: mediaErr?.code,
      mediaErrorMessage: mediaErr?.message
    });
    return true;
  }, []);

  useEffect(() => {
    if (!isMultiUser()) return;
    const signal = accountAbortSignal();
    const lockPlayback = () => {
      playerLockedRef.current = true;
      playRequestRef.current++;
      pendingAutoAdvanceRef.current = false;
      clearStallTimer();
      const tracker = listeningTrackerRef.current;
      tracker.clearCheckpoint();
      tracker.stopPlayback();
      const audio = audioRef.current ?? latestAudioElementRef.current;
      if (!audio) return;
      setAudioPlaybackIntent(audio, false);
      audio.pause();
      audio.removeAttribute('src');
      audio.load();
    };
    if (signal?.aborted) lockPlayback();
    signal?.addEventListener('abort', lockPlayback, { once: true });
    window.addEventListener('linguaread:signing-out', lockPlayback);
    return () => {
      signal?.removeEventListener('abort', lockPlayback);
      window.removeEventListener('linguaread:signing-out', lockPlayback);
    };
  }, [audioRef, clearStallTimer, listeningTrackerRef]);

  useEffect(() => {
    const audio = audioRef.current;
    if (!audio) return;

    const tracker = listeningTrackerRef.current;
    const isStalled = () => !audio.paused && (audio.seeking || audio.readyState < audio.HAVE_FUTURE_DATA);
    const canRecover = () => getAudioPlaybackIntent(audio) && !audio.ended && navigator.onLine !== false;
    const recoverStall = () => {
      clearStallTimer();
      if (!canRecover() || !isStalled()) return;
      if (!lastRecoveryRef.current) {
        reloadPlayback(audio);
      } else {
        markPlaybackFailed();
        audio.pause();
      }
    };
    const onOnline = () => {
      if (!canRecover()) return;
      const recovery = lastRecoveryRef.current;
      if (recovery && (!needsReloadRef.current || recovery.fromOnline)) return;
      if (needsReloadRef.current || isStalled()) {
        clearStallTimer();
        reloadPlayback(audio, { fromOnline: true });
      }
    };
    const onError = (event: Event) => {
      if (!handleError(event)) return;
      clearStallTimer();
      if (canRecover() && !lastRecoveryRef.current) {
        reloadPlayback(audio);
      } else {
        markPlaybackFailed();
      }
    };
    const onEnded = () => {
      clearStallTimer();
      lastRecoveryRef.current = null;
      handleEnded();
    };
    const resumeListening = () => {
      listeningSuspendedRef.current = false;
      tracker.markPlaying();
      tracker.ensureCheckpoint(Date.now());
      tracker.startPlayback(audio.currentTime);
    };
    const onWaiting = () => {
      if (needsReloadRef.current) return;
      setIsBuffering(true);
      suspendListening();
      if (stallTimerRef.current === undefined && getAudioPlaybackIntent(audio) && !audio.paused) {
        stallTimerRef.current = window.setTimeout(recoverStall, AUDIO_STALL_TIMEOUT_MS);
      }
    };
    const onSeeking = () => {
      // Native seeking has already changed currentTime; discard that jump.
      tracker.stopPlayback();
      suspendListening();
    };
    const onSeeked = () => {
      if (!isPlayingRef.current || !getAudioPlaybackIntent(audio) ||
        audio.paused || audio.seeking || audio.readyState < audio.HAVE_FUTURE_DATA) return;
      clearStallTimer();
      setIsBuffering(false);
      resumeListening();
    };
    const onStalled = () => {
      // Paused media accrues nothing, and a preload stall must not leave a
      // buffering indicator that only `playing`/`seeked` would clear.
      if (audio.paused) return;
      // `stalled` describes network fetching; buffered audio can still play.
      if (!audio.seeking && audio.readyState >= audio.HAVE_FUTURE_DATA) return;
      onWaiting();
    };
    const onPlaying = () => {
      clearStallTimer();
      sourceSwapRef.current = createEmptySourceSwap();
      setError('');
      setIsBuffering(false);
      if (!isPlayingRef.current || !getAudioPlaybackIntent(audio) || audio.seeking) return;
      resumeListening();
    };
    const onPlay = () => {
      if (!getAudioPlaybackIntent(audio)) {
        console.debug('[AudioPlayer] Blocking unintended resume after pause.');
        audio.pause();
        return;
      }
      playbackStartedContentKeyRef.current = contentKey;
      // `play` confirms intent, but startup/resume can still be buffering.
      if (!isPlayingRef.current) {
        suspendListening();
      }
      syncPlaybackState(true);
    };
    const onPause = () => {
      // Ignore stale queued `pause` events when playback has already resumed
      // (e.g., advancing to the next segment right as the previous segment stopped).
      if (!audio.paused || (lastRecoveryRef.current && initialSeekRef.current &&
        getAudioPlaybackIntent(audio) && !needsReloadRef.current)) return;

      clearStallTimer();
      setIsBuffering(false);
      // Close the checkpoint at the event, before a seeked/playing event or a
      // React render can run. Repeated pauses then have no elapsed time to add.
      flushListeningActivityRef.current?.(true);
      tracker.clearCheckpoint();
      tracker.stopPlayback();
      if (segmentPlaybackRef.current.active) {
        resetSegmentPlayback();
      }
      syncPlaybackState(false);
    };

    audio.addEventListener('loadedmetadata', handleLoadedMetadata);
    audio.addEventListener('durationchange', handleLoadedMetadata);
    audio.addEventListener('timeupdate', handleTimeUpdate);
    audio.addEventListener('ended', onEnded);
    audio.addEventListener('error', onError);
    audio.addEventListener('waiting', onWaiting);
    audio.addEventListener('seeking', onSeeking);
    audio.addEventListener('seeked', onSeeked);
    audio.addEventListener('stalled', onStalled);
    audio.addEventListener('play', onPlay);
    audio.addEventListener('pause', onPause);
    audio.addEventListener('playing', onPlaying);
    window.addEventListener('online', onOnline);

    if (audio.readyState >= 1) {
      handleLoadedMetadata();
    }

    return () => {
      clearStallTimer();
      window.removeEventListener('online', onOnline);
      audio.removeEventListener('loadedmetadata', handleLoadedMetadata);
      audio.removeEventListener('durationchange', handleLoadedMetadata);
      audio.removeEventListener('timeupdate', handleTimeUpdate);
      audio.removeEventListener('ended', onEnded);
      audio.removeEventListener('error', onError);
      audio.removeEventListener('waiting', onWaiting);
      audio.removeEventListener('seeking', onSeeking);
      audio.removeEventListener('seeked', onSeeked);
      audio.removeEventListener('stalled', onStalled);
      audio.removeEventListener('play', onPlay);
      audio.removeEventListener('pause', onPause);
      audio.removeEventListener('playing', onPlaying);
    };
  }, [audioRef, clearStallTimer, contentKey, handleLoadedMetadata, handleTimeUpdate, handleEnded, handleError, resetSegmentPlayback, syncPlaybackState, suspendListening, flushListeningActivityRef, listeningTrackerRef, playbackStartedContentKeyRef, segmentPlaybackRef, initialSeekRef, markPlaybackFailed, reloadPlayback]);

  useEffect(() => {
    if (audioRef.current) {
      audioRef.current.defaultPlaybackRate = playbackRate;
      audioRef.current.playbackRate = playbackRate;
    }
  }, [playbackRate, audioRef]);

  useEffect(() => {
    if (audioRef.current) {
      audioRef.current.volume = volume;
    }
  }, [volume, audioRef]);

  useEffect(() => {
    const savedCallback = privateStorage.getItem('audioPlaybackRate');
    if (savedCallback) {
      const r = parseFloat(savedCallback);
      if (!isNaN(r)) setPlaybackRate(r);
    }
  }, []);

  // --- Periodic save + pause→save + lifecycle flushes ---
  useEffect(() => {
    const interval = setInterval(() => {
      if (isPlaying) {
        saveProgress();
        flushListeningActivity();
      }
    }, downloadedLesson ? 2000 : 10000);
    return () => {
      clearInterval(interval);
    };
  }, [downloadedLesson, isPlaying, saveProgress, flushListeningActivity]);

  useEffect(() => {
    const tracker = listeningTrackerRef.current;
    if (isPlaying) {
      if (!listeningSuspendedRef.current) {
        tracker.ensureCheckpoint(Date.now());
      }
      wasPlayingRef.current = true;
    } else if (wasPlayingRef.current) {
      flushListeningActivity(true);
      tracker.clearCheckpoint();
      tracker.stopPlayback();
      saveProgress(true);
      wasPlayingRef.current = false;
    }
  }, [isPlaying, saveProgress, flushListeningActivity, listeningTrackerRef]);

  useEffect(() => {
    // Alias the ref OBJECTS (not `.current`) so cleanup still reads the
    // LATEST callbacks at unmount — copying `.current` here would defeat the
    // purpose. Matches pre-split source-line 832-839 of the legacy hook.
    const flushRef = flushListeningActivityRef;
    const trackerRef = listeningTrackerRef;
    const saveRef = saveProgressRef;
    return () => {
      flushRef.current?.(true);
      trackerRef.current.clearCheckpoint();
      saveRef.current?.(true);
    };
  }, []); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    const handleUnload = () => {
      lifecycleSaveRef.current = true;
      flushListeningActivityRef.current?.(true);
      listeningTrackerRef.current.clearCheckpoint();
      saveProgressRef.current?.(true);
    };
    window.addEventListener('pagehide', handleUnload);
    window.addEventListener('beforeunload', handleUnload);
    const stopVaultFlush = registerOfflineVaultFlush(() => {
      flushListeningActivityRef.current?.(true);
      listeningTrackerRef.current.clearCheckpoint();
      return saveProgressRef.current?.(true);
    });
    const handleHidden = () => {
      if (document.hidden && downloadedLesson) saveProgressRef.current?.(true);
    };
    document.addEventListener('visibilitychange', handleHidden);
    return () => {
      lifecycleSaveRef.current = false;
      window.removeEventListener('pagehide', handleUnload);
      window.removeEventListener('beforeunload', handleUnload);
      stopVaultFlush();
      document.removeEventListener('visibilitychange', handleHidden);
    };
  }, [downloadedLesson, flushListeningActivityRef, listeningTrackerRef, saveProgressRef]);

  // --- Transport controls ---
  const togglePlayPause = useCallback(() => {
    const audio = audioRef.current;
    if (!audio || playerLockedRef.current || accountAbortSignal()?.aborted) return;
    if (needsReloadRef.current || audio.error) {
      playbackStartedContentKeyRef.current = contentKey;
      setAudioPlaybackIntent(audio, true);
      reloadPlayback(audio);
    } else if (audio.paused && !isPlayingRef.current) {
      playbackStartedContentKeyRef.current = contentKey;
      requestAudioPlay('Play failed', { forceIntent: true });
    } else {
      setAudioPlaybackIntent(audio, false);
      clearStallTimer();
      if (audio.paused) {
        setIsBuffering(false);
        suspendListening();
        if (segmentPlaybackRef.current.active) resetSegmentPlayback();
        syncPlaybackState(false);
      }
      audio.pause();
    }
  }, [audioRef, clearStallTimer, contentKey, reloadPlayback, requestAudioPlay, resetSegmentPlayback, playbackStartedContentKeyRef, segmentPlaybackRef, suspendListening, syncPlaybackState]);

  const seek = useCallback((time: number) => {
    const audio = audioRef.current;
    if (!audio) return;

    const d = (audio.duration && !isNaN(audio.duration) && audio.duration !== Infinity) ? audio.duration : duration;
    if (!d) return;

    if (!needsReloadRef.current && !audio.error) {
      lastRecoveryRef.current = null;
    }

    const newTime = Math.max(0, Math.min(time, d));
    if (segmentPlaybackRef.current.active) {
      resetSegmentPlayback();
    }
    userPositionIntentContentKeyRef.current = contentKey;
    initialSeekRef.current = null;
    // Save the played tail before currentTime becomes the seek destination.
    suspendListening();
    onSeekRef.current?.();
    audio.currentTime = newTime;
    setCurrentTime(newTime);
    if (downloadedLesson || isMultiUser()) void saveProgressRef.current?.(true);
    if (onTimeUpdateRef.current) {
      onTimeUpdateRef.current(newTime);
    }
  }, [audioRef, contentKey, downloadedLesson, duration, resetSegmentPlayback, saveProgressRef, segmentPlaybackRef, userPositionIntentContentKeyRef, initialSeekRef, suspendListening]);

  const goToNextTrack = useCallback(() => {
    if (currentTrackIndex < playlist.length - 1) {
      userPositionIntentContentKeyRef.current = contentKey;
      initialSeekRef.current = null;
      setCurrentTime(0);
      setCurrentTrackIndex(prev => prev + 1);
    }
  }, [contentKey, currentTrackIndex, playlist.length, userPositionIntentContentKeyRef, initialSeekRef]);

  const goToPrevTrack = useCallback(() => {
    if (currentTrackIndex > 0) {
      userPositionIntentContentKeyRef.current = contentKey;
      initialSeekRef.current = null;
      setCurrentTime(0);
      setCurrentTrackIndex(prev => prev - 1);
    }
  }, [contentKey, currentTrackIndex, userPositionIntentContentKeyRef, initialSeekRef]);

  const changeRate = useCallback((diff: number) => {
    setPlaybackRate(prev => {
      const newRate = parseFloat((prev + diff).toFixed(2));
      const clamped = Math.max(0.5, Math.min(newRate, 2.0));
      if (isMultiUser()) privateStorage.setItem('audioPlaybackRate', String(clamped));
      else safeLocalStorageSetItem('audioPlaybackRate', String(clamped));
      return clamped;
    });
  }, []);

  const handleVolumeChange = useCallback((e: React.ChangeEvent<HTMLInputElement>) => {
    const newVolume = parseFloat(e.target.value);
    setVolume(newVolume);
    if (isMultiUser()) privateStorage.setItem('audioVolume', String(newVolume));
    else safeLocalStorageSetItem('audioVolume', String(newVolume));
  }, []);

  useEffect(() => {
    const handleKeyDown = (e: KeyboardEvent) => {
      if (e.defaultPrevented || e.altKey || e.ctrlKey || e.metaKey || isInteractiveKeyboardTarget(e.target)) return;
      if (e.key === ' ' || e.key === '`') {
        e.preventDefault();
        togglePlayPause();
      } else if (e.key === '[') {
        e.preventDefault();
        goToPrevTrack();
      } else if (e.key === ']') {
        e.preventDefault();
        goToNextTrack();
      }
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [togglePlayPause, goToNextTrack, goToPrevTrack]);

  return {
    audioRef,
    progressBarRef,
    isPlaying,
    isLoading,
    isBuffering,
    isBookMode,
    currentTime,
    duration,
    error,
    playbackRate,
    volume,
    playlist,
    currentTrackIndex,
    currentTrack,
    currentTrackDisplayName,
    togglePlayPause,
    seek,
    goToNextTrack,
    goToPrevTrack,
    changeRate,
    handleVolumeChange
  };
};
