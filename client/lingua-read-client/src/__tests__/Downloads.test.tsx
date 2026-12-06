import 'fake-indexeddb/auto';
import React from 'react';
import { describe, test, expect, vi, beforeEach, afterEach } from 'vitest';
import '@testing-library/jest-dom';
import { render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import Downloads from '../pages/Downloads';
import { SettingsContext } from '../contexts/SettingsContext';
import {
  clearAllDownloadedLessons,
  listDownloadedLessons,
  saveDownloadedLesson,
} from '../utils/offline/audioLessons';
import { clearOfflineState } from '../utils/offline/cleanup';
import { LAST_AUTH_USER_KEY, rememberOfflineAccount } from '../utils/storage';
import { useAuthStore } from '../utils/store';

const settingsValue = {
  settings: {
    textSize: 16,
    lineSpacing: 1.5,
  },
  loadingSettings: false,
  errorSettings: null,
  updateSetting: vi.fn(),
  refetchSettings: vi.fn(),
};

describe('Downloads & offline audio lesson storage', () => {
  beforeEach(async () => {
    localStorage.clear();
    localStorage.setItem(LAST_AUTH_USER_KEY, 'user-1');
    useAuthStore.setState({ isAuthenticated: true, user: { id: 'user-1' }, offlineAccess: false });
    rememberOfflineAccount('user-1', false);
    await clearAllDownloadedLessons();
  });

  afterEach(async () => {
    vi.restoreAllMocks();
    localStorage.clear();
    await clearAllDownloadedLessons();
  });

  test('shows unavailable warning for invalid :textId without touching storage', async () => {
    const openSpy = vi.spyOn(indexedDB, 'open');
    render(
      <SettingsContext.Provider value={settingsValue as never}>
        <MemoryRouter initialEntries={['/downloads/abc']}>
          <Routes>
            <Route path="/downloads/:textId" element={<Downloads />} />
          </Routes>
        </MemoryRouter>
      </SettingsContext.Provider>
    );

    expect(await screen.findByText('This lesson is unavailable in your downloads.')).toBeInTheDocument();
    expect(screen.queryByText('Could not open download storage on this device.')).not.toBeInTheDocument();
    expect(openSpy).not.toHaveBeenCalled();
  });

  test('audioLessons.ts propagates QuotaExceededError from request.error even when transaction.error is null', async () => {
    const quotaError = new DOMException('Quota exceeded', 'QuotaExceededError');
    const request = {} as IDBRequest<IDBValidKey>;
    const transaction = {
      error: null,
      abort: vi.fn(),
      objectStore: () => ({
        put: () => request,
      }),
      onabort: null as ((ev: Event) => unknown) | null,
      onerror: null as ((ev: Event) => unknown) | null,
      oncomplete: null as ((ev: Event) => unknown) | null,
    };
    const db = {
      transaction: () => transaction,
      close: vi.fn(),
    };
    const openRequest = {} as IDBOpenDBRequest;
    vi.spyOn(indexedDB, 'open').mockImplementationOnce(() => {
      queueMicrotask(() => {
        Object.defineProperty(openRequest, 'result', { value: db });
        openRequest.onsuccess?.(new Event('success'));
      });
      return openRequest;
    });

    const controller = new AbortController();
    const savePromise = saveDownloadedLesson({
      owner: 'user-1',
      textId: 7,
      title: 'Lesson',
      transcript: [],
      audio: new Blob(['audio']),
      savedAt: Date.now(),
    }, controller.signal);
    const expectation = expect(savePromise).rejects.toBe(quotaError);

    await waitFor(() => expect(typeof transaction.onabort).toBe('function'));
    Object.defineProperty(request, 'error', { value: quotaError });
    request.onerror?.(new Event('error'));
    transaction.onabort?.(new Event('abort'));

    await expectation;
    expect(db.close).toHaveBeenCalled();
  });

  test('clearOfflineState(null) clears downloaded lessons across all owners', async () => {
    const controller = new AbortController();
    await saveDownloadedLesson({
      owner: 'user-1',
      textId: 12,
      title: 'Saved Lesson',
      transcript: [],
      audio: new Blob(['audio']),
      savedAt: Date.now(),
    }, controller.signal);
    expect(await listDownloadedLessons('user-1')).toHaveLength(1);

    await clearOfflineState(null);

    expect(await listDownloadedLessons('user-1')).toEqual([]);
  });
});
