import React, { useContext, useEffect, useRef, useState } from 'react';
import { Alert, Button, Card, Form, ListGroup } from 'react-bootstrap';
import { accountSession, announceChange, announceCredentialsChanged, bindAccount, can, credentialsChangedEvent, invalidateAccount, lockedContext, noteActivity, sessionEvent, subscribeAccountEvents } from '../utils/accountSession';
import { accountRequest, signOutAccount, type Profile } from '../utils/api/accounts';
import { authStatus, AuthStatusUnavailable, serverNow } from '../utils/api/auth';
import { cancelSpeech } from '../utils/browserTts';
import { SettingsContext } from '../contexts/SettingsContext';
import { SessionPortalContext } from '../contexts/SessionPortalContext';
import { useAuthStore } from '../utils/store';
import { hasOfflineAdmission, noteVerifiedOfflineAccount } from '../utils/offline/accountOffline';
import { LegacyBackupImportCard } from '../features/legacyBackupImport/LegacyBackupImportCard'; // LEGACY-BACKUP-IMPORT

import { grantAction, grantToken, hasGrant } from '../utils/accountLinks';

const titles = {
  picker: 'Choose a profile', create: 'Create profile', unlock: 'Unlock profile', login: 'Sign in',
  bootstrap: 'Set up the operator account', enroll: 'Accept invitation', verify: 'Verify and set password',
  'forgot-password': 'Forgot password?', 'reset-password': 'Reset password', 'verify-email': 'Confirm email change'
};
type Action = keyof typeof titles;
const credentialsChanged = credentialsChangedEvent;
const message = (error: unknown) => error instanceof Error ? error.message : 'Unable to reach LinguaRead. Please retry.';
const frame = (children: React.ReactNode) => <main className="container py-5" style={{ maxWidth: 520 }}>
  <p className="fw-semibold text-center fs-4">LinguaRead</p>
  <Card className="shadow-sm"><Card.Body className="p-4">{children}</Card.Body></Card>
</main>;

export function AccountGate({ error }: { error?: string }) {
  const account = accountSession();
  const local = account?.accountMode === 'shared-local';
  const initial: Action = local ? 'picker' : hasGrant() ? grantAction as Action :
    account?.setupState === 'operator-enrollment' ? 'bootstrap' : 'login';
  const [action, setAction] = useState(initial);
  const [recipient, setRecipient] = useState('');
  const [profiles, setProfiles] = useState<Profile[]>();
  const [selected, setSelected] = useState<Profile>();
  const [problem, setProblem] = useState('');
  const [notice, setNotice] = useState('');
  const [preservedSession, setPreservedSession] = useState(false);
  const [unconfirmedLogout, setUnconfirmedLogout] = useState(false);
  const [busy, setBusy] = useState(false);
  const change = (next: Action) => {
    setProblem('');
    if (next === 'picker') setSelected(undefined);
    setAction(next);
  };

  useEffect(() => {
    if (!local || error) return;
    let active = true;
    accountRequest<Profile[]>('/auth/profiles').then(rows => {
      if (active) setProfiles(rows);
    }).catch(err => { if (active) setProblem(message(err)); });
    return () => { active = false; };
  }, [local, error]);

  useEffect(() => {
    if (error || local || !hasGrant() || grantAction === 'bootstrap') return;
    let active = true;
    accountRequest<{ email: string }>('/auth/online/preview', { purpose: grantAction, token: grantToken })
      .then(data => { if (active) setRecipient(data.email); })
      .catch(err => { if (active) setProblem(message(err)); });
    return () => { active = false; };
  }, [local, error]);

  async function submit(data: FormData, profile = selected) {
    if (busy) return;
    setBusy(true);
    setProblem('');
    const email = String(data.get('email') ?? '').trim();
    const password = String(data.get('password') ?? '');
    try {
      if (action === 'create') {
        profile = await accountRequest<Profile>('/auth/profiles', { displayName: data.get('name'), password: password || null });
        setProfiles(old => [...(old ?? []), profile!]);
      }
      if (local && profile) {
        await accountRequest('/auth/profiles/select', { profileId: profile.id, password: password || null });
      } else if (action === 'login') {
        await accountRequest('/auth/login', { email, password });
      } else {
        const token = grantToken || data.get('token');
        await accountRequest('/auth/online/' + action, { email, password, token });
        if (['bootstrap','enroll','forgot-password'].includes(action)) {
          setNotice('If eligible, you will receive an email with the next step. Check your inbox.');
        } else {
          if (action === 'verify' || action === 'verify-email' || action === 'reset-password') {
            // A proof may belong to a different person from the current cookie.
            // Revalidate other tabs without locking an unrelated reader out.
            if (action === 'verify-email' || action === 'reset-password') {
              announceCredentialsChanged();
            }
            const current = await authStatus().catch(() => undefined);
            if (current?.account?.isAuthenticated) {
              setPreservedSession(current.account.sessionContext === account?.sessionContext);
              setNotice('Account updated. This browser is still signed in to a different account.');
              return;
            }
          }
          setNotice('Your account has been updated. Sign in with your new details.');
        }
        return;
      }
      announceChange();
      window.location.replace('/');
    } catch (err) {
      setProblem(message(err));
    } finally { setBusy(false); }
  }

  async function signOut(retry: boolean) {
    if (busy) return;
    setBusy(true);
    if (!await signOutAccount(retry)) {
      setUnconfirmedLogout(true);
      setBusy(false);
    }
  }

  if (unconfirmedLogout) return frame(<>
    <h1 className="h4">Sign-out unconfirmed</h1>
    <p role="alert">The session may still be active on the server. Reconnect and retry sign-out.</p>
    <Button disabled={busy} onClick={() => void signOut(true)}>Retry sign-out</Button>
  </>);
  if (error) return frame(<>
    <h1 className="h4">Unable to open LinguaRead</h1>
    <Alert variant="warning">{error}</Alert>
    <Button onClick={() => hasGrant() ? void useAuthStore.getState().checkAuth() : location.reload()}>Retry</Button>
    {error.includes('Sign-out') && <Button variant="link" disabled={busy} onClick={() => void signOut(true)}>Retry sign-out</Button>}
  </>);
  if (notice) return frame(<><p role="status">{notice}</p>{!busy && <a href="/">Return to LinguaRead</a>}
    {preservedSession && <Button variant="link" disabled={busy} onClick={() => void signOut(false)}>Sign out to switch accounts</Button>}
  </>);
  const needsEmail = ['login','forgot-password','bootstrap'].includes(action);
  const newPassword = ['create','verify','reset-password'].includes(action);
  return frame(<>
    <h1 className="h4 mb-3">{titles[action]}</h1>
    {problem && <Alert variant="danger">{problem}
      {hasGrant() && <div>Request a new link or contact the operator. <a href="/">{account?.isAuthenticated ? 'Return to LinguaRead' : 'Return to sign-in'}</a></div>}
    </Alert>}
    {recipient && <p>For <strong>{recipient}</strong></p>}
    {action === 'verify' && problem && <Button variant="link" disabled={busy} onClick={() => {
      if (busy) return;
      setBusy(true);
      void accountRequest('/auth/online/resend', { token: grantToken })
        .then(() => setNotice('Check your email for a new verification link.'))
        .catch(err => setProblem(message(err)))
        .finally(() => setBusy(false));
    }}>Resend verification</Button>}
    {action === 'reset-password' && problem && <Button variant="link" disabled={busy} onClick={() => change('forgot-password')}>
      Request a new reset link
    </Button>}
    <fieldset disabled={busy || (!local && hasGrant() && action !== 'bootstrap' && action !== 'forgot-password' && !recipient)}>
      {action === 'picker' ? <>
        {!profiles && !problem && <p role="status">Loading profiles…</p>}
        {profiles?.length === 0 && <p>Start your own library, vocabulary and review history on this computer.</p>}
        <ListGroup className="mb-3">{profiles?.map(profile =>
          <ListGroup.Item key={profile.id} action onClick={() => {
            setSelected(profile);
            if (profile.isLocked) change('unlock');
            else void submit(new FormData(), profile);
          }} className="d-flex justify-content-between align-items-center">
            <strong>{profile.displayName}</strong>
            <span className="small">{profile.isLocked ? 'Password required' : 'Open'}</span>
          </ListGroup.Item>)}</ListGroup>
        <Button onClick={() => change('create')}>Create profile</Button>
        {!profiles && problem && <Button variant="link" onClick={() => location.reload()}>Retry</Button>}
      </> : <Form key={action} onSubmit={event => {
        event.preventDefault();
        void submit(new FormData(event.currentTarget));
      }}>
        {action === 'unlock' && <p>{selected?.displayName}</p>}
        {action === 'create' && <label className="d-block mb-3">Profile name
          <Form.Control name="name" required maxLength={100} autoComplete="off" /></label>}
        {action === 'bootstrap' && !grantToken && <label className="d-block mb-3">Host setup token
          <Form.Control type="password" name="token" required autoComplete="off" /></label>}
        {needsEmail && <label className="d-block mb-3">Email
          <Form.Control type="email" name="email" autoComplete="email" required /></label>}
        {(newPassword || action === 'login' || action === 'unlock') && <label className="d-block mb-3">
          {newPassword ? 'New password' : 'Password'}{action === 'create' ? ' (optional)' : ''}
          <Form.Control type="password" name="password" autoComplete={newPassword ? 'new-password' : 'current-password'}
            minLength={newPassword ? 12 : undefined} required={action !== 'create'} />
          {newPassword && <Form.Text>Use at least 12 characters.{action === 'create' && ' Anyone on this computer can select a profile without a password.'}</Form.Text>}
        </label>}
        {action === 'login' && <p className="small text-muted">
          You’ll stay signed in for up to 90 days. On a shared device, use Lock and sign out when you finish.
        </p>}
        {action === 'enroll' && <p>Send a verification link to the invited email address.</p>}
        <Button type="submit">{action === 'forgot-password' ? 'Send reset link' : titles[action]}</Button>
        {action === 'login' ? <Button variant="link" onClick={() => change('forgot-password')}>Forgot password?</Button>
          : hasGrant() ? <a href="/" className="ms-3">Cancel</a>
          : action !== 'bootstrap' && <Button variant="link" onClick={() => change(initial)}>Back</Button>}
      </Form>}
    </fieldset>
  </>);
}

function isSessionDeadlineExpired() {
  const session = accountSession();
  if (!session) return true;
  const now = serverNow();
  const deadlines = [session.idleExpiresAt, session.absoluteExpiresAt]
    .map(d => Date.parse(d || ''))
    .filter(Number.isFinite);
  return deadlines.some(d => d <= now);
}

export function SessionGuard({ children }: { children: React.ReactNode }) {
  const [locked, setLocked] = useState(false);
  const [signingOut, setSigningOut] = useState(false);
  const [unconfirmedLogout, setUnconfirmedLogout] = useState(false);
  const [checking, setChecking] = useState(() => typeof document !== 'undefined' && document.hidden && isSessionDeadlineExpired());
  const [offlineCheck, setOfflineCheck] = useState(false);
  const [retryingOffline, setRetryingOffline] = useState(false);
  const [content, setContent] = useState<HTMLDivElement | null>(null);
  const backgroundId = React.useId();
  const [retryPanelEl, setRetryPanelEl] = useState<HTMLDivElement | null>(null);
  const retryPanel = useRef<HTMLDivElement | null>(null);
  const blocked = checking || offlineCheck;

  useEffect(() => {
    if (!retryPanelEl) return;
    // Stop native DOM keyboard events from bubbling to document/window shortcuts on hidden content.
    const stopNativeKey = (event: KeyboardEvent) => { event.stopPropagation(); };
    retryPanelEl.addEventListener('keydown', stopNativeKey);
    retryPanelEl.addEventListener('keyup', stopNativeKey);
    retryPanelEl.addEventListener('keypress', stopNativeKey);
    return () => {
      retryPanelEl.removeEventListener('keydown', stopNativeKey);
      retryPanelEl.removeEventListener('keyup', stopNativeKey);
      retryPanelEl.removeEventListener('keypress', stopNativeKey);
    };
  }, [retryPanelEl]);

  useEffect(() => {
    // Keep sign-out lifecycle listeners mounted even after locking unmounts the content wrapper.
    const onSigningOut = () => { setUnconfirmedLogout(false); setSigningOut(true); setLocked(true); };
    const onSignedOut = () => { setSigningOut(false); setUnconfirmedLogout(false); setLocked(true); };
    const onLogoutUnconfirmed = () => { setSigningOut(false); setUnconfirmedLogout(true); setLocked(true); };
    window.addEventListener('linguaread:signing-out', onSigningOut);
    window.addEventListener('linguaread:signed-out', onSignedOut);
    window.addEventListener('linguaread:logout-unconfirmed', onLogoutUnconfirmed);
    return () => {
      window.removeEventListener('linguaread:signing-out', onSigningOut);
      window.removeEventListener('linguaread:signed-out', onSignedOut);
      window.removeEventListener('linguaread:logout-unconfirmed', onLogoutUnconfirmed);
    };
  }, []);

  useEffect(() => {
    if (!content) return;
    let alive = true;
    let retired = false;
    let request = 0;
    let inFlightRequest = 0;
    let lastVerifiedAt = -Infinity;
    let lastVerifiedWallAt = -Infinity;
    let scheduledHidden = false;
    let timeout = 0;
    const blockContent = (block: boolean) => {
      // Apply before React commits, including on pagehide before a history snapshot.
      content.hidden = block;
      content.inert = block;
      setChecking(block);
    };
    const recentlyVerified = () => {
      const monotonicAge = performance.now() - lastVerifiedAt;
      const wallAge = Date.now() - lastVerifiedWallAt;
      return !isSessionDeadlineExpired() && monotonicAge >= 0 && monotonicAge < 2000 && wallAge >= 0 && wallAge < 2000;
    };
    const hide = () => {
      ++request;
      cancelSpeech();
      blockContent(true);
    };
    const lock = () => {
      retired = true;
      hide();
      clearTimeout(timeout);
      setLocked(true);
    };
    const unavailable = () => {
      hide();
      setOfflineCheck(true);
      setRetryingOffline(false);
    };
    const recheck = async ({ hideFirst = false, force = false } = {}) => {
      if (retired) return;
      const shouldHide = hideFirst || isSessionDeadlineExpired();
      if (force) {
        lastVerifiedAt = -Infinity;
        lastVerifiedWallAt = -Infinity;
      }
      if (document.hidden) {
        if (hideFirst) hide();
        else if (force) ++request;
        // Another tab may have extended the idle deadline. Lock this tab on
        // local expiry, but leave device-wide revocation to a confirmed denial.
        if (isSessionDeadlineExpired()) invalidateAccount();
        else if (force) {
          const session = accountSession();
          if (session) schedule(session);
        }
        return;
      }
      if (!force && !shouldHide) {
        // Coalesce back-to-back visibilitychange + focus events into a single status check.
        if (inFlightRequest !== 0 && inFlightRequest === request) return;
        if (!content.hidden && recentlyVerified()) {
          if (scheduledHidden) {
            const session = accountSession();
            if (session) schedule(session, true);
          }
          return;
        }
      }
      if (shouldHide) hide();
      else ++request;
      const current = request;
      inFlightRequest = current;
      try {
        const result = await authStatus();
        if (!alive || request !== current) return;
        const session = accountSession();
        if (result.account) noteVerifiedOfflineAccount(result.account);
        if (!result.account?.isAuthenticated || result.account.sessionContext !== session?.sessionContext ||
            result.account.userId !== session?.userId || result.account.accountMode !== session?.accountMode)
          return invalidateAccount();
        bindAccount(result.account);
        lastVerifiedAt = performance.now();
        lastVerifiedWallAt = Date.now();
        schedule(result.account, true);
        setOfflineCheck(false);
        setRetryingOffline(false);
        blockContent(false);
      } catch (error) {
        if (!alive || request !== current) return;
        if (error instanceof AuthStatusUnavailable && !isSessionDeadlineExpired()) {
          unavailable();
          return;
        }
        invalidateAccount();
      } finally {
        if (inFlightRequest === current) inFlightRequest = 0;
      }
    };
    function schedule(session: NonNullable<ReturnType<typeof accountSession>>, justVerified = false) {
      const now = serverNow();
      const deadlines = [session.idleExpiresAt, session.absoluteExpiresAt].map(d => Date.parse(d || '')).filter(Number.isFinite);
      const earliestDeadline = deadlines.length > 0 ? Math.min(...deadlines) : Infinity;
      scheduledHidden = document.hidden;
      const targetAt = scheduledHidden ? earliestDeadline : Math.min(earliestDeadline, now + 300000);
      clearTimeout(timeout);
      if (!Number.isFinite(targetAt)) return;
      const rawDelay = targetAt - now;
      // Avoid a 1s recheck loop when client/server clock skew leaves a freshly verified session past local deadline,
      // and clamp long deadlines so a 90-day timeout cannot overflow the 32-bit timer limit.
      const delay = Math.min(rawDelay > 0 ? rawDelay : (justVerified ? 60000 : 1000), 86_400_000);
      timeout = window.setTimeout(() => void recheck({ force: true }), delay);
    }
    const onVisibilityChange = () => {
      if (document.hidden) {
        if (isSessionDeadlineExpired()) invalidateAccount();
      } else {
        void recheck();
      }
    };
    const backgroundRecheck = () => { void recheck(); };
    const forcedRecheck = () => { void recheck({ force: true }); };
    const onPageShow = (event: PageTransitionEvent) => {
      if (event.persisted || content.hidden) void recheck({ hideFirst: true, force: true });
    };
    const storage = (e: StorageEvent) => {
      if (e.key === sessionEvent || e.key === lockedContext) invalidateAccount();
      if (e.key === credentialsChanged) void recheck({ force: true });
    };
    const stopChannel = subscribeAccountEvents(type => {
      if (type === 'session-changed') invalidateAccount();
      else if (type === 'credentials-changed') void recheck({ force: true });
    });
    const blockInteraction = (event: Event) => {
      if (content.isConnected && content.hidden && (!(event.target instanceof Node) || !retryPanel.current?.contains(event.target))) {
        event.stopImmediatePropagation();
      }
    };
    const events = { 'linguaread:locked': lock,
      'linguaread:recheck': forcedRecheck, 'linguaread:unavailable': unavailable, storage,
      pagehide: hide, pageshow: onPageShow, focus: backgroundRecheck, online: forcedRecheck, offline: unavailable,
      pointerdown: noteActivity, keydown: noteActivity };
    window.addEventListener('keydown', blockInteraction, true);
    window.addEventListener('keyup', blockInteraction, true);
    window.addEventListener('pointerdown', blockInteraction, true);
    for (const [name, handler] of Object.entries(events)) window.addEventListener(name, handler as EventListener);
    document.addEventListener('visibilitychange', onVisibilityChange);
    schedule(accountSession()!);
    if (document.hidden && isSessionDeadlineExpired()) invalidateAccount();
    return () => {
      alive = false;
      clearTimeout(timeout);
      stopChannel();
      window.removeEventListener('keydown', blockInteraction, true);
      window.removeEventListener('keyup', blockInteraction, true);
      window.removeEventListener('pointerdown', blockInteraction, true);
      for (const [name, handler] of Object.entries(events)) window.removeEventListener(name, handler as EventListener);
      document.removeEventListener('visibilitychange', onVisibilityChange);
    };
  }, [content]);
  if (locked) return frame(<>
    <h1 className="h4">{unconfirmedLogout ? 'Sign-out unconfirmed' : signingOut ? 'Signing out…' : 'Study session closed'}</h1>
    <p>{unconfirmedLogout
      ? 'Sign-out could not be confirmed. Your reader is hidden, but the session may still be active on the server. Reconnect and retry sign-out.'
      : signingOut
      ? 'Confirming sign-out with the server…'
      : 'Sign in to continue and check any unconfirmed edits.'}</p>
    {unconfirmedLogout
      ? <Button onClick={() => void signOutAccount(true)}>Retry sign-out</Button>
      : !signingOut && <a className="btn btn-primary" href="/">Continue</a>}
  </>);
  return <>
    {offlineCheck && <div ref={el => { retryPanel.current = el; setRetryPanelEl(el); }} className="position-fixed top-0 start-0 w-100 h-100 overflow-auto bg-body" style={{ zIndex: 1060 }} onKeyDown={event => event.stopPropagation()}>{frame(<>
      <h1 className="h4">Unable to verify session</h1>
      <p>Reconnect to the server and try again.</p>
      <Button disabled={retryingOffline} onClick={() => {
        setRetryingOffline(true);
        window.dispatchEvent(new Event('linguaread:recheck'));
      }}>{retryingOffline ? 'Checking…' : 'Retry'}</Button>
      {can('offline-study') && hasOfflineAdmission() && <Button variant="outline-secondary" className="ms-2"
        onClick={() => location.reload()}>Open offline study</Button>}
    </>)}</div>}
    <div ref={setContent} hidden={blocked} inert={blocked}>
      {content && <SessionPortalContext.Provider value={{ container: content, backgroundId, blocked }}>
        <div id={backgroundId}>{children}</div>
      </SessionPortalContext.Provider>}
    </div>
  </>;
}

export function AccountPreferences() {
  const { refetchSettings } = useContext(SettingsContext);
  const [removePassword, setRemovePassword] = useState(false);
  const [result, setResult] = useState('');
  const save = async (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    try {
      if (data.has('name')) {
        await accountRequest('/auth/profiles/me', { displayName: data.get('name') }, 'PATCH');
        location.reload();
      } else if (data.has('email')) {
        await accountRequest('/auth/online/change-email', { email: data.get('email'), currentPassword: data.get('current') });
        setResult('Check your new inbox for a verification link.');
      } else {
        await accountRequest('/auth/change-password', { currentPassword: data.get('current'), newPassword: data.get('next') || null });
        announceChange();
        location.replace('/');
      }
    } catch (err) { setResult(message(err)); }
  };
  return <>
    <p className="text-break">{accountSession()?.displayName}</p>
    {result && <Alert role="status">{result}</Alert>}
    {can('manage-profile') && <Form onSubmit={save} className="mt-4">
      <label className="d-block mb-2">Profile name<Form.Control name="name" required defaultValue={accountSession()?.displayName} /></label>
      <Button type="submit">Rename</Button>
    </Form>}
    {can('change-password') && <Form onSubmit={save} className="mt-4">
      <label className="d-block mb-2">Current password<Form.Control type="password" required name="current" autoComplete="current-password" /></label>
      {can('manage-profile') && <Form.Check id="remove-password" label="Remove password and allow anyone on this computer to open this profile"
        checked={removePassword} onChange={event => setRemovePassword(event.target.checked)} />}
      {!removePassword && <label className="d-block mb-2">New password<Form.Control type="password" name="next" autoComplete="new-password" minLength={12} required /></label>}
      <Button type="submit">{removePassword ? 'Remove password and sign out' : 'Change password and sign out'}</Button>
    </Form>}
    {can('change-email') && <Form onSubmit={save} className="mt-4">
      <label className="d-block mb-2">Current password<Form.Control name="current" required type="password" autoComplete="current-password" /></label>
      <label className="d-block mb-2">New email<Form.Control name="email" type="email" required /></label>
      <Button type="submit">Verify new email</Button>
    </Form>}
    {can('legacy-backup-import') && <LegacyBackupImportCard onImported={refetchSettings} />}{/* LEGACY-BACKUP-IMPORT */}
  </>;
}
