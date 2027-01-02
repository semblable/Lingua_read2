import React, { useEffect, useState } from 'react';
import { Button, Form } from 'react-bootstrap';
import { can } from '../../utils/accountSession';
import { accountRequest } from '../../utils/api/accounts';

type Status = { enabled: boolean; learnerLimit: number; totalLimit: number | null; used: number; exhausted: boolean };
const path = '/accounts/shared-deepl';

export default function SharedDeepLSettings({ personal }: { personal: boolean }) {
  const operator = can('manage-accounts');
  const [status, setStatus] = useState<Status>();
  const [message, setMessage] = useState('');
  const [retry, setRetry] = useState(0);
  const [failed, setFailed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [enabled, setEnabled] = useState(false);
  const [learner, setLearner] = useState('');
  const [total, setTotal] = useState('');

  useEffect(() => {
    let current = true;
    accountRequest<Status>(path).then(data => {
      if (!current) return;
      setStatus(data);
      setEnabled(data.enabled);
      setLearner(String(data.learnerLimit));
      setTotal(String(data.totalLimit ?? ''));
    }).catch(() => { if (current) setMessage('Unable to load shared DeepL settings.'); });
    return () => { current = false; };
  }, [retry]);

  if (!status) return message ? <div role="alert">{message}{' '}
    <Button size="sm" onClick={() => { setMessage(''); setRetry(value => value + 1); }}>Retry</Button></div>
    : <p role="status">Loading shared DeepL usage…</p>;
  const learnerLimit = Number(learner);
  const totalLimit = Number(total);
  const valid = Number.isInteger(learnerLimit) && learnerLimit >= 1 && Number.isInteger(totalLimit)
    && totalLimit >= learnerLimit && totalLimit <= 2147483647;
  const save = async () => {
    setBusy(true);
    setFailed(false);
    setMessage('');
    try {
      setStatus(await accountRequest<Status>(path, { enabled, learnerLimit, totalLimit }, 'PUT'));
      setMessage('Shared DeepL settings saved.');
    } catch (error) {
      setFailed(true);
      setMessage(error instanceof Error ? error.message : 'Unable to save shared DeepL settings.');
    } finally {
      setBusy(false);
    }
  };

  return <section className="mt-3 border-top pt-3" aria-label="Shared DeepL">
    <h4 className="h6">Shared DeepL</h4>
    {operator ? <>
      <p className="small">Learners without a personal key can use your saved DeepL key for individual lookups.
        Your own requests and personal keys are outside these limits. AI keys stay personal.</p>
      <fieldset disabled={busy} onChange={() => setMessage('')}>
        <Form.Check id="share-deepl" type="switch" label="Share my DeepL key for learner lookups"
          checked={enabled} disabled={!personal && !enabled} onChange={event => setEnabled(event.target.checked)} />
        {!personal && <p className="small">Sharing is inactive until you save your DeepL key.</p>}
        <div className="row mt-2">
          <label className="col-sm-6 mb-2">Characters per learner per month
            <Form.Control type="number" min={1} step={1} value={learner} onChange={e => setLearner(e.target.value)} />
          </label>
          <label className="col-sm-6 mb-2">All learners per month
            <Form.Control type="number" min={1} step={1} value={total} onChange={e => setTotal(e.target.value)} />
          </label>
        </div>
        {!valid && <p role="alert">Use positive whole numbers. The shared total must cover at least one learner.</p>}
        <Button type="button" size="sm" onClick={save} disabled={!valid || (enabled && !personal)}>
          {busy ? 'Saving…' : 'Save shared limits'}
        </Button>
        <span className="ms-2 small" role={failed ? 'alert' : 'status'}>{message}</span>
      </fieldset>
    </> : <p className="small">{personal ? 'Your personal key takes priority. Failed requests never switch to the shared key.'
      : status.enabled ? 'Individual lookups use shared DeepL. Only the selected term is sent, up to 100 characters.'
        : 'Shared DeepL is unavailable. Use a personal key or choose Wiktionary.'}</p>}
    {(operator || status.enabled) && <p className="small mt-2 mb-0">
      {operator ? 'All learners' : 'Your shared usage'} this month: {status.used.toLocaleString()} of{' '}
      {(status.totalLimit ?? status.learnerLimit).toLocaleString()} characters. Resets on the first of each month at 00:00 UTC.
      Failed requests restore the shared allowance, including timeouts. {operator && 'DeepL may still bill an interrupted request.'}
      {status.exhausted && (operator || status.used < status.learnerLimit
        ? ' Shared limit reached for all learners.' : ' Your monthly shared limit has been reached.')}
    </p>}
  </section>;
}
