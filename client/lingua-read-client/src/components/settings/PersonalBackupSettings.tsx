import { useContext, useEffect, useRef, useState } from 'react';
import { Alert, Button, Form } from 'react-bootstrap';
import { saveAs } from 'file-saver';
import { SettingsContext } from '../../contexts/SettingsContext';
import { accountAbortSignal, accountHeaders, checkSessionResponse, isOfflineAccountSession } from '../../utils/accountSession';
import { API_URL } from '../../utils/api/client';
import { subscribeOfflineEvent } from '../../utils/offline/events';
import { captureAccountOffline, hasLockedAccountOfflinePending } from '../../utils/offline/accountOffline';
import { useOfflineVaultRevision } from '../../hooks/useOfflineVaultRevision';
import { pending } from '../../utils/offline/syncQueue';

type Preview = {
  previewId: string | null;
  expiresAt: string | null;
  counts: Record<string, number>;
  languages: string[];
  mediaFiles: number;
  mediaBytes: number;
  blockers: string[];
};

type SavePicker = (options: {
  suggestedName: string;
  types: { description: string; accept: Record<string, string[]> }[];
}) => Promise<{ createWritable: () => Promise<WritableStream<Uint8Array>> }>;

const MiB = 1024 ** 2;
const GiB = 1024 ** 3;
const archiveLimit = 8 * GiB;
const savePicker = typeof window === 'undefined' ? undefined :
  (window as Window & { showSaveFilePicker?: SavePicker }).showSaveFilePicker?.bind(window);
const previewCounts = [
  ['Book', 'Books'],
  ['Text', 'Texts and lessons'],
  ['Word', 'Vocabulary entries'],
  ['SrsCardReview', 'Study cards'],
  ['SrsReviewLog', 'Reviews'],
  ['TextBookmark', 'Bookmarks'],
] as const;

async function send(path: string, method: 'GET' | 'POST', body?: BodyInit, contentType?: string) {
  const headers = {
    ...accountHeaders(true),
    'X-Requested-With': 'XMLHttpRequest',
    ...(contentType ? { 'Content-Type': contentType } : {}),
  };
  const response = await fetch(`${API_URL}/personal-backup${path}`, {
    method, headers, body, credentials: 'include', cache: 'no-store', signal: accountAbortSignal(),
  });
  const error = response.ok ? undefined : await response.json().catch(() => undefined);
  checkSessionResponse(response.status, error);
  if (!response.ok) {
    if (response.status === 413) throw new Error('This archive exceeds the server’s upload limit.');
    throw new Error(error?.message ?? 'Could not process the personal backup. Try again.');
  }
  return response;
}

async function saveDownload() {
  const name = `linguaread-personal-backup-${new Date().toISOString().slice(0, 10)}.zip`;
  // The file picker must open during the click to retain browser user activation.
  const handle = savePicker && await savePicker({
    suggestedName: name,
    types: [{ description: 'LinguaRead personal backup', accept: { 'application/zip': ['.zip'] } }],
  });
  const response = await send('', 'GET');
  if (handle && response.body) {
    const destination = await handle.createWritable();
    await response.body.pipeTo(destination, { signal: accountAbortSignal() });
    return;
  }
  if (Number(response.headers.get('Content-Length')) >= 2 * GiB) {
    await response.body?.cancel();
    throw new Error('Use Chrome or Edge to save a backup of this size directly to disk.');
  }
  const blob = await response.blob();
  checkSessionResponse(response.status);
  saveAs(blob, name);
}

export default function PersonalBackupSettings() {
  const { refetchSettings } = useContext(SettingsContext);
  const vaultRevision = useOfflineVaultRevision();
  const [file, setFile] = useState<File>();
  const [queued, setQueued] = useState(0);
  const [lockedPending, setLockedPending] = useState(false);
  const [preview, setPreview] = useState<Preview>();
  const [confirmed, setConfirmed] = useState(false);
  const [busy, setBusy] = useState<'download' | 'preview' | 'restore'>();
  const [error, setError] = useState('');
  const [restored, setRestored] = useState(false);
  const fileInput = useRef<HTMLInputElement>(null);
  const offline = isOfflineAccountSession();

  useEffect(() => {
    let active = true;
    const readQueue = () => {
      if (captureAccountOffline()) {
        if (active) setLockedPending(false);
        void pending().then(count => { if (active) setQueued(count); }, () => undefined);
      } else {
        if (active) setQueued(0);
        void hasLockedAccountOfflinePending().then(value => { if (active) setLockedPending(value); }, () => undefined);
      }
    };
    readQueue();
    const unsubscribe = subscribeOfflineEvent('sync-complete', readQueue);
    return () => { active = false; unsubscribe(); };
  }, [vaultRevision]);

  const download = async () => {
    setBusy('download');
    setError('');
    try { await saveDownload(); }
    catch (failure) {
      if (!(failure instanceof DOMException && failure.name === 'AbortError'))
        setError(failure instanceof Error ? failure.message : 'Could not download the personal backup.');
    } finally { setBusy(undefined); }
  };

  const inspect = async () => {
    if (!file) return;
    setBusy('preview');
    setError('');
    setPreview(undefined);
    setConfirmed(false);
    try {
      const response = await send('/preview', 'POST', file, 'application/zip');
      setPreview(await response.json() as Preview);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : 'Could not preview the personal backup.');
    } finally { setBusy(undefined); }
  };

  const restore = async () => {
    if (!preview?.previewId || !confirmed) return;
    setBusy('restore');
    setError('');
    try {
      await send('/restore', 'POST', JSON.stringify({ previewId: preview.previewId, confirmRestore: true }), 'application/json');
      setRestored(true);
      setPreview(undefined);
      setFile(undefined);
      setConfirmed(false);
      if (fileInput.current) fileInput.current.value = '';
      void refetchSettings().catch(() => undefined);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : 'Could not restore the personal backup.');
    } finally { setBusy(undefined); }
  };

  return <section className="settings-control-group" aria-labelledby="personal-backup-heading">
    <h3 id="personal-backup-heading" className="settings-subheading mb-2">Personal backup</h3>
    <p className="text-muted small mb-2">
      A ZIP archive includes your synced library and its media, vocabulary, reviews, reading and listening progress, and study preferences.
      RSS news feed subscriptions, Hardcover links, and AI/translation provider keys and settings are excluded — configure them again after restoring.
      Sync pending work on your devices before backing up.
    </p>
    <p className="text-muted small mb-2">
      Archives can be up to 8 GiB, subject to your server’s limit.
      {' '}Restores also require at most 512 MiB of images and enough audio quota on the destination.
      Keep your original account until you’ve verified the restore.
      {!savePicker && ' Use Chrome or Edge for direct-to-disk downloads of 2 GiB or more.'}
    </p>
    {offline && <Alert variant="info">Reconnect and sign in to use personal backups.</Alert>}
    {queued > 0 && <Alert variant="warning">
      {queued === 1 ? 'One change is' : `${queued} changes are`} waiting to sync in this browser.
    </Alert>}
    {lockedPending && <Alert variant="warning">
      Offline study is locked and has unsynced changes in this browser. Go to Settings → Offline study and unlock it before backing up.
    </Alert>}
    {error && <Alert variant="danger">{error}</Alert>}
    {restored && <Alert variant="success">Your personal backup was restored into this account.</Alert>}
    <Button size="sm" variant="secondary" disabled={!!busy || offline} onClick={() => void download()}>
      {busy === 'download' ? 'Preparing backup…' : 'Download my backup'}
    </Button>

    <h4 className="settings-subheading mt-4 mb-2">Restore my backup</h4>
    <p className="text-muted small mb-2">
      Sign in to an empty account with matching language presets. Preview the archive before restoring it.
    </p>
    <Form.Group controlId="personal-backup-file" className="mb-2">
      <Form.Label className="small">Personal backup file (.zip)</Form.Label>
      <Form.Control ref={fileInput} type="file" accept=".zip,application/zip" size="sm" disabled={!!busy || offline}
        onChange={event => {
          const next = (event.target as HTMLInputElement).files?.[0];
          setPreview(undefined);
          setConfirmed(false);
          setRestored(false);
          setError(next && next.size > archiveLimit ? 'This archive is larger than 8 GiB.' : '');
          setFile(next && next.size <= archiveLimit ? next : undefined);
        }} />
    </Form.Group>
    <Button size="sm" variant="outline-secondary" disabled={!file || !!busy || offline} onClick={() => void inspect()}>
      {busy === 'preview' ? 'Uploading and checking backup…' : 'Preview backup'}
    </Button>
    {preview && <div className="mt-3" aria-live="polite">
      <ul className="small mb-2">
        {previewCounts.map(([name, label]) => <li key={name}>{label} {preview.counts[name]?.toLocaleString() ?? '0'}</li>)}
        <li>Media files {preview.mediaFiles.toLocaleString()} ({(preview.mediaBytes / MiB).toLocaleString(undefined, { maximumFractionDigits: 2 })} MiB)</li>
        {preview.languages.length > 0 && <li>Language presets {preview.languages.join(', ')}</li>}
      </ul>
      {preview.blockers.map(blocker => <Alert key={blocker} variant="warning">{blocker}</Alert>)}
      {preview.previewId && <>
        <Form.Check id="confirm-personal-backup" className="mb-2"
          label="Restore this backup and apply its study preferences to the empty account I’m signed in to."
          checked={confirmed} disabled={!!busy || offline} onChange={event => setConfirmed(event.target.checked)} />
        <Button size="sm" variant="primary" disabled={!confirmed || !!busy || offline} onClick={() => void restore()}>
          {busy === 'restore' ? 'Restoring backup…' : 'Restore into this account'}
        </Button>
      </>}
    </div>}
  </section>;
}
