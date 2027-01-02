import { act, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';

const noopHandlers = {
  srsReview: vi.fn(),
  wordStatusUpdate: vi.fn(),
  wordCreate: vi.fn(),
  logListening: vi.fn(),
  audiobookProgress: vi.fn(),
  audioLessonProgress: vi.fn(),
  sentenceRead: vi.fn(),
  lastRead: vi.fn(),
  bookmarkSet: vi.fn(),
};

describe('getLessonStudy and LessonStudyPanel session behavior', () => {
  const originalLocation = window.location;

  beforeEach(() => {
    vi.resetModules();
    localStorage.clear();
  });

  afterEach(() => {
    Object.defineProperty(window, 'location', { configurable: true, value: originalLocation });
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  test('legacy mode 401 on focus refresh keeps the reader open and offers in-place re-login', async () => {
    const hrefSetter = vi.fn();
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: {
        pathname: '/texts/44',
        search: '',
        hash: '',
        get href() { return 'http://localhost/texts/44'; },
        set href(value: string) { hrefSetter(value); },
      },
    });

    const fetchMock = vi.fn()
      .mockResolvedValueOnce(new Response(JSON.stringify({ readCount: 3, listenCount: 0 }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ message: 'Unauthorized' }), {
        status: 401,
        headers: { 'Content-Type': 'application/json' },
      }));
    vi.stubGlobal('fetch', fetchMock);

    const { default: OfflineIndicator } = await import('../components/offline/OfflineIndicator');
    const { default: LessonStudyPanel } = await import('../components/reader/LessonStudyPanel');

    render(
      <>
        <OfflineIndicator handlers={noopHandlers} />
        <div>Reader passage stays open</div>
        <LessonStudyPanel textId={44} sourceRevision="rev" hasAudio={false} />
      </>
    );

    expect(await screen.findByText('3×')).toBeInTheDocument();

    await act(async () => {
      window.dispatchEvent(new Event('focus'));
    });

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    expect(hrefSetter).not.toHaveBeenCalled();
    expect(screen.getByText('Reader passage stays open')).toBeVisible();
    expect(await screen.findByRole('dialog')).toBeVisible();
    expect(screen.getByText(/Your session expired\. You can keep reading; sign in to resume syncing\./)).toBeVisible();
  });

  test('multi-user getLessonStudy sends background: true (omits activity header)', async () => {
    const fetchMock = vi.fn().mockResolvedValueOnce(new Response(JSON.stringify({ readCount: 1, listenCount: 0 }), {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
    }));
    vi.stubGlobal('fetch', fetchMock);

    const session = await import('../utils/accountSession');
    session.bindAccount({
      accountMode: 'online',
      isAuthenticated: true,
      userId: 'user-1',
      sessionContext: 'ctx-1',
      capabilities: ['study'],
    });
    session.noteActivity();

    const { getLessonStudy } = await import('../utils/api/lessonStudy');
    await getLessonStudy(44);

    expect(fetchMock).toHaveBeenCalledTimes(1);
    const headers = fetchMock.mock.calls[0][1]?.headers as Record<string, string>;
    expect(headers['X-LinguaRead-Context']).toBe('ctx-1');
    expect(headers['X-LinguaRead-Activity']).toBeUndefined();
  });

  test('LessonStudyPanel skips focus refresh while offline', async () => {
    const fetchMock = vi.fn().mockResolvedValueOnce(new Response(JSON.stringify({ readCount: 3, listenCount: 0 }), {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
    }));
    vi.stubGlobal('fetch', fetchMock);

    const { default: LessonStudyPanel } = await import('../components/reader/LessonStudyPanel');
    render(<LessonStudyPanel textId={44} sourceRevision="rev" hasAudio={false} />);
    expect(await screen.findByText('3×')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledTimes(1);

    const onLineSpy = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false);
    try {
      await act(async () => {
        window.dispatchEvent(new Event('focus'));
      });
      expect(fetchMock).toHaveBeenCalledTimes(1);
    } finally {
      onLineSpy.mockRestore();
    }
  });
});
