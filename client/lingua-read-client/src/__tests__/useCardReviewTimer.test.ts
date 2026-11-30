import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { useCardReviewTimer, type UseCardReviewTimerArgs } from '../hooks/useCardReviewTimer';

describe('useCardReviewTimer', () => {
  let visibilityState: DocumentVisibilityState = 'visible';
  let windowFocused = true;

  const setDocumentVisibility = (nextState: DocumentVisibilityState) => {
    visibilityState = nextState;
    act(() => {
      document.dispatchEvent(new Event('visibilitychange'));
    });
  };

  const setWindowFocus = (focused: boolean) => {
    windowFocused = focused;
    act(() => { window.dispatchEvent(new Event(focused ? 'focus' : 'blur')); });
  };

  beforeEach(() => {
    visibilityState = 'visible';
    windowFocused = true;
    vi.spyOn(document, 'hasFocus').mockImplementation(() => windowFocused);
    Object.defineProperty(document, 'visibilityState', {
      configurable: true,
      get: () => visibilityState,
    });
    vi.useFakeTimers({ shouldAdvanceTime: false });
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    Reflect.deleteProperty(document, 'visibilityState');
  });

  test('tracks foreground elapsed time via performance.now() and fake timers', () => {
    const { result } = renderHook(
      (props: UseCardReviewTimerArgs) => useCardReviewTimer(props),
      { initialProps: { presentationId: 1, isActive: true, isPaused: false } }
    );

    expect(result.current.readDurationMs()).toBe(0);

    vi.advanceTimersByTime(1250);
    expect(result.current.readDurationMs()).toBe(1250);

    vi.advanceTimersByTime(2750);
    expect(result.current.readDurationMs()).toBe(4000);
  });

  test('pauses on document visibilitychange to hidden and resumes on visible', () => {
    const { result } = renderHook(
      (props: UseCardReviewTimerArgs) => useCardReviewTimer(props),
      { initialProps: { presentationId: 1, isActive: true, isPaused: false } }
    );

    vi.advanceTimersByTime(1500);
    expect(result.current.readDurationMs()).toBe(1500);

    setDocumentVisibility('hidden');
    vi.advanceTimersByTime(5000);
    expect(result.current.readDurationMs()).toBe(1500);

    setDocumentVisibility('visible');
    vi.advanceTimersByTime(700);
    expect(result.current.readDurationMs()).toBe(2200);
  });

  test('pauses while a visible window is unfocused and resumes only when focused', () => {
    const { result, rerender } = renderHook(
      (props: UseCardReviewTimerArgs) => useCardReviewTimer(props),
      { initialProps: { presentationId: 1, isActive: true, isPaused: false } }
    );

    vi.advanceTimersByTime(1000);
    setWindowFocus(false);
    vi.advanceTimersByTime(3500);
    rerender({ presentationId: 1, isActive: true, isPaused: true });
    rerender({ presentationId: 1, isActive: true, isPaused: false });
    vi.advanceTimersByTime(500);
    expect(result.current.readDurationMs()).toBe(1000);

    setWindowFocus(true);
    vi.advanceTimersByTime(700);
    expect(result.current.readDurationMs()).toBe(1700);
  });

  test('pauses while isPaused is true and resumes when isPaused becomes false', () => {
    const { result, rerender } = renderHook(
      (props: UseCardReviewTimerArgs) => useCardReviewTimer(props),
      { initialProps: { presentationId: 1, isActive: true, isPaused: false } }
    );

    vi.advanceTimersByTime(1000);
    expect(result.current.readDurationMs()).toBe(1000);

    rerender({ presentationId: 1, isActive: true, isPaused: true });
    vi.advanceTimersByTime(4000);
    expect(result.current.readDurationMs()).toBe(1000);

    rerender({ presentationId: 1, isActive: true, isPaused: false });
    vi.advanceTimersByTime(500);
    expect(result.current.readDurationMs()).toBe(1500);
  });

  test('pauses when isActive is false', () => {
    const { result, rerender } = renderHook(
      (props: UseCardReviewTimerArgs) => useCardReviewTimer(props),
      { initialProps: { presentationId: 1, isActive: false, isPaused: false } }
    );

    vi.advanceTimersByTime(3000);
    expect(result.current.readDurationMs()).toBe(0);

    rerender({ presentationId: 1, isActive: true, isPaused: false });
    vi.advanceTimersByTime(800);
    expect(result.current.readDurationMs()).toBe(800);

    rerender({ presentationId: 1, isActive: false, isPaused: false });
    vi.advanceTimersByTime(2500);
    expect(result.current.readDurationMs()).toBe(800);
  });

  test('resets accumulated ms whenever presentationId increments even for the same card', () => {
    const { result, rerender } = renderHook(
      (props: UseCardReviewTimerArgs) => useCardReviewTimer(props),
      { initialProps: { presentationId: 1, isActive: true, isPaused: false } }
    );

    vi.advanceTimersByTime(3200);
    expect(result.current.readDurationMs()).toBe(3200);

    rerender({ presentationId: 2, isActive: true, isPaused: false });
    expect(result.current.readDurationMs()).toBe(0);

    vi.advanceTimersByTime(650);
    expect(result.current.readDurationMs()).toBe(650);
  });

  test('clamps readDurationMs() at 60_000 ms', () => {
    const { result, rerender } = renderHook(
      (props: UseCardReviewTimerArgs) => useCardReviewTimer(props),
      { initialProps: { presentationId: 1, isActive: true, isPaused: false } }
    );

    vi.advanceTimersByTime(45_000);
    expect(result.current.readDurationMs()).toBe(45_000);

    rerender({ presentationId: 1, isActive: true, isPaused: true });
    vi.advanceTimersByTime(10_000);
    expect(result.current.readDurationMs()).toBe(45_000);

    rerender({ presentationId: 1, isActive: true, isPaused: false });
    vi.advanceTimersByTime(30_000);
    expect(result.current.readDurationMs()).toBe(60_000);
  });
});
