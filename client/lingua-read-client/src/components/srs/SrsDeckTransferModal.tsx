import { useId, useState } from 'react';
import { Alert, Button, Form, Table } from 'react-bootstrap';
import { Modal } from '../SessionPortals';
import { saveAs } from 'file-saver';
import {
  exportSrsDeck, importSrsDeck, previewSrsDeckImport,
  type SrsNamedDeck, type SrsPortableDeck, type SrsPortableImport,
} from '../../utils/api/srsDeckTools';

type Props = {
  mode: 'import' | 'export';
  languageId: number;
  deckId: number | null;
  decks: SrsNamedDeck[];
  onHide: () => void;
  onImported: () => void;
};

const OUTCOMES: Record<string, string> = {
  new_term: 'Create term and card', saved_term: 'Add card to saved term',
  existing_card: 'Skip existing card', removed_card: 'Skip removed card', already_imported: 'Skip previously imported card',
  ambiguous_term: 'Skip ambiguous term', ignored_term: 'Skip ignored term',
};

export default function SrsDeckTransferModal({ mode, languageId, deckId, decks, onHide, onImported }: Props) {
  const id = useId();
  const [portable, setPortable] = useState<SrsPortableDeck>();
  const [progress, setProgress] = useState(false);
  const [destination, setDestination] = useState(deckId ?? 0);
  const [preview, setPreview] = useState<SrsPortableImport>();
  const [result, setResult] = useState<SrsPortableImport>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const hasProgress = portable?.cards?.some(card => card?.progress != null) ?? false;

  async function loadFile(file?: File) {
    setError('');
    setPortable(undefined);
    setPreview(undefined);
    setResult(undefined);
    setProgress(false);
    if (!file) return;
    setBusy(true);
    try {
      if (file.size > 15_900_000) throw new Error('Choose a LinguaRead package smaller than 16 MB.');
      const data: unknown = JSON.parse(await file.text());
      if (!data || typeof data !== 'object' || !('version' in data) || data.version !== 1 ||
          !('cards' in data) || !Array.isArray(data.cards)) throw new Error('Choose a version 1 LinguaRead deck package.');
      setPortable(data as SrsPortableDeck);
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not read the file.');
    } finally {
      setBusy(false);
    }
  }

  async function submit() {
    if (busy) return;
    setBusy(true);
    setError('');
    try {
      if (mode === 'export') {
        const data = await exportSrsDeck(languageId, deckId, progress);
        const title = (data.name ?? 'deck').replace(/[^\p{L}\p{N}\s_-]/gu, '').trim() || 'deck';
        saveAs(new Blob([JSON.stringify(data)], { type: 'application/json' }), `${title}.linguaread.json`);
        onHide();
      } else if (portable) {
        const request = { package: portable, deckId: destination, restoreProgress: progress };
        if (preview) {
          setResult(await importSrsDeck(languageId, request));
          onImported();
        } else {
          setPreview(await previewSrsDeckImport(languageId, request));
        }
      }
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not transfer the deck.');
      if (mode === 'import') setPreview(undefined);
    } finally {
      setBusy(false);
    }
  }

  return (
    <Modal show onHide={() => { if (!busy) onHide(); }} size="lg" aria-labelledby={`${id}-title`}>
      <Modal.Header closeButton={!busy}>
        <Modal.Title id={`${id}-title`}>{mode === 'import' ? 'Import deck' : 'Export deck'}</Modal.Title>
      </Modal.Header>
      <Modal.Body>
        {mode === 'export' ? <>
          <p>Download a LinguaRead package with this deck’s terms, definitions, examples, tags, and flags.</p>
          <Form.Check id={`${id}-progress`} label="Include review history and scheduling" checked={progress} disabled={busy}
            onChange={event => setProgress(event.target.checked)} />
        </> : !result ? <>
          <Form.Group controlId={`${id}-file`} className="mb-3">
            <Form.Label>LinguaRead deck package</Form.Label>
            <Form.Control type="file" accept=".json,application/json" disabled={busy}
              onChange={event => { void loadFile((event.target as HTMLInputElement).files?.[0]); }} />
          </Form.Group>
          <Form.Group controlId={`${id}-destination`} className="mb-3">
            <Form.Label>Destination deck</Form.Label>
            <Form.Select value={destination} disabled={busy} onChange={event => {
              setDestination(Number(event.target.value));
              setPreview(undefined);
            }}>
              {decks.map(deck => <option key={deck.deckId} value={deck.deckId}>{deck.name}</option>)}
            </Form.Select>
          </Form.Group>
          <Form.Check id={`${id}-progress`} label="Restore available review history and scheduling" checked={progress}
            disabled={busy || !hasProgress} onChange={event => { setProgress(event.target.checked); setPreview(undefined); }} />
          <p className="small text-muted mt-2">Cards start as new by default. Import preserves existing cards, definitions, daily allowances, and your active streak. Transferred reviews appear in your history and statistics.</p>
          {preview && <>
            <p role="status">{preview.additions ?? 0} ready to import, {preview.skipped ?? 0} skipped.</p>
            <div className="overflow-auto" style={{ maxHeight: '16rem' }}>
              <Table size="sm" className="mb-0">
                <thead><tr><th scope="col">Term</th><th scope="col">Import action</th></tr></thead>
                <tbody>{preview.items?.map((row, index) => <tr key={index}>
                  <td dir="auto">{row.term}</td><td>{OUTCOMES[row.outcome ?? '']} {row.restoresProgress ? 'with progress' : ''}</td>
                </tr>)}</tbody>
              </Table>
            </div>
          </>}
        </> : <p role="status" className="mb-0">Imported {result.additions ?? 0} cards. Skipped {result.skipped ?? 0}.</p>}
        {error && <Alert variant="danger" className="mt-3 mb-0">{error}</Alert>}
      </Modal.Body>
      <Modal.Footer>
        <Button variant="secondary" disabled={busy} onClick={onHide}>{result ? 'Close' : 'Cancel'}</Button>
        {!result && <Button disabled={busy || (mode === 'import' && (!portable || preview?.additions === 0))}
          onClick={() => { void submit(); }}>
          {mode === 'export' ? 'Download package' : preview ? 'Import cards' : 'Preview import'}
        </Button>}
      </Modal.Footer>
    </Modal>
  );
}
