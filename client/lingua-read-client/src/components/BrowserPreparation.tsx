import React, { useState } from 'react';
import { Alert, Button } from 'react-bootstrap';
import { verifySyncSession } from '../utils/store';
import { getAllCachedBookmarks, isLegacyBookmarkImportDone } from '../utils/bookmarks';
import { migrateLegacyBookmarks } from '../utils/bookmarkSync';
import { productionSyncHandlers } from '../utils/offline/handlers';
import { drain, readLegacyQueue } from '../utils/offline/syncQueue';

export function BrowserPreparation() {
  const [busy, setBusy] = useState(false);
  const [report, setReport] = useState('');
  async function check(sync: boolean) {
    setBusy(true);
    try {
      let failed = false;
      if (sync) {
        if (!await verifySyncSession()) throw new Error();
        await migrateLegacyBookmarks();
        const result = await drain(productionSyncHandlers);
        failed = result.failed > 0 || !!result.authRequired;
      }
      const queue = await readLegacyQueue();
      const conflicts = queue.filter(op => op.conflictingWord).length;
      const bookmarks = isLegacyBookmarkImportDone() ? 0 : getAllCachedBookmarks()
        .reduce((n, entry) => n + entry.sentenceIndices.length, 0);
      const positions = Object.keys(localStorage).filter(key => key.startsWith('audioPos:pending:')).length;
      const counts = [queue.length + ' pending edits', conflicts + ' conflicts', bookmarks + ' local bookmarks',
        positions + ' pending download positions'].join(', ');
      setReport(counts + '. ' + (failed || queue.length || bookmarks || positions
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
