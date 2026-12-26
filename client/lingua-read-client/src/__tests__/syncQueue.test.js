import 'fake-indexeddb/auto';
import { forceCloseDatabase } from 'fake-indexeddb';
import '@testing-library/jest-dom';
import {
  enqueue,
  pending,
  listPending,
  listWordConflicts,
  resolveWordConflict,
  drain,
  clearAll,
  removePending,
  _closeDbForTests,
} from '../utils/offline/syncQueue';
import { enqueueIfOffline } from '../utils/offline/enqueueIfOffline';
import { ApiError, fetchApi } from '../utils/api/client';
import { clearOfflineState } from '../utils/offline/cleanup';
import { productionSyncHandlers } from '../utils/offline/handlers';
import { pendingDownloadPositions, rememberDownloadPosition } from '../utils/offline/downloadProgress';

// Full handler set including the listening/position/reading-progress ops added
// for offline resilience. Tests override individual handlers as needed.
const fullHandlers = (overrides = {}) => ({
  srsReview: vi.fn(),
  wordStatusUpdate: vi.fn(),
  wordCreate: vi.fn(),
  logListening: vi.fn(),
  audiobookProgress: vi.fn(),
  audioLessonProgress: vi.fn(),
  sentenceRead: vi.fn(),
  lastRead: vi.fn(),
  bookmarkSet: vi.fn(),
  ...overrides,
});

test('a drain skips a deleted word from its snapshot and retains unrelated later work', async () => {
  let finishFirst;
  const first = new Promise(resolve => { finishFirst = resolve; });
  await clearAll();
  await enqueue({ type: 'wordStatusUpdate', payload: { wordId: 1, status: 2 } });
  await enqueue({ type: 'wordCreate', payload: { textId: 8, term: 'cat', status: 3 } });
  await enqueue({ type: 'srsReview', payload: { cardId: 9, grade: 2 } });
  const handlers = fullHandlers({ wordStatusUpdate: vi.fn().mockReturnValue(first) });
  const replay = drain(handlers);
  await vi.waitFor(() => expect(handlers.wordStatusUpdate).toHaveBeenCalledOnce());
  await removePending(op => op.type === 'wordCreate' && op.payload.term === 'cat');
  finishFirst();
  await expect(replay).resolves.toMatchObject({ attempted: 2, succeeded: 2, failed: 0 });
  expect(handlers.wordCreate).not.toHaveBeenCalled();
  expect(handlers.srsReview).toHaveBeenCalledOnce();
});

const setOnline = (value) => {
  Object.defineProperty(window.navigator, 'onLine', {
    configurable: true,
    get: () => value,
  });
};

// Install a fake navigator.locks for the duration of the current test. The
// returned `restore` puts the property back to its original (usually undefined
// in happy-dom). `granted: true` simulates getting the lock; `false` simulates
// another tab holding it (ifAvailable returns null).
const installFakeLocks = ({ granted }) => {
  const request = vi.fn(async (_name, _options, callback) =>
    callback(granted ? { name: _name } : null)
  );
  const descriptor = Object.getOwnPropertyDescriptor(window.navigator, 'locks');
  Object.defineProperty(window.navigator, 'locks', {
    configurable: true,
    get: () => ({ request }),
  });
  const restore = () => {
    if (descriptor) {
      Object.defineProperty(window.navigator, 'locks', descriptor);
    } else {
      // happy-dom default: no locks property. Remove ours.
      delete window.navigator.locks;
    }
  };
  return { request, restore };
};

describe('syncQueue', () => {
  test('a recovered download position cannot replace a newer queued seek', async () => {
    await clearAll();
    const owner = 'listener';
    const key = 'audioLessonProgress:lesson:5';
    const older = { textId: 5, owner, position: 11, clientUpdatedAt: '2026-04-04T00:00:00.000Z' };
    const later = { ...older, position: 34, clientUpdatedAt: '2026-04-04T00:01:00.000Z' };
    rememberDownloadPosition(owner, later.textId, later);
    await enqueue({ type: 'audioLessonProgress', payload: later }, key);
    await enqueue({ type: 'audioLessonProgress', payload: older }, key);

    const audioLessonProgress = vi.fn().mockRejectedValue(new ApiError('Lesson deleted', 404));
    await drain(fullHandlers({ audioLessonProgress }));
    expect(audioLessonProgress).toHaveBeenCalledOnce();
    expect(audioLessonProgress).toHaveBeenCalledWith(expect.objectContaining({ payload: later }));
    expect(pendingDownloadPositions(owner)).toEqual([]);
    expect(await pending()).toBe(0);
  });

  test('coalescing a newer audioLessonProgress without owner over an older one with owner preserves owner and clears pendingDownloadPositions on drain', async () => {
    await clearAll();
    const owner = 'listener';
    const key = 'audioLessonProgress:lesson:6';
    const older = { textId: 6, owner, position: 11, clientUpdatedAt: '2026-04-04T00:00:00.000Z' };
    const newerWithoutOwner = { textId: 6, position: 42, clientUpdatedAt: '2026-04-04T00:02:00.000Z' };
    rememberDownloadPosition(owner, 6, { textId: 6, position: 42, clientUpdatedAt: '2026-04-04T00:02:00.000Z' });
    await enqueue({ type: 'audioLessonProgress', payload: older }, key);
    await enqueue({ type: 'audioLessonProgress', payload: newerWithoutOwner }, key);

    const audioLessonProgress = vi.fn().mockResolvedValue(undefined);
    await drain(fullHandlers({ audioLessonProgress }));
    expect(audioLessonProgress).toHaveBeenCalledOnce();
    expect(audioLessonProgress).toHaveBeenCalledWith(expect.objectContaining({
      payload: { ...newerWithoutOwner, owner },
    }));
    expect(pendingDownloadPositions(owner)).toEqual([]);
    expect(await pending()).toBe(0);
  });

  test('keeps a conflicting vocabulary draft across database reopen and only retries it on request', async () => {
    await clearAll();
    const editAt = '2026-11-19T09:00:00.000Z';
    const gradeAt = '2026-11-19T09:01:00.000Z';
    await enqueue({ type: 'wordStatusUpdate', payload: {
      wordId: 42, status: 2, translation: 'queued draft', clientUpdatedAt: editAt,
    } }, 'wordStatus:42');
    await enqueue({ type: 'wordStatusUpdate', payload: {
      wordId: 42, status: 3, clientUpdatedAt: gradeAt,
    } }, 'wordStatus:42');
    await enqueue({ type: 'srsReview', payload: { cardId: 7, grade: 3 } });
    const saved = { wordId: 42, status: 4, translation: 'saved version', term: 'chat' };
    const review = vi.fn();
    const changed = { ...saved, translation: 'changed again' };
    const write = vi.fn().mockRejectedValueOnce(new ApiError('Newer version saved', 409, { word: saved, revision: 'first' }))
      .mockRejectedValueOnce(new ApiError('Changed again', 409, { word: changed, revision: 'second' }));
    const handlers = fullHandlers({ wordStatusUpdate: write, srsReview: review });
    await expect(drain(handlers)).resolves.toMatchObject({ attempted: 2, failed: 1, succeeded: 1 });
    expect(review).toHaveBeenCalledOnce();

    _closeDbForTests();
    expect(await pending()).toBe(0);
    const [conflict] = await listWordConflicts();
    expect(conflict).toMatchObject({
      conflictingWord: saved, payload: { status: 3, translation: 'queued draft', translationUpdatedAt: editAt },
    });
    await drain(handlers);
    expect(write).toHaveBeenCalledOnce();
    await resolveWordConflict(conflict.id, true);
    await expect(drain(handlers)).resolves.toMatchObject({ attempted: 1, failed: 1 });
    expect(write.mock.lastCall[0].payload.expectedRevision).toBe('first');
    const [latest] = await listWordConflicts();
    expect(latest.conflictingWord).toEqual({ ...changed, revision: 'second' });
    await resolveWordConflict(conflict.id, true); // another tab still displays the original draft.
    expect(await pending()).toBe(0);
    await resolveWordConflict(latest.id, true);
    await expect(drain(handlers)).resolves.toMatchObject({ attempted: 1, failed: 0, succeeded: 1 });
    expect(write.mock.lastCall[0].payload).toMatchObject({
      wordId: 42, status: 3, translation: 'queued draft', expectedRevision: 'second',
      clientUpdatedAt: gradeAt, translationUpdatedAt: editAt,
    });
    expect(await listWordConflicts()).toEqual([]);
  });

  test('reopens after an initialization error and an unexpected connection close', async () => {
    _closeDbForTests();
    const open = vi.spyOn(indexedDB, 'open');
    open.mockImplementationOnce(() => { throw new DOMException('Storage temporarily unavailable', 'UnknownError'); });
    try {
      await expect(pending()).rejects.toThrow('Storage temporarily unavailable');
      await enqueue({ type: 'srsReview', payload: { cardId: 99, grade: 2 } });
      const request = open.mock.results.at(-1).value;
      forceCloseDatabase(request.result);
      await new Promise(resolve => setTimeout(resolve, 0));
      expect(await pending()).toBe(1);
      expect(open).toHaveBeenCalledTimes(3);
    } finally { open.mockRestore(); }
  });
  beforeEach(async () => {
    // Reset the IndexedDB state between tests.
    setOnline(true);
    try {
      await clearAll();
    } catch {
      _closeDbForTests();
    }
  });

  test('enqueue persists ops and pending() returns the count', async () => {
    expect(await pending()).toBe(0);
    await enqueue({ type: 'srsReview', payload: { cardId: 1, grade: 2 } });
    await enqueue({ type: 'wordStatusUpdate', payload: { wordId: 5, status: 3 } });
    expect(await pending()).toBe(2);
  });

  test('removePending drops only the matching ops (an SRS grade undone while offline)', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 1, grade: 2, clientEventId: 'keep' } });
    await enqueue({ type: 'srsReview', payload: { cardId: 2, grade: 0, clientEventId: 'undo-me' } });
    await enqueue({ type: 'wordStatusUpdate', payload: { wordId: 5, status: 3 } });

    const removed = await removePending((op) => op.type === 'srsReview' && op.payload.clientEventId === 'undo-me');

    expect(removed).toBe(1);
    const left = await listPending();
    expect(left.map((op) => op.payload.clientEventId ?? op.type)).toEqual(['keep', 'wordStatusUpdate']);
  });

  test('listPending returns ops sorted by insertion order', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 10, grade: 0 } });
    await enqueue({ type: 'srsReview', payload: { cardId: 11, grade: 1 } });
    await enqueue({ type: 'srsReview', payload: { cardId: 12, grade: 2 } });

    const ops = await listPending();
    expect(ops.map((o) => o.payload.cardId)).toEqual([10, 11, 12]);
  });

  test('drain replays ops in FIFO order and removes them after success', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 100, grade: 2 } });
    await enqueue({ type: 'srsReview', payload: { cardId: 101, grade: 3 } });

    const seen = [];
    const handlers = {
      srsReview: vi.fn(async (op) => { seen.push(op.payload.cardId); }),
      wordStatusUpdate: vi.fn(),
      wordCreate: vi.fn(),
    };

    const result = await drain(handlers);
    expect(result).toEqual({ attempted: 2, succeeded: 2, failed: 0 });
    expect(seen).toEqual([100, 101]);
    expect(await pending()).toBe(0);
  });

  test('drain dispatches each op type to the matching handler', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 1, grade: 2 } });
    await enqueue({ type: 'wordStatusUpdate', payload: { wordId: 9, status: 5 } });
    await enqueue({ type: 'wordCreate', payload: { textId: 42, term: 'gato' } });

    const handlers = {
      srsReview: vi.fn(),
      wordStatusUpdate: vi.fn(),
      wordCreate: vi.fn(),
    };
    await drain(handlers);

    expect(handlers.srsReview).toHaveBeenCalledTimes(1);
    expect(handlers.wordStatusUpdate).toHaveBeenCalledTimes(1);
    expect(handlers.wordCreate).toHaveBeenCalledTimes(1);
  });

  test('drain leaves failing ops in the queue for retry', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 200, grade: 2 } });
    await enqueue({ type: 'srsReview', payload: { cardId: 201, grade: 2 } });

    const handlers = {
      srsReview: vi.fn(async (op) => {
        if (op.payload.cardId === 201) throw new Error('still down');
      }),
      wordStatusUpdate: vi.fn(),
      wordCreate: vi.fn(),
    };
    const result = await drain(handlers);
    expect(result).toEqual({ attempted: 2, succeeded: 1, failed: 1 });

    const remaining = await listPending();
    expect(remaining).toHaveLength(1);
    expect(remaining[0].payload.cardId).toBe(201);
  });

  test('drain is a no-op when the queue is empty', async () => {
    const handlers = {
      srsReview: vi.fn(),
      wordStatusUpdate: vi.fn(),
      wordCreate: vi.fn(),
    };
    const result = await drain(handlers);
    expect(result).toEqual({ attempted: 0, succeeded: 0, failed: 0 });
    expect(handlers.srsReview).not.toHaveBeenCalled();
  });

  test('drain skips replay when navigator.onLine is false', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 300, grade: 2 } });
    setOnline(false);

    const handlers = {
      srsReview: vi.fn(),
      wordStatusUpdate: vi.fn(),
      wordCreate: vi.fn(),
    };
    const result = await drain(handlers);
    expect(result).toEqual({ attempted: 0, succeeded: 0, failed: 0 });
    expect(handlers.srsReview).not.toHaveBeenCalled();
    // Op is still pending — it'll be picked up on reconnect.
    expect(await pending()).toBe(1);
  });

  test('a successful drain is idempotent', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 400, grade: 2 } });

    const handlers = {
      srsReview: vi.fn(),
      wordStatusUpdate: vi.fn(),
      wordCreate: vi.fn(),
    };

    await drain(handlers);
    await drain(handlers);

    expect(handlers.srsReview).toHaveBeenCalledTimes(1);
    expect(await pending()).toBe(0);
  });

  test('drain drops the op when the server returns a 4xx (terminal error)', async () => {
    // Regression for H1+H2: a wordCreate with the old textId=0 produced a
    // permanent 400, and the catch-all kept it queued forever. The fix is to
    // delete ops that the server permanently rejects.
    await enqueue({ type: 'wordCreate', payload: { textId: 7, term: 'perro' } });
    await enqueue({ type: 'srsReview', payload: { cardId: 500, grade: 2 } });

    const handlers = {
      srsReview: vi.fn(),
      wordStatusUpdate: vi.fn(),
      wordCreate: vi.fn(async () => { throw new ApiError('Bad request', 400); }),
    };

    const result = await drain(handlers);
    expect(result.attempted).toBe(2);
    // wordCreate gets dropped, srsReview succeeds.
    expect(await pending()).toBe(0);
    expect(handlers.srsReview).toHaveBeenCalledTimes(1);

    // Second drain: nothing left to do, no infinite loop.
    const second = await drain(handlers);
    expect(second).toEqual({ attempted: 0, succeeded: 0, failed: 0 });
  });

  test.each([408, 429, 503])('drain retains HTTP %s mutations and replays them on retry', async (status) => {
    await enqueue({ type: 'srsReview', payload: { cardId: 600, grade: 2 } });

    const handlers = {
      srsReview: vi.fn(async () => { throw new ApiError('retry later', status); }),
      wordStatusUpdate: vi.fn(),
      wordCreate: vi.fn(),
    };

    const result = await drain(handlers);
    expect(result).toEqual({ attempted: 1, succeeded: 0, failed: 1 });
    expect(await pending()).toBe(1);
    handlers.srsReview.mockResolvedValue(undefined);
    expect(await drain(handlers)).toEqual({ attempted: 1, succeeded: 1, failed: 0 });
    expect(await pending()).toBe(0);
  });

  test('drain halts on 401 and leaves remaining ops queued for re-auth', async () => {
    // The bug: every reconnect re-triggered drain, every drain re-issued the
    // same 401 against every queued op, the badge never cleared.
    // The fix: stop iterating after the first 401 — the user is being
    // redirected to /login and the remaining ops will replay after re-auth.
    await enqueue({ type: 'srsReview', payload: { cardId: 700, grade: 2 } });
    await enqueue({ type: 'srsReview', payload: { cardId: 701, grade: 2 } });
    await enqueue({ type: 'srsReview', payload: { cardId: 702, grade: 2 } });

    const handlers = {
      srsReview: vi.fn(async () => { throw new ApiError('Authentication required', 401); }),
      wordStatusUpdate: vi.fn(),
      wordCreate: vi.fn(),
    };

    const result = await drain(handlers);
    // Only the first op was attempted; the loop broke.
    expect(handlers.srsReview).toHaveBeenCalledTimes(1);
    expect(result.attempted).toBe(1);
    // All three ops still queued (none dropped).
    expect(await pending()).toBe(3);
  });

  test('real HTTP 401 preserves offline work through re-authentication, while logout clears it', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 700, grade: 2 } });
    await enqueue({ type: 'wordStatusUpdate', payload: { wordId: 1, status: 2 } });
    const originalLocation = window.location;
    const redirect = vi.fn();
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: { pathname: '/texts/1', set href(value) { redirect(value); } },
    });
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response('', { status: 401 }));
    const errorLog = vi.spyOn(console, 'error').mockImplementation(() => {});
    const handlers = productionSyncHandlers;
    try {
      const before = await listPending();
      expect(await drain(handlers)).toEqual({ attempted: 1, succeeded: 0, failed: 1, authRequired: true });
      expect(redirect).not.toHaveBeenCalled();
      // Let asynchronous cache cleanup finish too: it must never touch the queue.
      await new Promise(resolve => setTimeout(resolve, 0));
      expect(await listPending()).toEqual(before);
      fetchMock.mockImplementation(async () => new Response('{}', { headers: { 'content-type': 'application/json' } }));
      expect(await drain(handlers)).toEqual({ attempted: 2, succeeded: 2, failed: 0 });
      expect(await pending()).toBe(0);
      await enqueue({ type: 'srsReview', payload: { cardId: 701, grade: 2 } });
      await clearOfflineState();
      expect(await pending()).toBe(0);
    } finally {
      fetchMock.mockRestore();
      errorLog.mockRestore();
      Object.defineProperty(window, 'location', { configurable: true, value: originalLocation });
    }
  });

  test('enqueue coalesces ops sharing a coalesceKey, keeping only the newest', async () => {
    await enqueue(
      { type: 'audiobookProgress', payload: { bookId: 1, trackId: 10, position: 5, clientUpdatedAt: 'a' } },
      'audiobookProgress:book:1'
    );
    await enqueue(
      { type: 'audiobookProgress', payload: { bookId: 1, trackId: 10, position: 42, clientUpdatedAt: 'b' } },
      'audiobookProgress:book:1'
    );
    // A different book has its own key and must not be coalesced away.
    await enqueue(
      { type: 'audiobookProgress', payload: { bookId: 2, trackId: 20, position: 7, clientUpdatedAt: 'c' } },
      'audiobookProgress:book:2'
    );

    const ops = await listPending();
    expect(ops).toHaveLength(2);
    const book1 = ops.find((o) => o.payload.bookId === 1);
    expect(book1.payload.position).toBe(42);
  });

  test('logListening ops are appended (not coalesced) and replay in order', async () => {
    await enqueue({ type: 'logListening', payload: { languageId: 3, durationSeconds: 10, clientEventId: 'e1' } });
    await enqueue({ type: 'logListening', payload: { languageId: 3, durationSeconds: 10, clientEventId: 'e2' } });
    expect(await pending()).toBe(2);

    const seen = [];
    const handlers = fullHandlers({
      logListening: vi.fn(async (op) => { seen.push(op.payload.clientEventId); }),
    });
    const result = await drain(handlers);
    expect(result).toEqual({ attempted: 2, succeeded: 2, failed: 0 });
    expect(seen).toEqual(['e1', 'e2']);
    expect(await pending()).toBe(0);
  });

  test('drain dispatches each new op type to the matching handler', async () => {
    await enqueue({ type: 'logListening', payload: { languageId: 1, durationSeconds: 10, clientEventId: 'x' } });
    await enqueue(
      { type: 'audiobookProgress', payload: { bookId: 1, trackId: 1, position: 1, clientUpdatedAt: 'a' } },
      'audiobookProgress:book:1'
    );
    await enqueue(
      { type: 'audioLessonProgress', payload: { textId: 5, position: 2, clientUpdatedAt: 'a' } },
      'audioLessonProgress:lesson:5'
    );
    await enqueue({ type: 'sentenceRead', payload: { textId: 5, currentSegmentIndex: 0, segments: [{ segmentIndex: 0, segmentText: 'hi' }] } });
    await enqueue(
      { type: 'lastRead', payload: { bookId: 1, textId: 9, clientUpdatedAt: 'a' } },
      'lastRead:book:1'
    );
    await enqueue(
      { type: 'bookmarkSet', payload: { textId: 9, sentenceIndex: 3, bookmarked: true, clientUpdatedAt: 'a' } },
      'bookmark:9:3'
    );

    const handlers = fullHandlers();
    await drain(handlers);

    expect(handlers.logListening).toHaveBeenCalledTimes(1);
    expect(handlers.audiobookProgress).toHaveBeenCalledTimes(1);
    expect(handlers.audioLessonProgress).toHaveBeenCalledTimes(1);
    expect(handlers.sentenceRead).toHaveBeenCalledTimes(1);
    expect(handlers.lastRead).toHaveBeenCalledTimes(1);
    expect(handlers.bookmarkSet).toHaveBeenCalledTimes(1);
    expect(await pending()).toBe(0);
  });

  test('an offline bookmark add then remove replays only the removal', async () => {
    setOnline(false);
    const toggle = (bookmarked, clientUpdatedAt) => enqueueIfOffline(
      { type: 'bookmarkSet', payload: { textId: 9, sentenceIndex: 3, bookmarked, clientUpdatedAt } },
      async () => 'ran',
      'bookmark:9:3'
    );
    await toggle(true, 'a');
    await toggle(false, 'b');
    // A different sentence is its own key and is kept.
    await enqueueIfOffline(
      { type: 'bookmarkSet', payload: { textId: 9, sentenceIndex: 4, bookmarked: true, clientUpdatedAt: 'c' } },
      async () => 'ran',
      'bookmark:9:4'
    );

    const ops = await listPending();
    expect(ops.map((op) => [op.payload.sentenceIndex, op.payload.bookmarked])).toEqual([[3, false], [4, true]]);
  });

  test('enqueueIfOffline forwards coalesceKey so offline position saves coalesce', async () => {
    setOnline(false);
    await enqueueIfOffline(
      { type: 'audiobookProgress', payload: { bookId: 1, trackId: 1, position: 1, clientUpdatedAt: 'a' } },
      async () => 'ran',
      'audiobookProgress:book:1'
    );
    await enqueueIfOffline(
      { type: 'audiobookProgress', payload: { bookId: 1, trackId: 1, position: 99, clientUpdatedAt: 'b' } },
      async () => 'ran',
      'audiobookProgress:book:1'
    );

    expect(await pending()).toBe(1);
    const ops = await listPending();
    expect(ops[0].payload.position).toBe(99);
  });

  test('clearAll empties the queue', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 800, grade: 2 } });
    await enqueue({ type: 'wordStatusUpdate', payload: { wordId: 1, status: 2 } });
    expect(await pending()).toBe(2);

    await clearAll();
    expect(await pending()).toBe(0);
  });

  test('drain uses navigator.locks when available', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 900, grade: 2 } });
    const { request, restore } = installFakeLocks({ granted: true });

    try {
      const handlers = {
        srsReview: vi.fn(),
        wordStatusUpdate: vi.fn(),
        wordCreate: vi.fn(),
      };
      const result = await drain(handlers);

      expect(request).toHaveBeenCalledWith(
        'lr-offline-drain',
        expect.objectContaining({ ifAvailable: true }),
        expect.any(Function)
      );
      expect(result).toEqual({ attempted: 1, succeeded: 1, failed: 0 });
      expect(handlers.srsReview).toHaveBeenCalledTimes(1);
      expect(await pending()).toBe(0);
    } finally {
      restore();
    }
  });

  test('drain skips when another tab holds the Web Lock', async () => {
    // Regression for the multi-tab race: two tabs reconnecting would each
    // call drain() and double-submit the same op. With ifAvailable:true,
    // the losing tab gets null back and aborts cleanly.
    await enqueue({ type: 'srsReview', payload: { cardId: 901, grade: 2 } });
    const { restore } = installFakeLocks({ granted: false });

    try {
      const handlers = {
        srsReview: vi.fn(),
        wordStatusUpdate: vi.fn(),
        wordCreate: vi.fn(),
      };
      const result = await drain(handlers);

      expect(result).toEqual({ attempted: 0, succeeded: 0, failed: 0 });
      expect(handlers.srsReview).not.toHaveBeenCalled();
      // Op stays queued — the holding tab is responsible for processing it.
      expect(await pending()).toBe(1);
    } finally {
      restore();
    }
  });

  test('drain returns SKIPPED if the Web Locks API itself rejects', async () => {
    // Defensive: an InvalidStateError on a detached document (or any other
    // surprise rejection from locks.request) must not propagate as an
    // unhandled rejection — drain has historically returned the SKIPPED
    // tuple on re-entrancy, and the Web Locks path should preserve that.
    await enqueue({ type: 'srsReview', payload: { cardId: 902, grade: 2 } });

    const request = vi.fn(async () => { throw new DOMException('detached', 'InvalidStateError'); });
    const descriptor = Object.getOwnPropertyDescriptor(window.navigator, 'locks');
    Object.defineProperty(window.navigator, 'locks', {
      configurable: true,
      get: () => ({ request }),
    });

    try {
      const handlers = {
        srsReview: vi.fn(),
        wordStatusUpdate: vi.fn(),
        wordCreate: vi.fn(),
      };
      const result = await drain(handlers);
      expect(result).toEqual({ attempted: 0, succeeded: 0, failed: 0 });
      expect(handlers.srsReview).not.toHaveBeenCalled();
      // Op stays queued for the next attempt.
      expect(await pending()).toBe(1);
    } finally {
      if (descriptor) {
        Object.defineProperty(window.navigator, 'locks', descriptor);
      } else {
        delete window.navigator.locks;
      }
    }
  });

  test('drain drops card_suspended 409 review ops without blocking subsequent queued work', async () => {
    await clearAll();
    await enqueue({ type: 'srsReview', payload: { cardId: 101, grade: 2, clientEventId: 'evt-suspended' } });
    await enqueue({ type: 'srsReview', payload: { cardId: 102, grade: 3, clientEventId: 'evt-valid' } });

    const handlers = fullHandlers({
      srsReview: vi
        .fn()
        .mockRejectedValueOnce(new ApiError('This card is suspended.', 409, { code: 'card_suspended' }))
        .mockResolvedValueOnce({ queued: false }),
    });

    const result = await drain(handlers);
    expect(result).toEqual({ attempted: 2, succeeded: 1, failed: 1, rejected: 1 });
    expect(handlers.srsReview).toHaveBeenCalledTimes(2);
    expect(await pending()).toBe(0);
  });

  test('drain reports an offline review skipped because its schedule was repaired', async () => {
    await clearAll();
    await enqueue({ type: 'srsReview', payload: { cardId: 101, grade: 2, schedulingRevision: 1 } });
    const handlers = fullHandlers({
      srsReview: vi.fn().mockRejectedValue(new ApiError('Schedule changed.', 409, { code: 'card_schedule_changed' })),
    });
    expect(await drain(handlers)).toEqual({ attempted: 1, succeeded: 0, failed: 1, scheduleChanged: 1 });
    expect(await pending()).toBe(0);
  });

  test('drops queued grades for removed cards and reports why they were skipped', async () => {
    await enqueue({ type: 'srsReview', payload: { cardId: 101, grade: 2 } });
    const handlers = fullHandlers({
      srsReview: vi.fn().mockRejectedValue(new ApiError('Card removed.', 409, { code: 'card_removed' })),
    });
    expect(await drain(handlers)).toEqual({ attempted: 1, succeeded: 0, failed: 1, cardRemoved: 1 });
    expect(await pending()).toBe(0);
  });
});
