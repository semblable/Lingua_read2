import { readLegacyQueue } from './offline/syncQueue';

export async function readLegacyBrowserWork() {
  const queue = await readLegacyQueue();
  const positions = Object.keys(localStorage).filter(key => key.startsWith('audioPos:pending:'))
    .map(key => [key, localStorage.getItem(key)] as const);
  const imported = localStorage.getItem('linguaReadBookmarksImported') === '1';
  const bookmarks = imported ? null : localStorage.getItem('linguaReadBookmarks');
  const bookmarkAnchors = imported ? null : localStorage.getItem('linguaReadLastBookmark');
  let bookmarkCount = 0;
  let malformedBookmarks = false;
  try {
    const parsed: unknown = JSON.parse(bookmarks ?? '{}');
    const anchors: unknown = JSON.parse(bookmarkAnchors ?? '{}');
    if (!isRecord(parsed) || !isRecord(anchors)) throw new Error('Invalid bookmark storage');
    for (const [id, indices] of Object.entries(parsed)) {
      if (!Number.isSafeInteger(Number(id)) || Number(id) <= 0 || !Array.isArray(indices) ||
          indices.some(index => !Number.isSafeInteger(index) || index < 0)) throw new Error('Invalid bookmarks');
      bookmarkCount += indices.length;
    }
    if (Object.entries(anchors).some(([id, index]) => typeof index !== 'number' ||
      !Array.isArray(parsed[id]) || !parsed[id].includes(index))) throw new Error('Invalid bookmark anchors');
  } catch {
    malformedBookmarks = true;
  }
  return { queue, positions, bookmarks, bookmarkAnchors, bookmarkCount, malformedBookmarks };
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return !!value && typeof value === 'object' && !Array.isArray(value);
}

// Store a verified copy outside of the legacy queue. Originals remain intact
// until the host can recover them against the matching legacy installation.
export async function preserveLegacyBrowserWork(work: Awaited<ReturnType<typeof readLegacyBrowserWork>>) {
  const { queue, positions, bookmarks, bookmarkAnchors } = work;
  const snapshot = { queue, positions, bookmarks, bookmarkAnchors };
  const serialized = JSON.stringify(snapshot);
  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(serialized));
  const key = Array.from(new Uint8Array(digest), byte => byte.toString(16).padStart(2, '0')).join('');
  const db = await new Promise<IDBDatabase>((resolve, reject) => {
    const request = indexedDB.open('lingua-read-legacy-recovery', 1);
    let blocked = false;
    request.onupgradeneeded = () => request.result.createObjectStore('snapshots');
    request.onblocked = () => {
      blocked = true;
      reject(new Error('Close other LinguaRead tabs and retry browser recovery.'));
    };
    request.onerror = () => reject(request.error);
    request.onsuccess = () => {
      if (blocked) request.result.close();
      else resolve(request.result);
    };
  });
  try {
    await new Promise<void>((resolve, reject) => {
      const tx = db.transaction('snapshots', 'readwrite');
      tx.oncomplete = () => resolve();
      tx.onabort = () => reject(tx.error ?? new Error('Unable to verify the recovery copy.'));
      const store = tx.objectStore('snapshots');
      store.put(snapshot, key);
      const check = store.get(key);
      check.onsuccess = () => { if (JSON.stringify(check.result) !== serialized) tx.abort(); };
    });
  } finally {
    db.close();
  }
}
