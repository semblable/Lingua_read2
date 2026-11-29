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

const isDocumentVisible = (): boolean =>
  typeof document === 'undefined' || document.visibilityState === 'visible';

/**
 * Tracks foreground review time for a single card presentation in milliseconds,
 * resetting whenever `presentationId` changes and pausing while inactive,
 * explicitly paused (e.g. modal open), or when the tab is hidden.
 */
export const useCardReviewTimer = ({
  presentationId,
  isActive,
  isPaused,
}: UseCardReviewTimerArgs): UseCardReviewTimerResult => {
  const accumulatedMsRef = useRef<number>(0);
  const startedAtRef = useRef<number | null>(null);
  const lastPresentationIdRef = useRef<number>(presentationId);

  const pauseClock = useCallback((now: number = performance.now()) => {
    if (startedAtRef.current !== null) {
      accumulatedMsRef.current += Math.max(0, now - startedAtRef.current);
      startedAtRef.current = null;
    }
  }, []);

  const resumeClock = useCallback((now: number = performance.now()) => {
    if (startedAtRef.current === null) {
      startedAtRef.current = now;
    }
  }, []);

  useEffect(() => {
    const now = performance.now();
    if (lastPresentationIdRef.current !== presentationId) {
      lastPresentationIdRef.current = presentationId;
      accumulatedMsRef.current = 0;
      startedAtRef.current = null;
    }

    if (isActive && !isPaused && isDocumentVisible()) {
      resumeClock(now);
    } else {
      pauseClock(now);
    }
  }, [presentationId, isActive, isPaused, pauseClock, resumeClock]);

  useEffect(() => {
    if (typeof document === 'undefined') return undefined;

    const handleVisibilityChange = () => {
      const now = performance.now();
      if (isActive && !isPaused && isDocumentVisible()) {
        resumeClock(now);
      } else {
        pauseClock(now);
      }
    };

    document.addEventListener('visibilitychange', handleVisibilityChange);
    return () => document.removeEventListener('visibilitychange', handleVisibilityChange);
  }, [isActive, isPaused, pauseClock, resumeClock]);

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
