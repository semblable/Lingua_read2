import { legacyOfflineRetired } from './accountSession';

const positionPrefix = 'audioPos:';
const acknowledgementPrefix = `${positionPrefix}ack:`;
export const pendingDownloadPositionPrefix = `${positionPrefix}pending:`;
const acknowledgementKey = (key: string) => acknowledgementPrefix + key.slice(positionPrefix.length);

type AudioPosition = {
  position: number;
  trackId?: number | string | null;
  timestamp?: number;
  origin?: { owner: string; installation: string | null };
};

export function parseAudioPosition(raw: string): AudioPosition | undefined {
  try {
    const data = JSON.parse(raw) as AudioPosition | null;
    if (data && Number.isFinite(data.position) && data.position >= 0) return data;
  } catch { /* Keep malformed records available for recovery. */ }
}

export function readUnsyncedAudioPositions() {
  return Object.keys(localStorage).filter(key => key.startsWith(positionPrefix) && !key.startsWith(acknowledgementPrefix)).flatMap(key => {
    const raw = localStorage.getItem(key);
    if (raw === null) return [];
    if (!key.startsWith(pendingDownloadPositionPrefix) && localStorage.getItem(acknowledgementKey(key)) === raw) return [];
    return [[key, raw] as const];
  });
}

export function acknowledgeAudioPosition(key: string, raw: string): void {
  try {
    // An in-flight save must only acknowledge the snapshot it actually sent.
    if (legacyOfflineRetired() || localStorage.getItem(key) !== raw) return;
    if (parseAudioPosition(raw)) localStorage.setItem(acknowledgementKey(key), raw);
  } catch { /* Keep the original snapshot when storage is unavailable. */ }
}

export function acknowledgeSyncedAudioPosition(
  kind: 'book' | 'lesson',
  owner: string | undefined,
  id: number | string,
  position: number | null,
  trackId?: number | string | null
): void {
  if (position === null || legacyOfflineRetired()) return;
  try {
    const installation = localStorage.getItem('linguaReadLegacyInstallation');
    const keys = owner
      ? [`${positionPrefix}${kind}:${encodeURIComponent(owner)}:${id}`, `${positionPrefix}${kind}:${id}`]
      : [`${positionPrefix}${kind}:${id}`];
    for (const key of keys) {
      const raw = localStorage.getItem(key);
      if (raw === null) continue;
      const parsed = parseAudioPosition(raw);
      if (!parsed || parsed.position !== position) continue;
      if (kind === 'book' && trackId !== undefined && parsed.trackId !== trackId) continue;
      if (parsed.origin && ((owner && parsed.origin.owner !== owner) ||
          (parsed.origin.installation && parsed.origin.installation !== installation))) continue;
      acknowledgeAudioPosition(key, raw);
    }
  } catch { /* Keep the original snapshot when storage is unavailable. */ }
}

export function retireAcknowledgedAudioPositions(): void {
  for (const key of Object.keys(localStorage)) {
    if (!key.startsWith(acknowledgementPrefix)) continue;
    const positionKey = positionPrefix + key.slice(acknowledgementPrefix.length);
    const acknowledged = localStorage.getItem(key);
    if (acknowledged !== null && !positionKey.startsWith(pendingDownloadPositionPrefix) &&
        localStorage.getItem(positionKey) === acknowledged) {
      localStorage.removeItem(positionKey);
    }
    localStorage.removeItem(key);
  }
}
