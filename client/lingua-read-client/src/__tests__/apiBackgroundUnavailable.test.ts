import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';

describe('background requests do not dispatch linguaread:unavailable', () => {
  beforeEach(() => {
    vi.resetModules();
    localStorage.clear();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  async function bindOnlineAccount() {
    const session = await import('../utils/accountSession');
    session.bindAccount({
      accountMode: 'online',
      isAuthenticated: true,
      userId: 'user-1',
      sessionContext: 'ctx-bg',
      capabilities: ['study', 'audio'],
    });
    session.noteActivity();
  }

  test('fetchApi suppresses linguaread:unavailable when background: true, while foreground still dispatches it', async () => {
    await bindOnlineAccount();
    const { fetchApi } = await import('../utils/api/client');
    const unavailable = vi.fn();
    window.addEventListener('linguaread:unavailable', unavailable);
    vi.spyOn(console, 'error').mockImplementation(() => {});

    const fetchMock = vi.fn()
      .mockRejectedValueOnce(new TypeError('Failed to fetch'))
      .mockResolvedValueOnce(new Response('bad gateway', { status: 502 }))
      .mockResolvedValueOnce(new Response('gateway timeout', { status: 504 }))
      .mockRejectedValueOnce(new TypeError('Failed to fetch'))
      .mockResolvedValueOnce(new Response('bad gateway', { status: 502 }))
      .mockResolvedValueOnce(new Response('gateway timeout', { status: 504 }));
    vi.stubGlobal('fetch', fetchMock);

    try {
      await expect(fetchApi('/lesson-study/1', { background: true })).rejects.toThrow();
      await expect(fetchApi('/lesson-study/1', { background: true })).rejects.toThrow();
      await expect(fetchApi('/lesson-study/1', { background: true })).rejects.toThrow();
      expect(unavailable).not.toHaveBeenCalled();

      await expect(fetchApi('/lesson-study/1')).rejects.toThrow();
      await expect(fetchApi('/lesson-study/1')).rejects.toThrow();
      await expect(fetchApi('/lesson-study/1')).rejects.toThrow();
      expect(unavailable).toHaveBeenCalledTimes(3);
    } finally {
      window.removeEventListener('linguaread:unavailable', unavailable);
    }
  });

  test('fetchApiDownload suppresses linguaread:unavailable when background: true, while foreground still dispatches it', async () => {
    await bindOnlineAccount();
    const { fetchApiDownload } = await import('../utils/api/client');
    const unavailable = vi.fn();
    window.addEventListener('linguaread:unavailable', unavailable);
    vi.spyOn(console, 'error').mockImplementation(() => {});

    const fetchMock = vi.fn()
      .mockRejectedValueOnce(new TypeError('Failed to fetch'))
      .mockResolvedValueOnce(new Response('bad gateway', { status: 502 }))
      .mockResolvedValueOnce(new Response('gateway timeout', { status: 504 }))
      .mockRejectedValueOnce(new TypeError('Failed to fetch'))
      .mockResolvedValueOnce(new Response('bad gateway', { status: 502 }))
      .mockResolvedValueOnce(new Response('gateway timeout', { status: 504 }));
    vi.stubGlobal('fetch', fetchMock);

    try {
      await expect(fetchApiDownload('/words/export', { background: true })).rejects.toThrow();
      await expect(fetchApiDownload('/words/export', { background: true })).rejects.toThrow();
      await expect(fetchApiDownload('/words/export', { background: true })).rejects.toThrow();
      expect(unavailable).not.toHaveBeenCalled();

      await expect(fetchApiDownload('/words/export')).rejects.toThrow();
      await expect(fetchApiDownload('/words/export')).rejects.toThrow();
      await expect(fetchApiDownload('/words/export')).rejects.toThrow();
      expect(unavailable).toHaveBeenCalledTimes(3);
    } finally {
      window.removeEventListener('linguaread:unavailable', unavailable);
    }
  });

  test('getAudiobookProgress and getAudioLessonProgress forward background: true and suppress linguaread:unavailable', async () => {
    await bindOnlineAccount();
    const { getAudiobookProgress, getAudioLessonProgress } = await import('../utils/api/audiobook');
    const unavailable = vi.fn();
    window.addEventListener('linguaread:unavailable', unavailable);
    vi.spyOn(console, 'error').mockImplementation(() => {});

    const fetchMock = vi.fn()
      .mockRejectedValueOnce(new TypeError('offline'))
      .mockResolvedValueOnce(new Response('gateway timeout', { status: 504 }))
      .mockRejectedValueOnce(new TypeError('offline'));
    vi.stubGlobal('fetch', fetchMock);

    try {
      await expect(getAudiobookProgress(17, { background: true })).rejects.toThrow();
      await expect(getAudioLessonProgress(42, { background: true })).rejects.toThrow();
      expect(unavailable).not.toHaveBeenCalled();
      expect((fetchMock.mock.calls[0][1]?.headers as Record<string, string>)['X-LinguaRead-Activity']).toBeUndefined();
      expect((fetchMock.mock.calls[1][1]?.headers as Record<string, string>)['X-LinguaRead-Activity']).toBeUndefined();

      await expect(getAudiobookProgress(17)).rejects.toThrow();
      expect(unavailable).toHaveBeenCalledTimes(1);
    } finally {
      window.removeEventListener('linguaread:unavailable', unavailable);
    }
  });

  test('stats activity helpers forward background: true, suppress linguaread:unavailable, and return non-empty { error }', async () => {
    await bindOnlineAccount();
    const { getReadingActivity, getListeningActivity, getKnownWordsActivity } = await import('../utils/api/stats');
    const unavailable = vi.fn();
    window.addEventListener('linguaread:unavailable', unavailable);
    vi.spyOn(console, 'error').mockImplementation(() => {});

    const fetchMock = vi.fn()
      .mockRejectedValueOnce(new TypeError(''))
      .mockResolvedValueOnce(new Response('bad gateway', { status: 502 }))
      .mockResolvedValueOnce(new Response('gateway timeout', { status: 504 }))
      .mockRejectedValueOnce(new TypeError('offline'));
    vi.stubGlobal('fetch', fetchMock);

    try {
      const reading = await getReadingActivity('all', 0, null, 0, { background: true });
      const listening = await getListeningActivity('all', 0, null, 0, { background: true });
      const known = await getKnownWordsActivity('all', 0, null, 0, { background: true });

      expect(unavailable).not.toHaveBeenCalled();
      expect(reading).toEqual({ error: 'Failed to load reading activity' });
      expect(listening).toEqual({ error: expect.stringMatching(/\S/) });
      expect(known).toEqual({ error: expect.stringMatching(/\S/) });
      for (let i = 0; i < 3; i++) {
        expect((fetchMock.mock.calls[i][1]?.headers as Record<string, string>)['X-LinguaRead-Activity']).toBeUndefined();
      }

      const foreground = await getReadingActivity('all', 0, null, 0);
      expect(foreground).toEqual({ error: expect.stringMatching(/\S/) });
      expect(unavailable).toHaveBeenCalledTimes(1);
    } finally {
      window.removeEventListener('linguaread:unavailable', unavailable);
    }
  });
});
