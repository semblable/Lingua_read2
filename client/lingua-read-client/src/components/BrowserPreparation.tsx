import React, { useState } from 'react';
import { Alert, Button } from 'react-bootstrap';
import { normalizeAuthUserId, useAuthStore, verifySyncSession } from '../utils/store';
import { migrateLegacyBookmarks } from '../utils/bookmarkSync';
import { readLegacyBrowserWork } from '../utils/legacyBrowserWork';
import { productionSyncHandlers } from '../utils/offline/handlers';
import { drain } from '../utils/offline/syncQueue';
import { pendingDownloadPositions } from '../utils/offline/downloadProgress';
import { updateAudioLessonProgress } from '../utils/api/audiobook';
import { offlineSessionRevision } from '../utils/offline/events';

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
        if (work.malformedBookmarks) throw new Error('Invalid bookmark storage');
      }
      const { queue, bookmarkCount, positions } = work;
      const conflicts = queue.filter(op => op.conflictingWord).length;
      const counts = [queue.length + ' pending edits', conflicts + ' conflicts', bookmarkCount + ' local bookmarks',
        positions.length + ' pending download positions'].join(', ');
      setReport(counts + '. ' + (failed || queue.length || bookmarkCount || positions.length
        ? 'Postpone conversion. Resolve conflicts and finish syncing in this browser.'
        : 'No pending items found here. Verify recent changes on the server and check every other browser separately.'));
    } catch {
      setReport('Unable to verify this browser. Reconnect and retry before conversion.');
    } finally { setBusy(false); }
  }
  return <section className="mb-4">
    <h3 className="h5">Prepare this browser for multiple users</h3>
    <p>Check each browser before the host converts this library. Offline study, audio, integrations and in-app recovery will be unavailable after conversion.</p>
    <Button disabled={busy} onClick={() => void check(false)}>Check this browser</Button>{' '}
    <Button variant="outline-primary" disabled={busy} onClick={() => void check(true)}>Sync and check again</Button>
    {report && <Alert role="status" className="mt-2">{report}</Alert>}
  </section>;
}
