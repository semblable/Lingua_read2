import React, { useState } from 'react';
import { Alert, Button } from 'react-bootstrap';
import { normalizeAuthUserId, useAuthStore, verifySyncSession } from '../utils/store';
import { migrateLegacyBookmarks } from '../utils/bookmarkSync';
import { readLegacyBrowserWork } from '../utils/legacyBrowserWork';
import { acknowledgeAudioPosition, parseAudioPosition, pendingDownloadPositionPrefix } from '../utils/legacyAudioPositions';
import { productionSyncHandlers } from '../utils/offline/handlers';
import { drain } from '../utils/offline/syncQueue';
import { pendingDownloadPositions } from '../utils/offline/downloadProgress';
import { getAudiobookProgress, getAudioLessonProgress, updateAudiobookProgress, updateAudioLessonProgress } from '../utils/api/audiobook';
import { offlineSessionRevision } from '../utils/offline/events';

const savedProgressMessage = /^(Audiobook|Audio lesson) progress (?:updated successfully(?: \(recovered from race condition\))?|is older than stored value; ignored)\.$/;

async function verifySavedAudioPositions(positions: Awaited<ReturnType<typeof readLegacyBrowserWork>>['positions'], owner: string) {
  const session = offlineSessionRevision();
  const installation = localStorage.getItem('linguaReadLegacyInstallation');
  for (const [key, raw] of positions) {
    if (session !== offlineSessionRevision()) return;
    const position = parseAudioPosition(raw);
    const match = /^audioPos:(book|lesson):(?:([^:]+):)?([1-9]\d*)$/.exec(key);
    if (!position || !match) continue;
    const [, kind, encodedOwner, id] = match;
    if ((encodedOwner && encodedOwner !== encodeURIComponent(owner)) ||
        (position.origin && (position.origin.owner !== owner ||
          (position.origin.installation && position.origin.installation !== installation)))) continue;

    let statusError: number | undefined;
    let resolved = false;
    try {
      if (kind === 'book') {
        const progress = await getAudiobookProgress(id);
        const serverNewer = position.timestamp != null && !!progress?.updatedAt &&
          Date.parse(progress.updatedAt) >= position.timestamp;
        if ((progress?.currentAudiobookPosition === position.position && progress?.currentAudiobookTrackId === position.trackId) ||
            serverNewer) {
          resolved = true;
        } else if (position.timestamp != null && position.trackId !== undefined) {
          const updated = await updateAudiobookProgress(id, {
            currentAudiobookTrackId: typeof position.trackId === 'number' ? position.trackId : null,
            currentAudiobookPosition: position.position,
          }, { clientUpdatedAt: new Date(position.timestamp).toISOString() });
          const msg = (updated as { message?: unknown } | null)?.message;
          if (typeof msg === 'string' && savedProgressMessage.test(msg)) resolved = true;
        }
      } else {
        const progress = await getAudioLessonProgress(id);
        const serverNewer = position.timestamp != null && !!progress?.updatedAt &&
          Date.parse(progress.updatedAt) >= position.timestamp;
        if (progress?.currentPosition === position.position || serverNewer) {
          resolved = true;
        } else if (position.timestamp != null) {
          const updated = await updateAudioLessonProgress(id, {
            currentPosition: position.position,
          }, { clientUpdatedAt: new Date(position.timestamp).toISOString() });
          const msg = (updated as { message?: unknown } | null)?.message;
          if (typeof msg === 'string' && savedProgressMessage.test(msg)) resolved = true;
        }
      }
    } catch (err) {
      statusError = (err as { status?: number } | null)?.status;
      if (statusError === 404) resolved = true;
    }
    if (session === offlineSessionRevision() && resolved) acknowledgeAudioPosition(key, raw);
  }
}

export function BrowserPreparation() {
  const [busy, setBusy] = useState(false);
  const [report, setReport] = useState('');
  async function check(sync: boolean) {
    setBusy(true);
    try {
      let work = await readLegacyBrowserWork();
      if (work.malformedBookmarks) throw new Error('Invalid bookmark storage');
      let failed = false;
      if (sync) {
        if (!await verifySyncSession()) throw new Error();
        await migrateLegacyBookmarks();
        const owner = normalizeAuthUserId(useAuthStore.getState().user?.id);
        if (owner) {
          const session = offlineSessionRevision();
          for (const progress of pendingDownloadPositions(owner)) {
            if (session !== offlineSessionRevision()) return;
            await updateAudioLessonProgress(progress.textId, { currentPosition: progress.position }, {
              downloadOwner: owner,
              clientUpdatedAt: progress.clientUpdatedAt,
            });
          }
        }
        const result = await drain(productionSyncHandlers);
        failed = result.failed > 0 || !!result.authRequired;
        work = await readLegacyBrowserWork();
        if (owner && normalizeAuthUserId(useAuthStore.getState().user?.id) === owner) {
          await verifySavedAudioPositions(work.positions, owner);
        }
        work = await readLegacyBrowserWork();
        if (work.malformedBookmarks) throw new Error('Invalid bookmark storage');
      }
      const { queue, bookmarkCount, positions } = work;
      const conflicts = queue.filter(op => op.conflictingWord).length;
      const downloads = positions.filter(([key]) => key.startsWith(pendingDownloadPositionPrefix)).length;
      const counts = [queue.length + ' pending edits', conflicts + ' conflicts', bookmarkCount + ' local bookmarks',
        downloads + ' pending download positions', (positions.length - downloads) + ' unconfirmed listening positions'].join(', ');
      setReport(counts + '. ' + (failed || queue.length || bookmarkCount || positions.length
        ? 'Postpone conversion. Resolve conflicts and finish syncing in this browser.'
        : 'No pending items found here. Verify recent changes on the server and check every other browser separately.'));
    } catch {
      setReport('Unable to verify this browser. Reconnect and retry before conversion.');
    } finally { setBusy(false); }
  }
  return <section className="mb-4">
    <h3 className="h5">Prepare this browser for multiple users</h3>
    <p>Sync every browser before conversion. Verify your bookmarks, recent edits and listening positions online.
      Keep this browser’s data intact if anything is missing.</p>
    <p>After conversion, your library and audio stay with your account. Enable offline study on each device
      and download lessons again. Review your integrations before restarting scheduled tasks.
      Use personal backups in Settings. Only the host can restore the whole installation.</p>
    <Button disabled={busy} onClick={() => void check(false)}>Check this browser</Button>{' '}
    <Button variant="outline-primary" disabled={busy} onClick={() => void check(true)}>Sync and check again</Button>
    {report && <Alert role="status" className="mt-2">{report}</Alert>}
  </section>;
}
