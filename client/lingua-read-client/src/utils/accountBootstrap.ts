import { bindAccount, modeKey, lockedContext, type AccountStatus } from './accountSession';
import { readLegacyQueue } from './offline/syncQueue';
import { clearAllDownloadedLessons } from './offline/audioLessons';
import { OFFLINE_ACCOUNT_KEY } from './storage';

const PUBLIC_DICTIONARY_CACHES = new Set(['lr-chinese-dictionary-v1', 'lr-thai-dict-v1']);

function hasPendingLegacyBookmarks(raw: string | null): boolean {
  if (!raw) return false;
  try {
    const parsed: unknown = JSON.parse(raw);
    if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) return true;
    return Object.values(parsed as Record<string, unknown>).some(v => !Array.isArray(v) || v.length > 0);
  } catch {
    return true;
  }
}

// No general ownership metadata exists on the original IndexedDB queue. Leave
// ambiguous work untouched and keep this browser out of shared use until the
// owner has recovered it. In particular do not call clearOfflineState here.
export async function prepareAccountBrowser(account: AccountStatus) {
  localStorage.setItem(modeKey, account.accountMode);
  localStorage.removeItem(OFFLINE_ACCOUNT_KEY);
  if (account.sessionContext && localStorage.getItem(lockedContext) === account.sessionContext) {
    throw new Error('Sign-out could not be confirmed. Reconnect and retry sign-out.');
  }
  if ('serviceWorker' in navigator) {
    const registration = await navigator.serviceWorker.getRegistration('/');
    if (registration && new URL(registration.scope).pathname === '/') {
      await registration.unregister();
    }
    if (navigator.serviceWorker.controller) {
      if (registration) window.location.reload();
      throw new Error('Close all LinguaRead tabs and reopen this page to finish updating.');
    }
  }
  if (typeof indexedDB === 'undefined') {
    throw new Error('Unable to verify browser storage. Enable storage or use a clean browser profile.');
  }
  const pending = await readLegacyQueue();
  const bookmarks = localStorage.getItem('linguaReadBookmarks');
  if (pending.length || (hasPendingLegacyBookmarks(bookmarks) && localStorage.getItem('linguaReadBookmarksImported') !== '1')
      || Object.keys(localStorage).some(key => key.startsWith('audioPos:pending:'))) {
    throw new Error('This browser contains unsynced work from the previous installation. Keep its storage intact for owner recovery. Use another browser profile for now.');
  }
  await clearAllDownloadedLessons();
  if ('caches' in window) {
    const isRetiredCache = (name: string) => name.startsWith('lr-') && !PUBLIC_DICTIONARY_CACHES.has(name);
    const names = await caches.keys();
    await Promise.all(names.filter(isRetiredCache).map(name => caches.delete(name)));
    if ((await caches.keys()).some(isRetiredCache)) throw new Error('Unable to retire old reader caches.');
  }
  bindAccount(account);
}
