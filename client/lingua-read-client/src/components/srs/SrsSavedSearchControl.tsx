import { useEffect, useId, useState, type FormEvent } from 'react';
import { Alert, Button, Form } from 'react-bootstrap';
import { Modal } from '../SessionPortals';
import { deleteSrsSavedSearch, getSrsSavedSearches, saveSrsSavedSearch, type SrsSavedDeckSearch } from '../../utils/api/srsDeckTools';
import { savedDeckFilters, type DeckBrowserState } from '../../utils/srsDeckBrowserQuery';

type Props = {
  languageId: number;
  revision: number;
  state: DeckBrowserState;
  onLoad: (search: SrsSavedDeckSearch) => void;
};

export default function SrsSavedSearchControl({ languageId, revision, state, onLoad }: Props) {
  const fieldId = useId();
  const titleId = useId();
  const [searches, setSearches] = useState<SrsSavedDeckSearch[]>([]);
  const [selectedId, setSelectedId] = useState<number>();
  const [localRevision, setLocalRevision] = useState(0);
  const [dialog, setDialog] = useState<'new' | 'update' | 'remove' | null>(null);
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const [loadError, setLoadError] = useState('');
  const [error, setError] = useState('');
  const selected = searches.find(search => search.searchId === selectedId);

  useEffect(() => {
    const controller = new AbortController();
    getSrsSavedSearches(languageId, controller.signal).then(result => {
      if (controller.signal.aborted) return;
      setSearches(result);
      setLoadError('');
    }).catch(problem => {
      if (!controller.signal.aborted) setLoadError(problem instanceof Error ? problem.message : 'Could not load saved searches.');
    });
    return () => controller.abort();
  }, [languageId, revision, localRevision]);

  function open(action: typeof dialog) {
    setName(action === 'update' ? selected?.name ?? '' : '');
    setError('');
    setDialog(action);
  }

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!dialog || busy) return;
    setBusy(true);
    setError('');
    try {
      if (dialog === 'remove' && selectedId != null) {
        await deleteSrsSavedSearch(languageId, selectedId);
        setSelectedId(undefined);
      } else {
        const search = await saveSrsSavedSearch(languageId, {
          name: name.trim(), deckId: state.deckId, filters: savedDeckFilters(state),
        }, dialog === 'update' ? selectedId : undefined);
        setSelectedId(search.searchId);
      }
      setLocalRevision(previous => previous + 1);
      setDialog(null);
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not save this search.');
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="d-flex flex-wrap gap-2 align-items-center">
      <Form.Label htmlFor={fieldId} className="small mb-0">Saved searches</Form.Label>
      <Form.Select id={fieldId} size="sm" className="w-auto mw-100" value={selected?.searchId ?? ''}
        onChange={event => setSelectedId(Number(event.target.value) || undefined)}>
        <option value="">Choose a search</option>
        {searches.map(search => <option key={search.searchId} value={search.searchId}>{search.name}</option>)}
      </Form.Select>
      <Button size="sm" variant="outline-secondary" disabled={!selected} onClick={() => { if (selected) onLoad(selected); }}>Run search</Button>
      <Button size="sm" variant="outline-secondary" onClick={() => open('new')}>Save search</Button>
      {selected && <>
        <Button size="sm" variant="outline-secondary" onClick={() => open('update')}>Update saved search</Button>
        <Button size="sm" variant="outline-secondary" onClick={() => open('remove')}>Delete saved search</Button>
      </>}
      {loadError && <span className="small text-danger" role="status">{loadError}</span>}
      <Modal show={dialog !== null} animation={false} onHide={() => { if (!busy) setDialog(null); }} aria-labelledby={titleId}>
        <Form onSubmit={submit}>
          <Modal.Header closeButton={!busy}>
            <Modal.Title id={titleId}>{dialog === 'remove' ? 'Delete saved search' : dialog === 'update' ? 'Update saved search' : 'Save search'}</Modal.Title>
          </Modal.Header>
          <Modal.Body>
            {dialog === 'remove' ? <p>Delete “{selected?.name}”?</p> : <>
              <p>Save the current deck, filters, and sort order.</p>
              <Form.Group controlId={`${fieldId}-name`}>
                <Form.Label>Search name</Form.Label>
                <Form.Control autoFocus maxLength={80} required value={name} onChange={event => setName(event.target.value)} />
              </Form.Group>
            </>}
            {error && <Alert variant="danger" className="mt-3 mb-0">{error}</Alert>}
          </Modal.Body>
          <Modal.Footer>
            <Button variant="secondary" disabled={busy} onClick={() => setDialog(null)}>Cancel</Button>
            <Button type="submit" variant={dialog === 'remove' ? 'danger' : 'primary'}
              disabled={busy || (dialog !== 'remove' && !name.trim())}>{dialog === 'remove' ? 'Delete search' : 'Save search'}</Button>
          </Modal.Footer>
        </Form>
      </Modal>
    </div>
  );
}
