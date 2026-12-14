import React, { useRef, useState } from 'react';
import { Alert, Button, Form } from 'react-bootstrap';
import { Modal } from './SessionPortals';
import { parseTermsCsv, type Row } from '../utils/termsCsv';
import { accountSession } from '../utils/accountSession';
import { fetchApi } from '../utils/api/client';
import { invalidateLanguageVocabularyCache } from '../utils/readerLanguageVocabularyCache';

type Summary = { preview: string; added: number; updated: number; skipped: number; definitions: number; levels: number; newCards: number; changedCards: number };
type Options = { operationId: string; rows: Row[]; languageId: number; updateDefinitions: boolean; updateLevels: boolean };

export function TermsImport({ languageId, language, onComplete }: {
  languageId: number; language: string; onComplete: (summary: string) => void;
}) {
  const input = useRef<HTMLInputElement>(null);
  const [options, setOptions] = useState<Options>();
  const [summary, setSummary] = useState<Summary>();
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  async function run(next: Options, commit = false) {
    setBusy(true);
    setError('');
    setOptions(next);
    if (!commit) setSummary(undefined);
    try {
      const result = await fetchApi<Summary>('/words/import/' + (commit ? 'commit' : 'preview'), {
        method: 'POST', body: JSON.stringify({ ...next, preview: commit ? summary?.preview : undefined })
      });
      if (commit) {
        invalidateLanguageVocabularyCache(next.languageId);
        setOptions(undefined);
        onComplete(result.added + ' added, ' + result.updated + ' updated, ' + result.skipped + ' skipped.');
      } else setSummary(result);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Import failed. Please retry.');
    } finally { setBusy(false); }
  }

  async function read(file: File) {
    setError('');
    setBusy(true);
    try {
      if (file.size > 2 * 1024 * 1024) throw new Error('Choose a CSV smaller than 2 MB.');
      const rows = parseTermsCsv(await file.text());
      await run({ rows, operationId: crypto.randomUUID(), languageId, updateDefinitions: false, updateLevels: false });
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Unable to read CSV.');
    } finally { setBusy(false); }
  }

  return <>
    <input hidden ref={input} type="file" accept=".csv" onChange={event => {
      const file = event.target.files?.[0];
      event.target.value = '';
      if (file) void read(file);
    }} />
    <Button variant="success" disabled={!languageId || busy} onClick={() => input.current?.click()}>Import CSV</Button>
    {!options && error && <Alert variant="danger">{error}</Alert>}
    <Modal show={!!options} onHide={() => !busy && setOptions(undefined)}>
      <Modal.Header closeButton><Modal.Title>Review vocabulary import</Modal.Title></Modal.Header>
      {options && <Modal.Body>
        <p><strong>{accountSession()?.displayName}</strong> · {language}</p>
        <p>Untracked rows (0) are skipped. New terms with no level become Known (5).</p>
        <Form.Check id="import-definitions" label="Replace existing definitions when provided"
          checked={options.updateDefinitions} disabled={busy}
          onChange={e => void run({ ...options, updateDefinitions: e.target.checked })} />
        <Form.Check id="import-levels" label="Replace existing levels when provided"
          checked={options.updateLevels} disabled={busy}
          onChange={e => void run({ ...options, updateLevels: e.target.checked })} />
        {summary && <div className="mt-3" role="status">
          <strong>{summary.added} to add · {summary.updated} to update · {summary.skipped} skipped</strong>
          <div>{summary.definitions} definitions, {summary.levels} levels</div>
          <div>{summary.newCards} new cards, {summary.changedCards} changed cards</div>
        </div>}
        {error && <Alert className="mt-3" variant="danger">{error}</Alert>}
      </Modal.Body>}
      <Modal.Footer>
        <Button variant="secondary" disabled={busy} onClick={() => setOptions(undefined)}>Cancel</Button>
        {options && error && <Button disabled={busy} onClick={() => void run(options)}>Preview again</Button>}
        <Button disabled={busy || !summary || !(summary.added + summary.updated)}
          onClick={() => options && void run(options, true)}>Confirm import</Button>
      </Modal.Footer>
    </Modal>
  </>;
}
