import { useEffect, useId, useLayoutEffect, useState } from 'react';
import { Alert, Button, Card, Form } from 'react-bootstrap';
import { Link } from 'react-router-dom';
import { accountSession, bindAccount, invalidateAccount } from '../utils/accountSession';
import { authStatus } from '../utils/api/auth';
import { cancelSpeech } from '../utils/browserTts';
import { SessionPortalContext } from '../contexts/SessionPortalContext';
import { useOfflineVaultRevision } from '../hooks/useOfflineVaultRevision';
import { pending } from '../utils/offline/syncQueue';
import {
  accountOfflineIsEnrolled, captureAccountOffline, lockAccountOfflineWithFlush, noteVerifiedOfflineAccount,
  offlineVaultSupported, openVerifiedOfflineVault, resetAccountOfflineVault, subscribeOfflineVault,
} from '../utils/offline/accountOffline';
import { unlockDisconnectedAccount } from '../utils/store';

function OfflinePassphrase({ enroll, label, open }: { enroll?: boolean; label: string; open: (passphrase: string) => Promise<void> }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [passphrase, setPassphrase] = useState('');
  const [confirm, setConfirm] = useState('');

  return <Form onSubmit={async event => {
    event.preventDefault();
    if (busy) return;
    setError('');
    if (enroll && passphrase !== confirm) { setError('The passphrases must match.'); return; }
    setBusy(true);
    try { await open(passphrase); }
    catch (failure) { setError(failure instanceof Error ? failure.message : 'Could not open offline study.'); }
    finally { setBusy(false); setPassphrase(''); setConfirm(''); }
  }}>
    <Form.Group className="mb-3">
      <Form.Label htmlFor="offline-passphrase">Offline passphrase</Form.Label>
      <Form.Control id="offline-passphrase" type="password" autoComplete={enroll ? 'new-password' : 'off'} required
        minLength={enroll ? 12 : undefined} maxLength={200} value={passphrase} onChange={event => setPassphrase(event.target.value)} />
    </Form.Group>
    {enroll && <Form.Group className="mb-3">
      <Form.Label htmlFor="confirm-offline-passphrase">Confirm offline passphrase</Form.Label>
      <Form.Control id="confirm-offline-passphrase" type="password" autoComplete="new-password" required
        minLength={12} maxLength={200} value={confirm} onChange={event => setConfirm(event.target.value)} />
    </Form.Group>}
    {error && <Alert variant="warning">{error}</Alert>}
    <Button type="submit" disabled={busy}>{busy ? 'Checking…' : label}</Button>
  </Form>;
}

export function AccountOfflineSettings() {
  const revision = useOfflineVaultRevision();
  const opened = !!captureAccountOffline();
  const [enrolled, setEnrolled] = useState<boolean>();
  const [failed, setFailed] = useState(false);
  const [queued, setQueued] = useState(0);
  const [confirmReset, setConfirmReset] = useState(false);
  const [resetting, setResetting] = useState(false);
  const [resetError, setResetError] = useState('');
  useEffect(() => {
    let active = true;
    void accountOfflineIsEnrolled().then(value => { if (active) setEnrolled(value); }, () => { if (active) setFailed(true); });
    if (opened) void pending().then(count => { if (active) setQueued(count); }, () => undefined);
    return () => { active = false; };
  }, [opened, revision]);

  const resetLocalVault = async () => {
    setResetting(true);
    setResetError('');
    try {
      await resetAccountOfflineVault();
      setEnrolled(false);
      setQueued(0);
      setConfirmReset(false);
    } catch (failure) {
      setResetError(failure instanceof Error ? failure.message : 'Could not reset offline data on this device.');
    } finally {
      setResetting(false);
    }
  };

  return <section className="mt-4 border-top pt-3" aria-labelledby="offline-settings-heading">
    <h2 className="h5" id="offline-settings-heading">Offline study</h2>
    {!offlineVaultSupported() || failed ? <p>This browser cannot open secure offline storage.</p> : opened ? <>
      <p>Offline study is unlocked. Open a text or start a review while connected to save it for offline use. Audio lessons can be downloaded from the reader.</p>
      {queued > 0 && <p>{queued} {queued === 1 ? 'change' : 'changes'} waiting to sync.</p>}
      <Button variant="outline-secondary" onClick={() => void lockAccountOfflineWithFlush()}>Lock offline study</Button>
      <Link to="/downloads" className="ms-3">Open downloads</Link>
    </> : enrolled !== undefined && <>
      <p>{enrolled ? 'Enter your offline passphrase to access saved study and sync queued changes.' :
        'Use a separate passphrase of at least 12 characters to protect your downloads and pending edits on this device. Keep it somewhere safe so you can reopen them.'}</p>
      <p>Offline access lasts 24 hours after you unlock while connected. Sign in and unlock again to renew access.</p>
      <OfflinePassphrase enroll={!enrolled} label={enrolled ? 'Unlock offline study' : 'Enable offline study'} open={async passphrase => {
        const { account } = await authStatus();
        if (account) noteVerifiedOfflineAccount(account);
        if (!account?.isAuthenticated || account.sessionContext !== accountSession()?.sessionContext) {
          invalidateAccount();
          throw new Error('Sign in before enabling offline study.');
        }
        bindAccount(account);
        await openVerifiedOfflineVault(passphrase, !enrolled);
        setEnrolled(true);
        setConfirmReset(false);
      }} />
      {enrolled && <div className="mt-3 pt-3 border-top">
        {resetError && <Alert variant="warning">{resetError}</Alert>}
        {confirmReset ? <>
          <p className="small text-muted mb-2">
            Resetting offline study erases only this account’s saved downloads and any unsynced offline edits on this device, then lets you set a new offline passphrase.
          </p>
          <Button size="sm" variant="danger" disabled={resetting} onClick={() => void resetLocalVault()}>
            {resetting ? 'Resetting…' : 'Confirm reset offline data'}
          </Button>{' '}
          <Button size="sm" variant="outline-secondary" disabled={resetting} onClick={() => setConfirmReset(false)}>
            Cancel
          </Button>
        </> : <Button size="sm" variant="outline-danger" onClick={() => setConfirmReset(true)}>
          Forgot passphrase? Reset offline data on this device
        </Button>}
      </div>}
    </>}
  </section>;
}

export function AccountOfflineUnlock() {
  return <main className="container py-5" style={{ maxWidth: 520 }}>
    <Card><Card.Body className="p-4">
      <h1 className="h4">Unlock offline study</h1>
      <p>Enter your offline passphrase to access study saved on this device.</p>
      <OfflinePassphrase label="Open offline study" open={unlockDisconnectedAccount} />
      <Button className="mt-3" variant="outline-secondary" onClick={() => location.reload()}>Retry connection</Button>
    </Card.Body></Card>
  </main>;
}

export function AccountOfflineSession({ children }: { children: React.ReactNode }) {
  useOfflineVaultRevision();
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
    <Button onClick={() => location.reload()}>Continue</Button>
  </main>;
  return <div ref={setContent}>
    {content && <SessionPortalContext.Provider value={{ container: content, backgroundId, blocked: false }}>
      <div id={backgroundId}>
        <nav className="container py-2 d-flex flex-wrap gap-3 align-items-center" aria-label="Offline study">
          <Link to="/downloads">Downloads</Link>
          <Link to="/srs">Reviews</Link>
          <Button size="sm" variant="outline-primary" onClick={() => location.reload()}>Reconnect and sync</Button>
          <Button size="sm" variant="outline-secondary" onClick={() => void lockAccountOfflineWithFlush()}>Lock</Button>
        </nav>
        {children}
      </div>
    </SessionPortalContext.Provider>}
  </div>;
}
