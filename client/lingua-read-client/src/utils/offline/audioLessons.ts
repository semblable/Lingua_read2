import type { SrtEntry } from '../srtParser';
import { readOfflineAccount } from '../storage';
import { legacyOfflineRetired } from '../accountSession';
import { captureAccountOffline, readVaultBytes, readVaultJson, withVaultLock, writeVaultRecords } from './accountOffline';
import { clearAccountLessonPosition } from './syncQueue';

const DB_NAME = 'lingua-read-downloads';
const STORE = 'audio-lessons';
const accountGroup = 'downloaded-audio';
const indexId = 'index';
const encoder = new TextEncoder();

type VaultScope = NonNullable<ReturnType<typeof captureAccountOffline>>;
export type DownloadedLessonSummary = Omit<DownloadedLesson, 'audio' | 'transcript'>;
type SavedLesson = Omit<DownloadedLesson, 'audio'> & { mediaType: string };
const accountScope = (owner: string) => {
  const scope = captureAccountOffline();
  return scope?.identity.owner === owner ? scope : undefined;
};
const accountIndex = async (scope: VaultScope) =>
  await readVaultJson<SavedLesson[]>(scope, accountGroup, indexId) ?? [];

export type DownloadedLesson = {
  owner: string;
  textId: number;
  title: string;
  languageName?: string | null;
  languageCode?: string | null;
  transcript: SrtEntry[];
  audio: Blob;
  savedAt: number;
  initialProgress?: { position: number; timestamp: number };
};

async function withStore<T>(
  mode: IDBTransactionMode,
  operation: (store: IDBObjectStore) => IDBRequest<T>,
  signal?: AbortSignal,
): Promise<T> {
  const db = await new Promise<IDBDatabase>((resolve, reject) => {
    const request = indexedDB.open(DB_NAME, 1);
    request.onupgradeneeded = () => {
      if (!request.result.objectStoreNames.contains(STORE)) {
        const store = request.result.createObjectStore(STORE, { keyPath: ['owner', 'textId'] });
        store.createIndex('owner', 'owner');
      }
    };
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error);
  });
  try {
    if (signal?.aborted) throw signal.reason;
    return await new Promise<T>((resolve, reject) => {
      const transaction = db.transaction(STORE, mode);
      let request: IDBRequest<T>;
      let requestError: DOMException | null = null;
      const abort = () => { try { transaction.abort(); } catch { /* Already settled. */ } };
      transaction.onabort = () => {
        signal?.removeEventListener('abort', abort);
        reject(signal?.aborted ? signal.reason : requestError ?? transaction.error ?? new Error('Download storage was interrupted.'));
      };
      transaction.onerror = () => {
        signal?.removeEventListener('abort', abort);
        reject(signal?.aborted ? signal.reason : requestError ?? transaction.error ?? new Error('Download storage failed.'));
      };
      transaction.oncomplete = () => {
        signal?.removeEventListener('abort', abort);
        resolve(request.result);
      };
      try {
        request = operation(transaction.objectStore(STORE));
        request.onerror = () => {
          requestError = request.error;
        };
      } catch (err) {
        signal?.removeEventListener('abort', abort);
        try { transaction.abort(); } catch { /* Already settled. */ }
        reject(err);
        return;
      }
      signal?.addEventListener('abort', abort, { once: true });
    });
  } finally {
    db.close();
  }
}

export function saveDownloadedLesson(lesson: DownloadedLesson, signal: AbortSignal): Promise<IDBValidKey> {
  if (legacyOfflineRetired()) {
    const scope = accountScope(lesson.owner);
    if (!scope) return Promise.reject(new DOMException('Account changed', 'AbortError'));
    return withVaultLock(scope, accountGroup, async () => {
      const { audio, ...info } = lesson;
      const entries = (await accountIndex(scope)).filter(entry => entry.textId !== lesson.textId);
      entries.push({ ...info, mediaType: audio.type });
      const bytes = await audio.arrayBuffer();
      await writeVaultRecords(scope, accountGroup, [
        [String(lesson.textId), bytes],
        [indexId, encoder.encode(JSON.stringify(entries))],
      ], signal);
      return lesson.textId;
    });
  }
  return withStore('readwrite', store => {
    if (readOfflineAccount()?.id !== lesson.owner) throw new DOMException('Account changed', 'AbortError');
    return store.put(lesson);
  }, signal);
}

export function getDownloadedLesson(owner: string, textId: number): Promise<DownloadedLesson | undefined> {
  if (legacyOfflineRetired()) {
    const scope = accountScope(owner);
    if (!scope) return Promise.resolve(undefined);
    return withVaultLock(scope, accountGroup, async () => {
      const entry = (await accountIndex(scope)).find(item => item.textId === textId);
      if (!entry) return;
      const audio = await readVaultBytes(scope, accountGroup, String(textId));
      if (audio) return { ...entry, audio: new Blob([audio], { type: entry.mediaType }) };
    });
  }
  return withStore('readonly', store => store.get([owner, textId]));
}

export function listDownloadedLessons(owner: string): Promise<DownloadedLessonSummary[]> {
  if (legacyOfflineRetired()) {
    const scope = accountScope(owner);
    return scope ? accountIndex(scope) : Promise.resolve([]);
  }
  return withStore('readonly', store => store.index('owner').getAll(owner));
}

export function removeDownloadedLesson(owner: string, textId: number): Promise<undefined> {
  if (legacyOfflineRetired()) {
    const scope = accountScope(owner);
    if (!scope) return Promise.resolve(undefined);
    return withVaultLock(scope, accountGroup, async () => {
      const entries = (await accountIndex(scope)).filter(entry => entry.textId !== textId);
      await writeVaultRecords(scope, accountGroup, [[String(textId), undefined], [indexId, encoder.encode(JSON.stringify(entries))]]);
      await clearAccountLessonPosition(owner, textId).catch(() => undefined);
      return undefined;
    });
  }
  return withStore('readwrite', store => store.delete([owner, textId]));
}

export function clearDownloadedLessons(owner: string): Promise<undefined> {
  const keys = IDBKeyRange.bound([owner, 0], [owner, Number.MAX_SAFE_INTEGER]);
  return withStore('readwrite', store => store.delete(keys));
}

export function clearAllDownloadedLessons(): Promise<undefined> {
  return withStore('readwrite', store => store.clear());
}
