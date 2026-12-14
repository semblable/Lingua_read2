import { useId, useState, type FormEvent } from 'react';
import { Alert, Button, Form } from 'react-bootstrap';
import { Modal } from '../SessionPortals';
import { deleteSrsNamedDeck, saveSrsNamedDeck, type SrsNamedDeck } from '../../utils/api/srsDeckTools';

type Props = {
  languageId: number;
  deckId: number | null;
  decks: SrsNamedDeck[];
  disabled: boolean;
  onSelect: (deckId: number | null) => void;
  onChanged: (deckId: number | null) => void;
  guard: (action: () => void) => void;
};

export default function SrsNamedDeckControl({ languageId, deckId, decks, disabled, onSelect, onChanged, guard }: Props) {
  const fieldId = useId();
  const titleId = useId();
  const [dialog, setDialog] = useState<'new' | 'rename' | 'remove' | null>(null);
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const selected = decks.find(deck => deck.deckId === deckId);
  const canEdit = selected?.deckId != null && selected.deckId > 0;

  function open(action: typeof dialog) {
    guard(() => {
      setName(action === 'rename' ? selected?.name ?? '' : '');
      setError('');
      setDialog(action);
    });
  }

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!dialog || busy) return;
    setBusy(true);
    setError('');
    try {
      if (dialog === 'remove' && selected?.deckId != null) {
        await deleteSrsNamedDeck(languageId, selected.deckId);
        onChanged(null);
      } else {
        const deck = await saveSrsNamedDeck(languageId, name.trim(), dialog === 'rename' ? selected?.deckId : undefined);
        onChanged(deck.deckId ?? null);
      }
      setDialog(null);
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not save this deck.');
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="d-flex flex-wrap gap-2 align-items-center">
      <Form.Label htmlFor={fieldId} className="small mb-0">Card deck</Form.Label>
      <Form.Select id={fieldId} size="sm" className="w-auto mw-100" value={deckId ?? ''} disabled={disabled}
        onChange={event => onSelect(event.target.value === '' ? null : Number(event.target.value))}>
        <option value="">All decks</option>
        {decks.map(deck => <option key={deck.deckId} value={deck.deckId}>{deck.name} ({deck.totalCards ?? 0})</option>)}
      </Form.Select>
      <Button size="sm" variant="outline-secondary" disabled={disabled} onClick={() => open('new')}>New deck</Button>
      {canEdit && <>
        <Button size="sm" variant="outline-secondary" disabled={disabled} onClick={() => open('rename')}>Rename deck</Button>
        <Button size="sm" variant="outline-secondary" disabled={disabled} onClick={() => open('remove')}>Remove deck</Button>
      </>}
      <Modal show={dialog !== null} animation={false} onHide={() => { if (!busy) setDialog(null); }} aria-labelledby={titleId}>
        <Form onSubmit={submit}>
          <Modal.Header closeButton={!busy}>
            <Modal.Title id={titleId}>{dialog === 'remove' ? 'Remove deck' : dialog === 'rename' ? 'Rename deck' : 'New deck'}</Modal.Title>
          </Modal.Header>
          <Modal.Body>
            {dialog === 'remove' ? <p>Remove “{selected?.name}” and its saved searches? Its cards will move to Default with their schedules and review history.</p> : (
              <Form.Group controlId={`${fieldId}-name`}>
                <Form.Label>Deck name</Form.Label>
                <Form.Control autoFocus maxLength={80} required value={name} onChange={event => setName(event.target.value)} />
              </Form.Group>
            )}
            {error && <Alert variant="danger" className="mt-3 mb-0">{error}</Alert>}
          </Modal.Body>
          <Modal.Footer>
            <Button variant="secondary" disabled={busy} onClick={() => setDialog(null)}>Cancel</Button>
            <Button type="submit" variant={dialog === 'remove' ? 'danger' : 'primary'}
              disabled={busy || (dialog !== 'remove' && !name.trim())}>{dialog === 'remove' ? 'Remove deck' : 'Save deck'}</Button>
          </Modal.Footer>
        </Form>
      </Modal>
    </div>
  );
}
