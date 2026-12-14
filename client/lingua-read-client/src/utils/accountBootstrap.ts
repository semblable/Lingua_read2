import { bindAccount, modeKey, lockedContext, type AccountStatus } from './accountSession';
import { preserveLegacyBrowserWork, readLegacyBrowserWork } from './legacyBrowserWork';
import { clearAllDownloadedLessons } from './offline/audioLessons';
import { OFFLINE_ACCOUNT_KEY } from './storage';
import { readUnsyncedAudioPositions, retireAcknowledgedAudioPositions } from './legacyAudioPositions';

const PUBLIC_DICTIONARY_CACHES = new Set(['lr-chinese-dictionary-v1', 'lr-thai-dict-v1']);
const RETIRED_LOCAL_KEYS = new Set([
  'cachedSettings',
  'linguaReadBookmarks',
  'linguaReadLastBookmark',
  'linguaReadBookmarksImported',
  'linguaReadLastAuthUserId',
  'linguaReadTtsVoices',
  'linguaReadSignedOut',
  'linguaReadLegacyInstallation'
]);

function clearRetiredLegacyStorage() {
  try {
    for (const key of Object.keys(localStorage)) {
      if (RETIRED_LOCAL_KEYS.has(key) ||
          key.startsWith('linguaReadSentenceProgress:') ||
          key.startsWith('language-focus:')) {
        localStorage.removeItem(key);
      }
    }
  } catch { /* ignore blocked storage */ }
  try {
    for (const key of Object.keys(sessionStorage)) {
      if (key.startsWith('lesson-study:')) {
        sessionStorage.removeItem(key);
      }
    }
  } catch { /* ignore blocked storage */ }
}

// No general ownership metadata exists on the original IndexedDB queue. Leave
// ambiguous work untouched and keep this browser out of shared use until the
// owner has recovered it. In particular do not call clearOfflineState here.
export async function prepareAccountBrowser(account: AccountStatus) {
  localStorage.setItem(modeKey, account.accountMode);
  localStorage.removeItem(OFFLINE_ACCOUNT_KEY);
  if ('serviceWorker' in navigator) {
    const registration = await navigator.serviceWorker.getRegistration('/');
    if (registration && new URL(registration.scope).pathname === '/') {
      await registration.unregister();
    }
    if (navigator.serviceWorker.controller) {
      if (registration) window.location.reload();
      throw new Error('Close all LinguaRead tabs and reopen this page to finish updating.');
    }
    if (await navigator.serviceWorker.getRegistration('/')) {
      throw new Error('Close all LinguaRead tabs and reopen this page to finish updating.');
    }
  }
  if (typeof indexedDB === 'undefined') {
    throw new Error('Unable to verify browser storage. Enable storage or use a clean browser profile.');
  }
  const work = await readLegacyBrowserWork();
  const hasPendingWork = work.queue.length || work.bookmarkCount || work.malformedBookmarks || work.positions.length;
  if (hasPendingWork) await preserveLegacyBrowserWork(work);
  await clearAllDownloadedLessons();
  if ('caches' in window) {
    const isRetiredCache = (name: string) => name.startsWith('lr-') && !PUBLIC_DICTIONARY_CACHES.has(name);
    const names = await caches.keys();
    await Promise.all(names.filter(isRetiredCache).map(name => caches.delete(name)));
    if ((await caches.keys()).some(isRetiredCache)) throw new Error('Unable to retire old reader caches.');
  }
  const pendingLogout = localStorage.getItem(lockedContext);
  if (pendingLogout) {
    if (account.isAuthenticated && account.sessionContext === pendingLogout) {
      throw new Error('Sign-out could not be confirmed. Reconnect and retry sign-out.');
    }
    localStorage.removeItem(lockedContext);
  }
  // A legacy tab can finish writing a snapshot while workers and caches retire.
  const positions = readUnsyncedAudioPositions();
  const positionsChanged = JSON.stringify(positions) !== JSON.stringify(work.positions);
  if (positionsChanged && positions.length) await preserveLegacyBrowserWork({ ...work, positions });
  if (hasPendingWork || positions.length) {
    throw new Error('This browser contains unsynced work from legacy study. Keep its storage intact for owner recovery. Use another browser profile for now.');
  }
  retireAcknowledgedAudioPositions();
  clearRetiredLegacyStorage();
  bindAccount(account);
}
