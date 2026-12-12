import { useId, useState, type FormEvent } from 'react';
import { Badge, Button, Card, Form } from 'react-bootstrap';
import { splitCardTags } from '../../utils/srsDeckBrowserQuery';
import type { SrsNamedDeck } from '../../utils/api/srsDeckTools';

const MAX_BULK_CARD_IDS = 500;

type Props = {
  selectedCount: number;
  selectedOnPageCount: number;
  availableTags: string[];
  destinations: SrsNamedDeck[];
  busy: boolean;
  removedOnly: boolean;
  onAddTags: (tags: string[], onApplied: () => void) => void;
  onRemoveTags: (tags: string[], onApplied: () => void) => void;
  onSuspend: () => void;
  onResume: () => void;
  onMove: (deckId: number) => void;
  onChangeRemoved: (removed: boolean) => void;
  onClearSelection: () => void;
};

export default function SrsBulkActionBar({
  selectedCount,
  selectedOnPageCount,
  availableTags,
  destinations,
  busy,
  removedOnly,
  onAddTags,
  onRemoveTags,
  onSuspend,
  onResume,
  onMove,
  onChangeRemoved,
  onClearSelection,
}: Props) {
  const [tagInput, setTagInput] = useState('');
  const [destination, setDestination] = useState('');
  const tagListId = useId();
  const parsedTags = splitCardTags(tagInput);
  const exceedsLimit = selectedCount > MAX_BULK_CARD_IDS;
  const actionsDisabled = busy || exceedsLimit || selectedCount === 0;
  const tagActionsDisabled = actionsDisabled || parsedTags.length === 0;
  const offPageCount = Math.max(0, selectedCount - selectedOnPageCount);

  const handleAddSubmit = (event: FormEvent) => {
    event.preventDefault();
    if (tagActionsDisabled) return;
    onAddTags(parsedTags, () => setTagInput(''));
  };

  const handleRemoveClick = () => {
    if (tagActionsDisabled) return;
    onRemoveTags(parsedTags, () => setTagInput(''));
  };

  return (
    <Card
      className="mb-3 srs-bulk-action-bar"
      role="region"
      aria-label="Bulk card actions"
      data-testid="srs-bulk-action-bar"
    >
      <Card.Body className="py-2 px-3 d-flex flex-wrap align-items-center justify-content-between gap-2">
        <div className="d-flex flex-wrap align-items-center gap-2" aria-live="polite">
          <Badge bg="primary" pill>
            {selectedCount.toLocaleString()} selected
          </Badge>
          {offPageCount > 0 && (
            <span className="small text-muted">
              ({selectedOnPageCount.toLocaleString()} on this page; {offPageCount.toLocaleString()} on other pages or hidden by filters)
            </span>
          )}
          {exceedsLimit && (
            <span className="small text-danger fw-semibold">
              Select at most {MAX_BULK_CARD_IDS} cards at once
            </span>
          )}
          <Button
            type="button"
            size="sm"
            variant="link"
            className="text-decoration-none px-1 py-0 srs-bulk-clear-btn"
            disabled={busy}
            onClick={onClearSelection}
          >
            Clear selection
          </Button>
        </div>

        <div className="d-flex flex-wrap align-items-center gap-2">
          {!removedOnly && <>
          <Form onSubmit={handleAddSubmit} className="d-flex flex-wrap flex-sm-nowrap align-items-center gap-1 flex-grow-1">
            <Form.Control
              size="sm"
              type="text"
              list={tagListId}
              aria-label="Bulk tags"
              placeholder="Tags (comma-separated)"
              value={tagInput}
              disabled={busy}
              className="flex-grow-1"
              style={{ minWidth: '8.5rem', maxWidth: '15rem' }}
              onChange={event => setTagInput(event.target.value)}
            />
            <datalist id={tagListId}>
              {availableTags.map(tag => (
                <option key={tag} value={tag} />
              ))}
            </datalist>
            <div className="d-flex align-items-center gap-1 flex-shrink-0">
              <Button
                type="submit"
                size="sm"
                variant="outline-primary"
                disabled={tagActionsDisabled}
              >
                Add tags
              </Button>
              <Button
                type="button"
                size="sm"
                variant="outline-secondary"
                disabled={tagActionsDisabled}
                onClick={handleRemoveClick}
              >
                Remove tags
              </Button>
            </div>
          </Form>

          <div className="d-flex flex-wrap align-items-center gap-1">
            <Button
              type="button"
              size="sm"
              variant="outline-secondary"
              disabled={actionsDisabled}
              onClick={onSuspend}
            >
              Suspend
            </Button>
            <Button
              type="button"
              size="sm"
              variant="outline-success"
              disabled={actionsDisabled}
              onClick={onResume}
            >
              Resume
            </Button>
          </div>
          {destinations.length > 0 && <Form className="d-flex flex-wrap align-items-center gap-1"
            onSubmit={event => {
              event.preventDefault();
              if (!actionsDisabled && destination !== '') onMove(Number(destination));
            }}>
            <Form.Select size="sm" className="w-auto mw-100" aria-label="Move destination" value={destination}
              disabled={actionsDisabled} onChange={event => setDestination(event.target.value)}>
              <option value="">Choose a deck</option>
              {destinations.map(deck => <option key={deck.deckId} value={deck.deckId}>{deck.name}</option>)}
            </Form.Select>
            <Button size="sm" variant="outline-secondary" type="submit" disabled={actionsDisabled || destination === '' ||
              !destinations.some(deck => deck.deckId === Number(destination))}>Move selected</Button>
          </Form>}
          </>}
          <Button type="button" size="sm" variant={removedOnly ? 'outline-success' : 'outline-danger'}
            disabled={actionsDisabled} onClick={() => onChangeRemoved(!removedOnly)}>
            {removedOnly ? 'Restore selected' : 'Remove from flashcards'}
          </Button>
        </div>
      </Card.Body>
    </Card>
  );
}
