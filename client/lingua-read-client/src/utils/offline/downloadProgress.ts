import storage from '../storage';
import { legacyOfflineRetired } from '../accountSession';

const pendingPrefix = (owner: string) => `audioPos:pending:${encodeURIComponent(owner)}:`;

type DownloadPosition = { position: number; clientUpdatedAt: string };

export function rememberDownloadPosition(owner: string, textId: number | string, progress: DownloadPosition): void {
  if (legacyOfflineRetired()) return;
  storage.setItem(pendingPrefix(owner) + textId, JSON.stringify(progress));
}

export function pendingDownloadPositions(owner: string) {
  if (legacyOfflineRetired()) return [];
  const prefix = pendingPrefix(owner);
  try {
    return Object.keys(localStorage).filter(key => key.startsWith(prefix)).flatMap(key => {
      try {
        const progress = JSON.parse(localStorage.getItem(key) ?? 'null') as DownloadPosition | null;
        const textId = Number(key.slice(prefix.length));
        if (progress && Number.isSafeInteger(textId) && textId > 0 && Number.isFinite(progress.position) &&
            progress.position >= 0 && Number.isFinite(Date.parse(progress.clientUpdatedAt))) {
          return [{ ...progress, textId }];
        }
      } catch { /* Skip corrupted records. */ }
      return [];
    });
  } catch {
    return [];
  }
}

export function acknowledgeDownloadPosition(owner: string, textId: number | string, timestamp: string): void {
  if (legacyOfflineRetired()) return;
  const key = pendingPrefix(owner) + textId;
  try {
    const pending = JSON.parse(storage.getItem(key) ?? 'null') as DownloadPosition | null;
    if (pending && Date.parse(pending.clientUpdatedAt) <= Date.parse(timestamp)) storage.removeItem(key);
  } catch { /* Leave the local copy for another attempt. */ }
}
