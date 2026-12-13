import React, { useEffect, useState } from 'react';
import { Alert, Button, Form } from 'react-bootstrap';
import { accountRequest } from '../utils/api/accounts';

type Controls = { issuanceEnabled: boolean; redemptionEnabled: boolean; learnerAccessEnabled: boolean };
type Learner = { id: string; email: string; enabled: boolean };
type Invitation = { id: string; email: string; state: string };
const labels = {
  issuanceEnabled: 'Allow new invitations',
  redemptionEnabled: 'Allow invitation redemption',
  learnerAccessEnabled: 'Allow learner access'
};

export function OperatorPanel() {
  const [controls, setControls] = useState<Controls>();
  const [learners, setLearners] = useState<Learner[]>([]);
  const [invites, setInvites] = useState<Invitation[]>([]);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  async function refresh(active = () => true) {
    const [current, users, pending] = await Promise.all([
      accountRequest<Controls>('/accounts/controls'),
      accountRequest<Learner[]>('/accounts/learners'),
      accountRequest<Invitation[]>('/accounts/invites')
    ]);
    if (!active()) return;
    setControls(current);
    setLearners(users);
    setInvites(pending.filter(i => i.state === 'pending' || i.state === 'expired' || i.state === 'revoked'));
  }
  useEffect(() => {
    let active = true;
    void refresh(() => active).catch(err => { if (active) setError(err.message); });
    return () => { active = false; };
  }, []);

  async function change(path: string, data: unknown = {}) {
    setBusy(true);
    setError('');
    try {
      await accountRequest('/accounts/' + path, data, path === 'controls' ? 'PUT' : 'POST');
      await refresh();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Account update failed.');
      await refresh().catch(() => undefined);
    } finally { setBusy(false); }
  }

  return <section className="mt-5">
    <h2 className="h4">Learners</h2>
    {error && <Alert variant="danger">{error}</Alert>}
    <fieldset disabled={busy}>
      {controls && (Object.keys(labels) as Array<keyof Controls>).map(key =>
        <Form.Check type="switch" key={key} id={key} label={labels[key]} checked={controls[key]}
          onChange={e => void change('controls', { ...controls, [key]: e.target.checked })} />)}
      <Form className="my-3 d-flex gap-2" onSubmit={e => {
        e.preventDefault();
        void change('invites', { email: new FormData(e.currentTarget).get('email') });
      }}>
        <Form.Control aria-label="Learner email" name="email" type="email" required placeholder="Learner email" />
        <Button type="submit" disabled={!controls?.issuanceEnabled}>Invite</Button>
      </Form>
      {invites.map(row => <div key={row.id} className="mb-2">{row.email} ({row.state})
        <Button variant="link" onClick={() => void change('invites/' + row.id + '/reissue')}>Reissue</Button>
        <Button variant="link" onClick={() => void change('invites/' + row.id + '/cancel')}>Cancel invitation</Button>
      </div>)}
      {learners.map(row => <div key={row.id} className="mb-2">{row.email}
        <Button variant="link" onClick={() => void change('learners/' + row.id + (row.enabled ? '/suspend' : '/reinstate'))}>
          {row.enabled ? 'Suspend' : 'Reinstate'}
        </Button>
      </div>)}
    </fieldset>
  </section>;
}
