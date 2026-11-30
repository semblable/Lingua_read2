import { useCallback, useEffect, useRef } from 'react';

const MAX_REVIEW_DURATION_MS = 60_000;

export type UseCardReviewTimerArgs = {
  presentationId: number;
  isActive: boolean;
  isPaused: boolean;
};

export type UseCardReviewTimerResult = {
  readDurationMs: () => number;
};

/**
 * Tracks foreground review time for a single card presentation in milliseconds,
 * resetting whenever `presentationId` changes and pausing while inactive,
 * explicitly paused (e.g. modal open), or when the document is hidden or unfocused.
 */
export const useCardReviewTimer = ({
  presentationId,
  isActive,
  isPaused,
}: UseCardReviewTimerArgs): UseCardReviewTimerResult => {
  const accumulatedMsRef = useRef<number>(0);
  const startedAtRef = useRef<number | null>(null);
  const lastPresentationIdRef = useRef<number>(presentationId);

  useEffect(() => {
    if (lastPresentationIdRef.current !== presentationId) {
      lastPresentationIdRef.current = presentationId;
      accumulatedMsRef.current = 0;
      startedAtRef.current = null;
    }

    const pauseClock = () => {
      if (startedAtRef.current !== null) {
        accumulatedMsRef.current += Math.max(0, performance.now() - startedAtRef.current);
        startedAtRef.current = null;
      }
    };
    const updateClock = () => {
      if (isActive && !isPaused && document.visibilityState === 'visible' && document.hasFocus()) {
        startedAtRef.current ??= performance.now();
      } else {
        pauseClock();
      }
    };

    updateClock();
    document.addEventListener('visibilitychange', updateClock);
    window.addEventListener('focus', updateClock);
    window.addEventListener('blur', pauseClock);
    return () => {
      document.removeEventListener('visibilitychange', updateClock);
      window.removeEventListener('focus', updateClock);
      window.removeEventListener('blur', pauseClock);
    };
  }, [presentationId, isActive, isPaused]);

  const readDurationMs = useCallback((): number => {
    const now = performance.now();
    const currentRun =
      startedAtRef.current !== null ? Math.max(0, now - startedAtRef.current) : 0;
    const total = Math.round(accumulatedMsRef.current + currentRun);
    return Math.min(MAX_REVIEW_DURATION_MS, Math.max(0, total));
  }, []);

  return { readDurationMs };
};

export default useCardReviewTimer;
