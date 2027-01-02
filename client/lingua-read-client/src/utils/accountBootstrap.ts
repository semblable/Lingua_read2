import { bindAccount, credentialsChangedEvent, lockedContext, modeKey, sessionEvent, type AccountStatus } from './accountSession';
import { hasGrant } from './accountLinks';
import { preserveLegacyBrowserWork, readLegacyBrowserWork } from './legacyBrowserWork';
import { clearAllDownloadedLessons } from './offline/audioLessons';
import { OFFLINE_ACCOUNT_KEY } from './storage';
import { readUnsyncedAudioPositions, retireAcknowledgedAudioPositions } from './legacyAudioPositions';
import { noteVerifiedOfflineAccount, offlineLeaseKey, resumeDeviceStudy } from './offline/accountOffline';

const PUBLIC_ASSET_CACHES = new Set(['lr-chinese-dictionary-v1', 'lr-thai-dict-v1', 'lr-reader-fonts']);
const RETAINED_MULTI_USER_KEYS = new Set([modeKey, sessionEvent, credentialsChangedEvent, lockedContext, offlineLeaseKey]);

const accountSafeWorker = (worker: ServiceWorker | null | undefined) =>
  !!worker && new URL(worker.scriptURL).pathname === '/lingua-read-sw.js';

function clearRetiredLegacyStorage() {
  try {
    for (const key of Object.keys(localStorage)) {
      if (!RETAINED_MULTI_USER_KEYS.has(key)) {
        localStorage.removeItem(key);
      }
    }
  } catch { /* ignore blocked storage */ }
  try {
    sessionStorage.clear();
  } catch { /* ignore blocked storage */ }
}

// No general ownership metadata exists on the original IndexedDB queue. Leave
// ambiguous work untouched and keep this browser out of shared use until the
// owner has recovered it. In particular do not call clearOfflineState here.
export async function prepareAccountBrowser(account: AccountStatus) {
  const generation = () => JSON.stringify([localStorage.getItem(sessionEvent), localStorage.getItem(credentialsChangedEvent)]);
  const initial = generation();
  const checkSession = () => {
    if (initial !== generation()) throw new Error('Your session changed. Reload to continue.');
  };
  let modeWritten = false;
  let wasAccountBrowser = false;
  try { localStorage.removeItem(OFFLINE_ACCOUNT_KEY); } catch { /* ignore */ }
  try {
    wasAccountBrowser = localStorage.getItem(modeKey) === account.accountMode;
    localStorage.setItem(modeKey, account.accountMode);
    modeWritten = true;
  } catch { /* Preserve or inspect legacy work before failing on quota/blocked storage. */ }
  if ('serviceWorker' in navigator) {
    const registration = await navigator.serviceWorker.getRegistration('/');
    const compatible = (entry?: ServiceWorkerRegistration) => wasAccountBrowser &&
      accountSafeWorker(entry?.active ?? entry?.waiting ?? entry?.installing);
    if (registration && new URL(registration.scope).pathname === '/' && !compatible(registration)) {
      await registration.unregister();
    }
    if (navigator.serviceWorker.controller && (!compatible(registration) || !accountSafeWorker(navigator.serviceWorker.controller))) {
      if (registration && !hasGrant()) window.location.reload();
      throw new Error(hasGrant()
        ? 'Close all LinguaRead tabs and reopen your account link to finish updating.'
        : 'Close all LinguaRead tabs and reopen this page to finish updating.');
    }
    const remaining = await navigator.serviceWorker.getRegistration('/');
    if (remaining && !compatible(remaining)) {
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
    const isRetiredCache = (name: string) => name.startsWith('lr-') && !PUBLIC_ASSET_CACHES.has(name);
    const names = await caches.keys();
    await Promise.all(names.filter(isRetiredCache).map(name => caches.delete(name)));
    if ((await caches.keys()).some(isRetiredCache)) throw new Error('Unable to retire old reader caches.');
  }
  checkSession();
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
  checkSession();
  retireAcknowledgedAudioPositions();
  clearRetiredLegacyStorage();
  if (!modeWritten) localStorage.setItem(modeKey, account.accountMode);
  noteVerifiedOfflineAccount(account);
  bindAccount(account);
  // A browser storage problem must not block online sign-in.
  await resumeDeviceStudy().catch(() => undefined);
}
