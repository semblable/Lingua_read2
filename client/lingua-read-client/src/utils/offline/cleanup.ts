import { clearAll } from './syncQueue';
import { clearCachedBookmarks } from '../bookmarks';
import { clearCachedSentenceProgress } from '../sentenceProgress';
import { clearLanguageVocabularyCache } from '../readerLanguageVocabularyCache';
import { notifyOfflineEvent } from './events';
import storage, { forgetOfflineAccount, LAST_AUTH_USER_KEY } from '../storage';
import { clearAllDownloadedLessons, clearDownloadedLessons } from './audioLessons';
import { legacyOfflineRetired } from '../accountSession';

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
      // The service worker's precache contains the public app shell and build assets.
      await Promise.all(names.filter(n => n.startsWith('lr-')).map(n => caches.delete(n).catch(() => undefined)));
    }
  } catch {
    /* swallow — best effort */
  }
}

/** Explicit logout discards queued mutations; session expiry must preserve them. */
export async function clearOfflineState(owner = storage.getItem(LAST_AUTH_USER_KEY)): Promise<void> {
  // Invalidate pending reader coordinators before awaiting cache/queue cleanup.
  // Late failures must not enqueue work into a subsequent user's session.
  notifyOfflineEvent('session-ended');
  if (legacyOfflineRetired()) return;
  forgetOfflineAccount();
  storage.removeItem(LAST_AUTH_USER_KEY);
  try {
    const positionKeys = Object.keys(localStorage).filter(key => key.startsWith('audioPos:'));
    positionKeys.forEach(key => storage.removeItem(key));
  } catch { /* Best effort. */ }
  await Promise.all([
    clearOfflineCaches(),
    (owner ? clearDownloadedLessons(owner) : clearAllDownloadedLessons()).catch(() => undefined),
    clearAll().catch(() => {
      /* swallow — best effort */
    }),
  ]);
}
