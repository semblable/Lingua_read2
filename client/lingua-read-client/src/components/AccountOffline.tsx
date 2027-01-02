import { useEffect, useId, useLayoutEffect, useState } from 'react';
import { Alert, Button, Card, Form } from 'react-bootstrap';
import { Link } from 'react-router-dom';
import { accountSession, bindAccount, invalidateAccount, subscribeVaultLock, vaultLockedEvent } from '../utils/accountSession';
import { authStatus } from '../utils/api/auth';
import { cancelSpeech } from '../utils/browserTts';
import { SessionPortalContext } from '../contexts/SessionPortalContext';
import { useOfflineVaultRevision } from '../hooks/useOfflineVaultRevision';
import { pending } from '../utils/offline/syncQueue';
import {
  accountOfflineEnrollment, captureAccountOffline, disableOfflineAccess, noteVerifiedOfflineAccount, offlineNeedsPassphrase,
  offlineVaultSupported, openVerifiedOfflineVault, resetAccountOfflineVault, subscribeOfflineVault,
} from '../utils/offline/accountOffline';
import { unlockDisconnectedAccount } from '../utils/store';

function OpenOfflineStudy({ legacy, label, open }: { legacy: boolean; label: string; open: (passphrase: string) => Promise<void> }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [passphrase, setPassphrase] = useState('');

  return <Form onSubmit={async event => {
    event.preventDefault();
    if (busy) return;
    setError('');
    setBusy(true);
    try { await open(passphrase); }
    catch (failure) { setError(failure instanceof Error ? failure.message : 'Could not open offline study.'); }
    finally { setBusy(false); setPassphrase(''); }
  }}>
    {legacy && <Form.Group className="mb-3">
      <Form.Label htmlFor="offline-passphrase">Previous offline passphrase</Form.Label>
      <Form.Control id="offline-passphrase" type="password" autoComplete="off" required
        maxLength={200} value={passphrase} onChange={event => setPassphrase(event.target.value)} />
    </Form.Group>}
    {error && <Alert variant="warning">{error}</Alert>}
    <Button type="submit" disabled={busy}>{busy ? 'Checking…' : label}</Button>
  </Form>;
}

function LockButton({ label, onFailure }: { label: string; onFailure: () => void }) {
  const [busy, setBusy] = useState(false);
  return <Button variant="outline-secondary" disabled={busy} title="Reconnect to unlock after locking"
    onClick={async () => {
      setBusy(true);
      if (!await disableOfflineAccess()) onFailure();
      setBusy(false);
    }}>{busy ? 'Locking…' : label}</Button>;
}

const lockFailure = 'This tab is locked, but the browser could not remove offline access. Keep the device private until you can reconnect and reset offline data.';

export function AccountOfflineSettings() {
  const revision = useOfflineVaultRevision();
  const opened = !!captureAccountOffline();
  const [enrollment, setEnrollment] = useState<Awaited<ReturnType<typeof accountOfflineEnrollment>>>();
  const enrolled = enrollment !== 'none';
  const legacy = enrollment === 'passphrase';
  const [failed, setFailed] = useState(false);
  const [queued, setQueued] = useState(0);
  const [confirmReset, setConfirmReset] = useState(false);
  const [resetting, setResetting] = useState(false);
  const [resetError, setResetError] = useState('');
  const [peerRevision, setPeerRevision] = useState(0);
  useEffect(() => {
    const refresh = () => setPeerRevision(value => value + 1);
    const onStorage = (event: StorageEvent) => { if (event.key === vaultLockedEvent || event.key === null) refresh(); };
    const stop = subscribeVaultLock(refresh);
    window.addEventListener('storage', onStorage);
    return () => { stop(); window.removeEventListener('storage', onStorage); };
  }, []);
  useEffect(() => {
    let active = true;
    void accountOfflineEnrollment().then(value => {
      if (active) { setFailed(false); setEnrollment(value); }
    }, () => { if (active) setFailed(true); });
    if (opened) void pending().then(count => { if (active) setQueued(count); }, () => undefined);
    return () => { active = false; };
  }, [opened, revision, peerRevision]);

  const resetLocalVault = async () => {
    setResetting(true);
    setResetError('');
    try {
      await resetAccountOfflineVault();
      setEnrollment('none');
      setQueued(0);
      setConfirmReset(false);
    } catch (failure) {
      setResetError(failure instanceof Error ? failure.message : 'Could not reset offline data on this device.');
    } finally {
      setResetting(false);
    }
  };

  return <>
    {resetError && <Alert variant="warning">{resetError}</Alert>}
    {!offlineVaultSupported() || failed ? <p>This browser cannot open secure offline storage.</p> : opened ? <>
      <p>Offline study is unlocked. Open a text or start a review while connected to save it for offline use. Audio lessons can be downloaded from the reader.</p>
      {queued > 0 && <p>{queued} {queued === 1 ? 'change' : 'changes'} waiting to sync.</p>}
      <p>Locking requires reconnecting to open offline study again. The browser keeps your saved work and device key until you reset offline data.</p>
      <LockButton label="Lock offline study" onFailure={() => setResetError(lockFailure)} />
      <Link to="/downloads" className="ms-3">Open downloads</Link>
    </> : enrollment !== undefined && <>
      <p>Use a personal device. Anyone with access to this browser profile can open your offline study for up to 90 days, even without an internet connection.</p>
      {legacy && <p>Enter your previous passphrase once to keep your downloads and pending edits. This browser will remember the key.</p>}
      <OpenOfflineStudy legacy={legacy} label={enrolled ? 'Unlock offline study' : 'Enable offline study'} open={async passphrase => {
        const { account } = await authStatus();
        if (account) noteVerifiedOfflineAccount(account);
        if (!account?.isAuthenticated || account.sessionContext !== accountSession()?.sessionContext) {
          invalidateAccount();
          throw new Error('Sign in before enabling offline study.');
        }
        bindAccount(account);
        await openVerifiedOfflineVault(passphrase, !enrolled);
        setEnrollment('device');
        setConfirmReset(false);
      }} />
    </>}
    {(opened || (enrollment !== undefined && enrolled)) && <div className="mt-3 pt-3 border-top">
        {confirmReset ? <>
          <p className="small text-muted mb-2">
            Resetting offline study erases only this account’s saved downloads and any unsynced offline edits on this device.
          </p>
          <Button size="sm" variant="danger" disabled={resetting} onClick={() => void resetLocalVault()}>
            {resetting ? 'Resetting…' : 'Confirm reset offline data'}
          </Button>{' '}
          <Button size="sm" variant="outline-secondary" disabled={resetting} onClick={() => setConfirmReset(false)}>
            Cancel
          </Button>
        </> : <Button size="sm" variant="outline-danger" onClick={() => setConfirmReset(true)}>
          Reset offline data on this device
        </Button>}
    </div>}
  </>;
}

export function AccountOfflineUnlock() {
  return <main className="container py-5" style={{ maxWidth: 520 }}>
    <Card><Card.Body className="p-4">
      <h1 className="h4">Unlock offline study</h1>
      <p>Open the texts and reviews saved in this browser.</p>
      <OpenOfflineStudy legacy={offlineNeedsPassphrase()} label="Open offline study" open={unlockDisconnectedAccount} />
      <Button className="mt-3" variant="outline-secondary" onClick={() => location.reload()}>Retry connection</Button>
    </Card.Body></Card>
  </main>;
}

export function AccountOfflineSession({ children }: { children: React.ReactNode }) {
  useOfflineVaultRevision();
  const [lockFailed, setLockFailed] = useState(false);
  const [content, setContent] = useState<HTMLDivElement | null>(null);
  const backgroundId = useId();
  useLayoutEffect(() => {
    if (!content) return;
    return subscribeOfflineVault(() => {
      if (captureAccountOffline()) return;
      content.hidden = true;
      content.inert = true;
      content.querySelectorAll<HTMLMediaElement>('audio, video').forEach(media => media.pause());
      cancelSpeech();
    });
  }, [content]);
  if (!captureAccountOffline()) return <main className="container py-4">
    <h1 className="h4">Offline study locked</h1>
    {lockFailed && <Alert variant="warning">{lockFailure}</Alert>}
    <Button onClick={() => location.reload()}>Continue</Button>
  </main>;
  return <div ref={setContent}>
    {content && <SessionPortalContext.Provider value={{ container: content, backgroundId, blocked: false }}>
      <div id={backgroundId}>
        <nav className="container py-2 d-flex flex-wrap gap-3 align-items-center" aria-label="Offline study">
          <Link to="/downloads">Downloads</Link>
          <Link to="/srs">Reviews</Link>
          <Button size="sm" variant="outline-primary" onClick={() => location.reload()}>Reconnect and sync</Button>
          <LockButton label="Lock" onFailure={() => setLockFailed(true)} />
        </nav>
        {children}
      </div>
    </SessionPortalContext.Provider>}
  </div>;
}
