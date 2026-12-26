import { useSyncExternalStore } from 'react';
import { offlineVaultRevision, subscribeOfflineVault } from '../utils/offline/accountOffline';

export const useOfflineVaultRevision = () => useSyncExternalStore(subscribeOfflineVault, offlineVaultRevision);
