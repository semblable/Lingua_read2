import type React from 'react';
import { useCallback, useEffect, useRef } from 'react';
import {
  getAudiobookProgress,
  updateAudiobookProgress,
  getAudioLessonProgress,
  updateAudioLessonProgress
} from '../../utils/api';
import { isLifecycleNetworkError } from '../../audio/mediaSrc';
import type { AudioElementRef, AudiobookBookLike, AudiobookTrackLike } from '../useAudiobookPlayer';
import type { ListeningActivityTracker } from '../../audio/listeningActivity';
import type { DownloadedLesson } from '../../utils/offline/audioLessons';
import { readOfflineAccount } from '../../utils/storage';
import { offlineDownloadOwner } from '../../utils/offline/accountOffline';
import { rememberDownloadPosition } from '../../utils/offline/downloadProgress';
import { offlineSessionRevision } from '../../utils/offline/events';
import { readAccountLessonPosition } from '../../utils/offline/syncQueue';
import { newClientEventId } from '../../utils/offline/clientEventId';
import { accountAbortSignal, isMultiUser, legacyOfflineRetired } from '../../utils/accountSession';
import { acknowledgeAudioPosition } from '../../utils/legacyAudioPositions';

export type LatestPlaybackStateSnapshot = {
  isBookMode: boolean;
  bookId: number | string | null;
  textId: number | string | null;
  currentTrackIndex: number;
  playlist: AudiobookTrackLike[];
  isInitialized: boolean;
  isPlaying: boolean;
};

export type UseAudiobookProgressArgs = {
  isBookMode: boolean;
  downloadedLesson?: Pick<DownloadedLesson, 'owner' | 'initialProgress'>;
  book: AudiobookBookLike | null | undefined;
  textId: number | string | null | undefined;
  contentKey: string;
  positionStorageKey: string | null;
  sourceTracks: AudiobookTrackLike[];
  audioRef: AudioElementRef;
  latestAudioElementRef: React.MutableRefObject<HTMLAudioElement | null>;
  latestPlaybackStateRef: React.MutableRefObject<LatestPlaybackStateSnapshot>;
  lifecycleSaveRef: React.MutableRefObject<boolean>;
  isPlaying: boolean;
  isInitialized: boolean;
  currentTrackIndex: number;
  flushListeningActivityRef: React.MutableRefObject<((force?: boolean) => void) | null>;
  listeningTrackerRef: React.MutableRefObject<ListeningActivityTracker>;
  setCurrentTrackIndex: React.Dispatch<React.SetStateAction<number>>;
  setCurrentTime: React.Dispatch<React.SetStateAction<number>>;
  setIsInitialized: React.Dispatch<React.SetStateAction<boolean>>;
  setIsLoading: React.Dispatch<React.SetStateAction<boolean>>;
};

export type UseAudiobookProgressResult = {
  saveProgress: (force?: boolean) => Promise<void>;
  saveProgressRef: React.MutableRefObject<((force?: boolean) => Promise<void>) | null>;
  queueInitialSeek: (position: number, targetTrackIndex?: number, initial?: boolean) => boolean;
  applyInitialSeekIfReady: (audio: HTMLAudioElement | null) => boolean;
  restoredContentKeyRef: React.MutableRefObject<string>;
  playbackStartedContentKeyRef: React.MutableRefObject<string>;
  userPositionIntentContentKeyRef: React.MutableRefObject<string>;
  initialSeekRef: React.MutableRefObject<{ position: number; trackIndex: number; initial: boolean } | null>;
  lastServerUpdateRef: React.MutableRefObject<number | null>;
  justStartedPlayingRef: React.MutableRefObject<boolean>;
};

export const useAudiobookProgress = ({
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
  setCurrentTrackIndex,
  setCurrentTime,
  setIsInitialized,
  setIsLoading
}: UseAudiobookProgressArgs): UseAudiobookProgressResult => {
  const saveProgressRef = useRef<((force?: boolean) => Promise<void>) | null>(null);
  const restoredContentKeyRef = useRef('');
  const playbackStartedContentKeyRef = useRef('');
  const userPositionIntentContentKeyRef = useRef('');
  const initialSeekRef = useRef<{ position: number; trackIndex: number; initial: boolean } | null>(null);
  const lastServerUpdateRef = useRef<number | null>(null);
  const justStartedPlayingRef = useRef(false);

  const applyInitialSeekIfReady = useCallback((audio: HTMLAudioElement | null) => {
    if (!audio || initialSeekRef.current == null) return false;
    const pending = initialSeekRef.current;

    if (
      pending.initial && (restoredContentKeyRef.current === contentKey ||
      userPositionIntentContentKeyRef.current === contentKey)
    ) {
      initialSeekRef.current = null;
      return false;
    }

    if (audio.readyState < 1 || latestPlaybackStateRef.current.currentTrackIndex !== pending.trackIndex) return false;
    audio.currentTime = pending.position;
    setCurrentTime(pending.position);
    restoredContentKeyRef.current = contentKey;
    initialSeekRef.current = null;
    return true;
  }, [contentKey, latestPlaybackStateRef, setCurrentTime]);

  const queueInitialSeek = useCallback((position: number, targetTrackIndex = latestPlaybackStateRef.current.currentTrackIndex, initial = true) => {
    if (!Number.isFinite(position) || position < 0) return false;

    if (
      initial && (restoredContentKeyRef.current === contentKey ||
      userPositionIntentContentKeyRef.current === contentKey ||
      playbackStartedContentKeyRef.current === contentKey)
    ) {
      return false;
    }

    initialSeekRef.current = { position, trackIndex: targetTrackIndex, initial };
    setCurrentTime(position);

    const audio = audioRef.current;
    if ((audio?.readyState ?? 0) >= 1) {
      return applyInitialSeekIfReady(audio);
    }

    return true;
  }, [applyInitialSeekIfReady, audioRef, contentKey, latestPlaybackStateRef, setCurrentTime]);

  useEffect(() => {
    let mounted = true;
    const loadProgress = async () => {
      if (sourceTracks.length === 0) {
        setIsLoading(false);
        return;
      }

      try {
        let savedTrackIndex = 0;
        let savedPosition = 0;
        let hasServerPosition = false;
        let serverUpdateTime: number | null = null;

        if (downloadedLesson) {
          // Let the player finish resetting for the new source before seeking.
          await Promise.resolve();
          const local = isMultiUser() && textId != null
            ? await readAccountLessonPosition(downloadedLesson.owner, Number(textId))
            : undefined;
          if (!mounted) return;
          const initial = downloadedLesson.initialProgress;
          const progress = local && local.timestamp > (initial?.timestamp ?? 0) ? local : initial;
          if (progress) {
            savedPosition = progress.position;
            serverUpdateTime = progress.timestamp;
            hasServerPosition = true;
          }
        } else if (isBookMode && book?.bookId) {
          setIsLoading(true);
          const progress = await getAudiobookProgress(book.bookId);
          if (progress?.currentAudiobookTrackId) {
            const idx = sourceTracks.findIndex(t => t.trackId === progress.currentAudiobookTrackId);
            if (idx !== -1) {
              savedTrackIndex = idx;
              savedPosition = progress.currentAudiobookPosition || 0;
              hasServerPosition = progress.currentAudiobookPosition != null && Number.isFinite(progress.currentAudiobookPosition) && progress.currentAudiobookPosition >= 0;
            }
          }
          if (progress?.updatedAt) {
            const parsed = new Date(progress.updatedAt).getTime();
            if (Number.isFinite(parsed)) {
              serverUpdateTime = parsed;
              lastServerUpdateRef.current = parsed;
            }
          }
        } else if (!isBookMode && textId) {
          const progress = await getAudioLessonProgress(textId);
          if (progress && progress.currentPosition != null && Number.isFinite(progress.currentPosition) && progress.currentPosition >= 0) {
            savedPosition = progress.currentPosition;
            hasServerPosition = true;
          }
          if (progress?.updatedAt) {
            const parsed = new Date(progress.updatedAt).getTime();
            if (Number.isFinite(parsed)) {
              serverUpdateTime = parsed;
              lastServerUpdateRef.current = parsed;
            }
          }
        }

        if (positionStorageKey) {
          try {
            const localRaw = localStorage.getItem(positionStorageKey);
            if (localRaw) {
              const localData = JSON.parse(localRaw);
              const localPosition = Number(localData.position);
              const localTimestamp = Number(localData.timestamp) || 0;
              const localIsFresher = serverUpdateTime != null && localTimestamp > serverUpdateTime + (downloadedLesson ? 0 : 2000);
              const shouldUseLocal = !hasServerPosition || localIsFresher;

              if (Number.isFinite(localPosition) && localPosition >= 0 && shouldUseLocal) {
                let localTrackIndex = savedTrackIndex;

                if (isBookMode) {
                  if (localData.trackId != null) {
                    localTrackIndex = sourceTracks.findIndex(t => t.trackId === localData.trackId);
                  } else if (localData.trackIndex != null) {
                    localTrackIndex = Number(localData.trackIndex);
                  }
                }

                if (!isBookMode || (Number.isInteger(localTrackIndex) && localTrackIndex >= 0 && localTrackIndex < sourceTracks.length)) {
                  savedPosition = localPosition;
                  savedTrackIndex = localTrackIndex;
                }
              }
            }
          } catch { /* corrupted or unavailable */ }
        }

        if (mounted) {
          if (userPositionIntentContentKeyRef.current !== contentKey && playbackStartedContentKeyRef.current !== contentKey) {
            setCurrentTrackIndex(savedTrackIndex);
            if (savedPosition > 0) queueInitialSeek(savedPosition, savedTrackIndex);
          }
          if (isBookMode) {
            setIsInitialized(true);
          }
        }
      } catch (e) {
        console.error('Failed to load progress:', e);
        if (mounted && positionStorageKey) {
          try {
            const localRaw = localStorage.getItem(positionStorageKey);
            if (localRaw) {
              const localData = JSON.parse(localRaw);
              if (Number.isFinite(localData.position) && localData.position >= 0) {
                const localTrackIndex = isBookMode
                  ? localData.trackId != null ? sourceTracks.findIndex(t => t.trackId === localData.trackId) : Number(localData.trackIndex ?? 0)
                  : 0;
                if (Number.isInteger(localTrackIndex) && localTrackIndex >= 0 && localTrackIndex < sourceTracks.length &&
                    userPositionIntentContentKeyRef.current !== contentKey && playbackStartedContentKeyRef.current !== contentKey) {
                  setCurrentTrackIndex(localTrackIndex);
                  queueInitialSeek(localData.position, localTrackIndex);
                }
              }
            }
          } catch { /* corrupted or unavailable */ }
        }
        if (mounted && isBookMode) setIsInitialized(true);
      } finally {
        if (mounted && isBookMode) setIsLoading(false);
      }
    };

    loadProgress();

    return () => {
      mounted = false;
    };
  }, [book?.bookId, contentKey, downloadedLesson, isBookMode, positionStorageKey, queueInitialSeek, sourceTracks, textId, setCurrentTrackIndex, setIsInitialized, setIsLoading]);

  const saveProgress = useCallback(async (force = false) => {
    if (accountAbortSignal()?.aborted || (legacyOfflineRetired() && !isMultiUser())) return;
    const audio = audioRef.current || latestAudioElementRef.current;
    const {
      isBookMode: isBookModeSnapshot,
      bookId,
      textId: textIdSnapshot,
      currentTrackIndex: currentTrackIndexSnapshot,
      playlist: playlistSnapshot,
      isInitialized: isInitializedSnapshot,
      isPlaying: isPlayingSnapshot
    } = latestPlaybackStateRef.current;

    if (!audio || !isInitializedSnapshot || initialSeekRef.current) return;
    if (!force && audio.paused && !isPlayingSnapshot) return;

    const currentPos = audio.currentTime;
    if (downloadedLesson && (offlineDownloadOwner(isMultiUser() ? null : readOfflineAccount()?.id) !== downloadedLesson.owner ||
        (playbackStartedContentKeyRef.current !== contentKey && userPositionIntentContentKeyRef.current !== contentKey))) return;
    // Lifecycle/StrictMode cleanup may run for a player that was only opened.
    // Preserve an intentional rewind or playback start at zero, but don't send
    // an untouched zero that could replace progress saved on another device.
    if (currentPos === 0 && !isPlayingSnapshot &&
        playbackStartedContentKeyRef.current !== contentKey &&
        userPositionIntentContentKeyRef.current !== contentKey) return;
    const track = playlistSnapshot[currentTrackIndexSnapshot];
    if (!track) return;

    const session = offlineSessionRevision();
    const timestamp = Date.now();
    const clientUpdatedAt = new Date(timestamp).toISOString();
    let snapshot: string | undefined;
    if (positionStorageKey) {
      try {
        const owner = downloadedLesson?.owner ?? readOfflineAccount()?.id;
        snapshot = JSON.stringify({
          position: currentPos,
          trackId: track.trackId,
          trackIndex: currentTrackIndexSnapshot,
          timestamp,
          saveId: newClientEventId(),
          ...(owner ? { origin: { owner, installation: localStorage.getItem('linguaReadLegacyInstallation') } } : {}),
        });
        localStorage.setItem(positionStorageKey, snapshot);
      } catch { /* quota exceeded or unavailable */ }
    }
    if (downloadedLesson && textIdSnapshot != null) {
      // Synchronous so the latest intent survives if the tab closes before
      // the queue's IndexedDB transaction completes.
      rememberDownloadPosition(downloadedLesson.owner, textIdSnapshot, { position: currentPos, clientUpdatedAt });
    }

    // Mark the local snapshot before issuing the PUT, including while offline.
    // A pause-triggered GET can finish before that save reaches the server.
    lastServerUpdateRef.current = Date.now();
    try {
      const isPageLifecycleSave = lifecycleSaveRef.current || document.hidden;
      let result: unknown;
      if (isBookModeSnapshot && bookId != null) {
        result = await updateAudiobookProgress(bookId, {
          currentAudiobookTrackId: (track.trackId as number | null) ?? null,
          currentAudiobookPosition: currentPos
        }, {
          keepalive: isPageLifecycleSave
        });
      } else if (textIdSnapshot != null) {
        result = await updateAudioLessonProgress(textIdSnapshot, {
          currentPosition: currentPos
        }, {
          keepalive: isPageLifecycleSave,
          ...(downloadedLesson ? { downloadOwner: downloadedLesson.owner, clientUpdatedAt } : {})
        });
      }
      // The API also returns 200 for a stale save it ignored. Queued and
      // interrupted saves have no confirmation that this position is durable.
      const message = (result as { message?: unknown } | null)?.message;
      if (positionStorageKey && snapshot && session === offlineSessionRevision() && typeof message === 'string' &&
          /^(Audiobook|Audio lesson) progress updated successfully(?: \(recovered from race condition\))?\.$/.test(message)) {
        acknowledgeAudioPosition(positionStorageKey, snapshot);
      }
    } catch (e) {
      if ((lifecycleSaveRef.current || document.hidden) && isLifecycleNetworkError(e)) {
        console.debug('[AudioPlayer] Ignoring page-lifecycle progress save interruption.', e);
        return;
      }
      console.error('Save progress failed', e);
    }
  }, [audioRef, contentKey, downloadedLesson, latestAudioElementRef, latestPlaybackStateRef, lifecycleSaveRef, positionStorageKey]);

  useEffect(() => {
    saveProgressRef.current = saveProgress;
  }, [saveProgress]);

  // Cross-device sync: save position when playback starts so other clients
  // can detect it as the newest update.
  useEffect(() => {
    if (isPlaying && isInitialized && !justStartedPlayingRef.current) {
      justStartedPlayingRef.current = true;
      playbackStartedContentKeyRef.current = contentKey;
      saveProgress(true);
    } else if (!isPlaying) {
      justStartedPlayingRef.current = false;
    }
  }, [contentKey, isPlaying, isInitialized, saveProgress]);

  // Cross-device sync: poll for newer remote progress while paused.
  useEffect(() => {
    if (downloadedLesson || isPlaying || !isInitialized) return;

    const checkRemoteProgress = async () => {
      if (document.hidden) return;

      try {
        let remoteProgress: Awaited<ReturnType<typeof getAudiobookProgress>> |
                            Awaited<ReturnType<typeof getAudioLessonProgress>> |
                            null = null;

        if (isBookMode && book?.bookId) {
          remoteProgress = await getAudiobookProgress(book.bookId, { background: true });
        } else if (!isBookMode && textId) {
          remoteProgress = await getAudioLessonProgress(textId, { background: true });
        }

        if (!remoteProgress?.updatedAt) return;

        const remoteUpdateTime = new Date(remoteProgress.updatedAt).getTime();
        const localUpdateTime = lastServerUpdateRef.current || 0;

        if (remoteUpdateTime > localUpdateTime + 2000) {
          if (playbackStartedContentKeyRef.current === contentKey ||
              userPositionIntentContentKeyRef.current === contentKey) {
            lastServerUpdateRef.current = remoteUpdateTime;
            return;
          }

          let newPosition: number | null = null;
          let newTrackIndex = currentTrackIndex;

          if (isBookMode) {
            if ('currentAudiobookTrackId' in remoteProgress && remoteProgress.currentAudiobookTrackId) {
              const idx = sourceTracks.findIndex(t => t.trackId === remoteProgress!.currentAudiobookTrackId);
              if (idx !== -1) {
                newTrackIndex = idx;
                newPosition = remoteProgress.currentAudiobookPosition ?? null;
              }
            }
          } else if ('currentPosition' in remoteProgress) {
            newPosition = remoteProgress.currentPosition ?? null;
          }

          if (newPosition != null && newPosition >= 0) {
            if (newTrackIndex !== currentTrackIndex) {
              setCurrentTrackIndex(newTrackIndex);
            }

            const audio = audioRef.current;
            if (audio && (newTrackIndex !== currentTrackIndex || Math.abs(audio.currentTime - newPosition) > 2)) {
              queueInitialSeek(newPosition, newTrackIndex, false);
            }
          }

          lastServerUpdateRef.current = remoteUpdateTime;
        }
      } catch (e) {
        console.error('[AudioPlayer] Cross-device sync check failed:', e);
      }
    };

    const pollInterval = setInterval(checkRemoteProgress, 5000);
    checkRemoteProgress();

    const handleVisibilityChange = () => {
      if (!document.hidden) {
        checkRemoteProgress();
      }
    };
    document.addEventListener('visibilitychange', handleVisibilityChange);

    return () => {
      clearInterval(pollInterval);
      document.removeEventListener('visibilitychange', handleVisibilityChange);
    };
  }, [audioRef, book?.bookId, contentKey, currentTrackIndex, downloadedLesson, isBookMode, isInitialized, isPlaying, sourceTracks, textId, setCurrentTime, setCurrentTrackIndex, queueInitialSeek]);

  return {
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
  };
};
