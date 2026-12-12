import { isMultiUser, modeKey, privateStorage } from './accountSession';
export type StorageWrapper = {
  getItem: (key: string) => string | null;
  setItem: (key: string, value: string) => boolean;
  removeItem: (key: string) => boolean;
  clear: () => boolean;
};

// A storage utility that works across platforms
const storage: StorageWrapper = {
  getItem: (key) => {
    try {
      return privateStorage.getItem(key);
    } catch (error) {
      console.error(`Error getting item ${key}:`, error);
      return null;
    }
  },

  setItem: (key, value) => {
    try {
      privateStorage.setItem(key, value);
      return true;
    } catch (error) {
      console.error(`Error setting item ${key}:`, error);
      return false;
    }
  },

  removeItem: (key) => {
    try {
      privateStorage.removeItem(key);
      return true;
    } catch (error) {
      console.error(`Error removing item ${key}:`, error);
      return false;
    }
  },

  clear: () => {
    try {
      if (isMultiUser()) return false;
      localStorage.clear();
      return true;
    } catch (error) {
      console.error('Error clearing storage:', error);
      return false;
    }
  }
};

export default storage;

export const safeLocalStorageSetItem = storage.setItem;

export const LAST_AUTH_USER_KEY = 'linguaReadLastAuthUserId';
export const OFFLINE_ACCOUNT_KEY = 'linguaReadOfflineAccount';
export const SIGNED_OUT_KEY = 'linguaReadSignedOut';

type OfflineAccount = { id: string; localMode: boolean };

export function readOfflineAccount(): OfflineAccount | null {
  if (isLocallySignedOut()) return null;
  try {
    const account = JSON.parse(storage.getItem(OFFLINE_ACCOUNT_KEY) ?? 'null') as OfflineAccount | null;
    return account?.id && account.id === storage.getItem(LAST_AUTH_USER_KEY) ? account : null;
  } catch {
    return null;
  }
}

export function rememberOfflineAccount(id: string, localMode: boolean): void {
  if (isMultiUser()) return;
  storage.setItem(modeKey, 'legacy-owner');
  storage.removeItem(SIGNED_OUT_KEY);
  storage.setItem(OFFLINE_ACCOUNT_KEY, JSON.stringify({ id, localMode }));
}

export function forgetOfflineAccount(): void {
  storage.removeItem(OFFLINE_ACCOUNT_KEY);
}

export function markSignedOut(): void {
  storage.setItem(SIGNED_OUT_KEY, '1');
  forgetOfflineAccount();
}

export function isLocallySignedOut(): boolean {
  return storage.getItem(SIGNED_OUT_KEY) === '1';
}
