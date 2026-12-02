import { clearAll } from './syncQueue';
import { clearCachedBookmarks } from '../bookmarks';
import { clearCachedSentenceProgress } from '../sentenceProgress';
import { clearLanguageVocabularyCache } from '../readerLanguageVocabularyCache';
import { notifyOfflineEvent } from './events';
import storage, { LAST_AUTH_USER_KEY } from '../storage';

export { LAST_AUTH_USER_KEY };

/**
 * Wipe per-user service worker Cache Storage and local reader caches.
 * Session expiry retains the pending queue so work can sync after login.
 * Also called from useAuthStore.logout so a
 * subsequent user on the same browser doesn't inherit the previous user's
 * cached texts, book metadata, audio, bookmarks or queued mutations
 * (cross-user data leak).
 *
 * Best-effort: failures are swallowed so logout itself never blocks. The
 * caller is not expected to handle errors.
 */
export async function clearOfflineCaches(): Promise<void> {
  // Wipe in-memory reader caches synchronously before any async Cache Storage
  // awaits so an in-flight request sees the bumped generation immediately.
  clearLanguageVocabularyCache();
  // No-op until the one-time bookmark upload has run: before that the cache
  // is the only copy of those bookmarks.
  clearCachedBookmarks();
  clearCachedSentenceProgress();
  try {
    if (typeof caches !== 'undefined') {
      const names = await caches.keys();
      await Promise.all(names.map((n) => caches.delete(n).catch(() => undefined)));
    }
  } catch {
    /* swallow — best effort */
  }
}

/** Explicit logout discards queued mutations; session expiry must preserve them. */
export async function clearOfflineState(): Promise<void> {
  // Invalidate pending reader coordinators before awaiting cache/queue cleanup.
  // Late failures must not enqueue work into a subsequent user's session.
  notifyOfflineEvent('session-ended');
  storage.removeItem(LAST_AUTH_USER_KEY);
  await Promise.all([
    clearOfflineCaches(),
    clearAll().catch(() => {
      /* swallow — best effort */
    }),
  ]);
}
