import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { Alert, Badge, Button, Form, Pagination, Spinner, Tab, Tabs } from 'react-bootstrap';
import { Modal } from '../SessionPortals';
import { WORD_STATUS_LABELS, WORD_STATUS_VARIANTS, type WordStatus } from '../../types/wordStatus';
import {
  createSrsDeckCard,
  getSrsDeckSavedTerms,
  type SrsCreateDeckCardResult,
  type SrsDeckSavedTermsPage,
} from '../../utils/api/srs';
import { splitCardTags } from '../../utils/srsDeckBrowserQuery';

type Props = {
  show: boolean;
  languageId: number;
  deckId: number | null;
  languageName: string;
  availableTags: string[];
  knownCardAction?: string;
  onHide: () => void;
  onCardCreatedOrOpened: (result: SrsCreateDeckCardResult) => void;
  onOpenExistingCard: (cardId: number, term: string, isRemoved: boolean) => void;
};

type BodyProps = Omit<Props, 'show'> & {
  titleId: string;
  onBusyChange: (busy: boolean) => void;
};

type TermsFetchState = {
  key: string;
  data: SrsDeckSavedTermsPage | null;
  error: string | null;
} | null;

const TERM_STATUS_OPTIONS: ReadonlyArray<{ value: number; label: string }> = [
  { value: 1, label: '1 — New' },
  { value: 2, label: '2 — Learning' },
  { value: 3, label: '3 — Familiar' },
  { value: 4, label: '4 — Advanced' },
];

function SrsAddDeckCardModalBody({
  languageId,
  deckId,
  languageName,
  availableTags,
  knownCardAction,
  titleId,
  onBusyChange,
  onHide,
  onCardCreatedOrOpened,
  onOpenExistingCard,
}: BodyProps) {
  const [activeTab, setActiveTab] = useState<'from-terms' | 'create-term'>('from-terms');

  // Saved-terms search state
  const [termSearchInput, setTermSearchInput] = useState('');
  const [debouncedSearch, setDebouncedSearch] = useState('');
  const [onlyWithoutCard, setOnlyWithoutCard] = useState(false);
  const [termsPage, setTermsPage] = useState(1);
  const [termsReloadToken, setTermsReloadToken] = useState(0);
  const [termsFetch, setTermsFetch] = useState<TermsFetchState>(null);
  const [addingWordId, setAddingWordId] = useState<number | null>(null);
  const [termsActionError, setTermsActionError] = useState<string | null>(null);

  // Create-new-term state
  const [newTerm, setNewTerm] = useState('');
  const [newTranslation, setNewTranslation] = useState('');
  const [newWordStatus, setNewWordStatus] = useState(1);
  const [newExampleSentence, setNewExampleSentence] = useState('');
  const [newTagsInput, setNewTagsInput] = useState('');
  const [submittingNew, setSubmittingNew] = useState(false);
  const [createError, setCreateError] = useState<string | null>(null);

  const tagListId = useId();
  const mountedRef = useRef(true);
  const submittingRef = useRef(false);
  const searchInputRef = useRef<HTMLInputElement | null>(null);
  const newTermInputRef = useRef<HTMLInputElement | null>(null);
  const busy = addingWordId !== null || submittingNew;
  const retireKnown = (knownCardAction ?? 'keep').toLowerCase() === 'suspend';

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
      onBusyChange(false);
    };
  }, [onBusyChange]);

  useEffect(() => {
    onBusyChange(busy);
  }, [busy, onBusyChange]);

  useEffect(() => {
    const target = activeTab === 'from-terms' ? searchInputRef.current : newTermInputRef.current;
    const timer = setTimeout(() => {
      target?.focus();
    }, 0);
    return () => clearTimeout(timer);
  }, [activeTab]);

  useEffect(() => {
    const trimmed = termSearchInput.trim();
    if (trimmed === debouncedSearch) return;
    const timer = setTimeout(() => {
      setDebouncedSearch(trimmed);
      setTermsPage(1);
    }, 250);
    return () => clearTimeout(timer);
  }, [termSearchInput, debouncedSearch]);

  const queryKey = JSON.stringify({
    languageId,
    search: debouncedSearch,
    onlyWithoutCard,
    page: termsPage,
    reloadToken: termsReloadToken,
  });

  useEffect(() => {
    if (activeTab !== 'from-terms') return;
    const controller = new AbortController();
    getSrsDeckSavedTerms(
      languageId,
      {
        search: debouncedSearch || undefined,
        onlyWithoutCard,
        page: termsPage,
        pageSize: 20,
      },
      controller.signal
    )
      .then(data => {
        if (controller.signal.aborted || !mountedRef.current) return;
        setTermsFetch({ key: queryKey, data, error: null });
      })
      .catch(err => {
        if (controller.signal.aborted || !mountedRef.current) return;
        setTermsFetch({
          key: queryKey,
          data: null,
          error: err instanceof Error ? err.message : 'Failed to load saved terms.',
        });
      });
    return () => controller.abort();
  }, [activeTab, languageId, debouncedSearch, onlyWithoutCard, termsPage, termsReloadToken, queryKey]);

  const isCurrentTerms = termsFetch?.key === queryKey;
  const termsLoading = activeTab === 'from-terms' && !isCurrentTerms;
  const isSearchPending = termSearchInput.trim() !== debouncedSearch;
  const termsData = isCurrentTerms ? termsFetch.data : (termsFetch?.data ?? null);
  const termsError = isCurrentTerms ? termsFetch.error : null;
  const termItems = termsData?.items ?? [];
  const totalPages = termsData?.totalPages ?? 0;

  const handleAddFromSavedTerm = async (wordId: number) => {
    if (submittingRef.current) return;
    submittingRef.current = true;
    setAddingWordId(wordId);
    setTermsActionError(null);
    try {
      const result = await createSrsDeckCard(languageId, { wordId, ...(deckId != null ? { deckId } : {}) });
      if (!mountedRef.current) return;
      onCardCreatedOrOpened(result);
    } catch (err) {
      if (!mountedRef.current) return;
      setTermsActionError(err instanceof Error ? err.message : 'Could not add flashcard for this term.');
    } finally {
      submittingRef.current = false;
      if (mountedRef.current) {
        setAddingWordId(null);
      }
    }
  };

  const handleSwitchToCreateWithTerm = (prefill: string) => {
    setNewTerm(prefill);
    setCreateError(null);
    setActiveTab('create-term');
  };

  const handleCreateSubmit = async (event: FormEvent) => {
    event.preventDefault();
    if (submittingRef.current) return;
    const trimmedTerm = newTerm.trim();
    if (!trimmedTerm) {
      setCreateError('Enter a term to add.');
      return;
    }

    submittingRef.current = true;
    setSubmittingNew(true);
    setCreateError(null);
    try {
      const parsedTags = splitCardTags(newTagsInput);
      const result = await createSrsDeckCard(languageId, {
        ...(deckId != null ? { deckId } : {}),
        term: trimmedTerm,
        translation: newTranslation.trim() || null,
        wordStatus: newWordStatus,
        exampleSentence: newExampleSentence.trim() || null,
        tags: parsedTags.length > 0 ? parsedTags : undefined,
      });
      if (!mountedRef.current) return;
      onCardCreatedOrOpened(result);
    } catch (err) {
      if (!mountedRef.current) return;
      setCreateError(err instanceof Error ? err.message : 'Could not create flashcard.');
    } finally {
      submittingRef.current = false;
      if (mountedRef.current) {
        setSubmittingNew(false);
      }
    }
  };

  return (
    <>
      <Modal.Header closeButton={!busy}>
        <Modal.Title id={titleId}>Add flashcard — {languageName}</Modal.Title>
      </Modal.Header>

      <Modal.Body>
        <Tabs
          activeKey={activeTab}
          onSelect={key => {
            if (!busy && (key === 'from-terms' || key === 'create-term')) {
              setActiveTab(key);
            }
          }}
          className="mb-3"
          id="srs-add-deck-card-tabs"
        >
          <Tab eventKey="from-terms" title="From saved terms">
            <div className="d-flex flex-column gap-3">
              <div className="d-flex flex-wrap align-items-end justify-content-between gap-2">
                <Form.Group controlId="add-card-term-search" className="flex-grow-1">
                  <Form.Label className="small mb-1 d-flex align-items-center gap-2">
                    <span>Search saved {languageName} terms</span>
                    {(termsLoading || isSearchPending) && termsData != null && (
                      <Spinner animation="border" size="sm" role="status" aria-label="Searching saved terms" />
                    )}
                  </Form.Label>
                  <Form.Control
                    ref={searchInputRef}
                    size="sm"
                    type="search"
                    placeholder="Search terms or translations..."
                    value={termSearchInput}
                    disabled={busy}
                    onChange={event => setTermSearchInput(event.target.value)}
                  />
                </Form.Group>

                <Form.Check
                  type="checkbox"
                  id="add-card-only-without-card"
                  label="Only terms without a flashcard"
                  checked={onlyWithoutCard}
                  disabled={busy}
                  onChange={event => {
                    setOnlyWithoutCard(event.target.checked);
                    setTermsPage(1);
                  }}
                />
              </div>

              {termsActionError && (
                <Alert variant="danger" dismissible onClose={() => setTermsActionError(null)} className="py-2 small mb-0">
                  {termsActionError}
                </Alert>
              )}

              {termsError && (
                <Alert variant="danger" className="py-2 small mb-0 d-flex flex-wrap align-items-center justify-content-between gap-2">
                  <span>{termsError}</span>
                  <Button
                    type="button"
                    size="sm"
                    variant="outline-danger"
                    disabled={busy}
                    onClick={() => setTermsReloadToken(token => token + 1)}
                  >
                    Retry
                  </Button>
                </Alert>
              )}

              {termsLoading && !termsData && (
                <div className="text-center py-4">
                  <Spinner animation="border" size="sm" role="status">
                    <span className="visually-hidden">Loading saved terms...</span>
                  </Spinner>
                </div>
              )}

              {!termsLoading && !termsError && termItems.length === 0 && (
                <div className="border rounded p-3 text-center text-muted small" data-testid="srs-add-card-empty-terms">
                  <p className="mb-2">
                    {debouncedSearch
                      ? onlyWithoutCard
                        ? `No saved ${languageName} terms without a flashcard match "${debouncedSearch}".`
                        : `No saved ${languageName} terms match "${debouncedSearch}".`
                      : onlyWithoutCard
                        ? `All saved ${languageName} terms already have flashcards.`
                        : `No saved ${languageName} terms yet.`}
                  </p>
                  <div className="d-flex flex-wrap justify-content-center gap-2">
                    {onlyWithoutCard && (
                      <Button
                        type="button"
                        size="sm"
                        variant="outline-secondary"
                        onClick={() => {
                          setOnlyWithoutCard(false);
                          setTermsPage(1);
                        }}
                      >
                        Show all saved terms
                      </Button>
                    )}
                    {debouncedSearch && (
                      <Button
                        type="button"
                        size="sm"
                        variant="outline-primary"
                        onClick={() => handleSwitchToCreateWithTerm(debouncedSearch)}
                      >
                        Create &ldquo;{debouncedSearch}&rdquo; as a new term
                      </Button>
                    )}
                  </div>
                </div>
              )}

              {termItems.length > 0 && (
                <div className="list-group" data-testid="srs-add-card-term-list">
                  {termItems.map(item => {
                    const wordId = item.wordId ?? 0;
                    const termText = item.term ?? '';
                    const statusKey = item.wordStatus as WordStatus | undefined;
                    const statusLabel = statusKey != null ? (WORD_STATUS_LABELS[statusKey] ?? String(statusKey)) : '';
                    const statusVariant = statusKey != null ? (WORD_STATUS_VARIANTS[statusKey] ?? 'secondary') : 'secondary';
                    const existingCardId = item.srsCardReviewId ?? null;
                    const isIgnored = Boolean(item.isIgnored);
                    const willCreateSuspendedKnown = existingCardId == null && !isIgnored && statusKey === 5 && retireKnown;

                    return (
                      <div
                        key={wordId}
                        className="list-group-item d-flex flex-wrap align-items-center justify-content-between gap-2"
                      >
                        <div className="min-w-0 flex-grow-1">
                          <div className="d-flex flex-wrap align-items-center gap-2">
                            <span className="fw-semibold text-break" dir="auto">{termText}</span>
                            {statusLabel && (
                              <Badge
                                bg={statusVariant}
                                text={statusVariant === 'warning' || statusVariant === 'info' ? 'dark' : undefined}
                              >
                                {statusLabel}
                              </Badge>
                            )}
                            {existingCardId != null && (
                              <Badge bg="secondary">Has card</Badge>
                            )}
                          </div>
                          <div className="small text-muted text-break" dir="auto">
                            {item.translation ? item.translation : <em>No translation</em>}
                          </div>
                          {willCreateSuspendedKnown && (
                            <div className="small text-muted">
                              Will be added suspended (Known cards retired)
                            </div>
                          )}
                        </div>

                        <div className="d-flex align-items-center gap-2">
                          {existingCardId != null ? (
                            <Button
                              type="button"
                              size="sm"
                              variant="outline-primary"
                              disabled={busy}
                              onClick={() => onOpenExistingCard(existingCardId, termText, Boolean(item.cardIsRemoved))}
                            >
                              {item.cardIsRemoved ? 'Open removed card' : 'Open card'}
                            </Button>
                          ) : isIgnored ? (
                            <span className="small text-muted">Ignored in reader</span>
                          ) : (
                            <Button
                              type="button"
                              size="sm"
                              variant="primary"
                              disabled={busy}
                              onClick={() => void handleAddFromSavedTerm(wordId)}
                            >
                              {addingWordId === wordId ? 'Adding...' : 'Add card'}
                            </Button>
                          )}
                        </div>
                      </div>
                    );
                  })}
                </div>
              )}

              {totalPages > 1 && (
                <Pagination size="sm" className="mb-0">
                  <Pagination.Prev
                    disabled={termsPage <= 1 || busy || termsLoading}
                    onClick={() => setTermsPage(p => Math.max(1, p - 1))}
                  />
                  <Pagination.Item active>{termsPage} / {totalPages}</Pagination.Item>
                  <Pagination.Next
                    disabled={termsPage >= totalPages || busy || termsLoading}
                    onClick={() => setTermsPage(p => Math.min(totalPages, p + 1))}
                  />
                </Pagination>
              )}
            </div>
          </Tab>

          <Tab eventKey="create-term" title="Create new term">
            <Form onSubmit={handleCreateSubmit} className="d-flex flex-column gap-3" data-testid="srs-create-term-form">
              {createError && (
                <Alert variant="danger" dismissible onClose={() => setCreateError(null)} className="py-2 small mb-0">
                  {createError}
                </Alert>
              )}

              <Form.Group controlId="add-card-new-term">
                <Form.Label className="small fw-semibold">Term</Form.Label>
                <Form.Control
                  ref={newTermInputRef}
                  type="text"
                  required
                  maxLength={100}
                  dir="auto"
                  placeholder={`Enter a ${languageName} term...`}
                  value={newTerm}
                  disabled={busy}
                  onChange={event => setNewTerm(event.target.value)}
                />
              </Form.Group>

              <Form.Group controlId="add-card-new-translation">
                <Form.Label className="small fw-semibold">Translation (optional)</Form.Label>
                <Form.Control
                  type="text"
                  maxLength={500}
                  dir="auto"
                  placeholder="Meaning or gloss..."
                  value={newTranslation}
                  disabled={busy}
                  onChange={event => setNewTranslation(event.target.value)}
                />
                <Form.Text className="text-muted">
                  Also saves this term and translation to your reader vocabulary. If the term already has a card, opens that card instead.
                </Form.Text>
              </Form.Group>

              <Form.Group controlId="add-card-new-status">
                <Form.Label className="small fw-semibold">Initial word status</Form.Label>
                <Form.Select
                  size="sm"
                  value={newWordStatus}
                  disabled={busy}
                  onChange={event => setNewWordStatus(Number(event.target.value))}
                >
                  {TERM_STATUS_OPTIONS.map(opt => (
                    <option key={opt.value} value={opt.value}>{opt.label}</option>
                  ))}
                </Form.Select>
              </Form.Group>

              <Form.Group controlId="add-card-new-example">
                <Form.Label className="small fw-semibold">Example sentence (optional)</Form.Label>
                <Form.Control
                  as="textarea"
                  rows={2}
                  maxLength={1000}
                  dir="auto"
                  placeholder="Sentence containing the term..."
                  value={newExampleSentence}
                  disabled={busy}
                  onChange={event => setNewExampleSentence(event.target.value)}
                />
              </Form.Group>

              <Form.Group controlId="add-card-new-tags">
                <Form.Label className="small fw-semibold">Tags (optional, comma-separated)</Form.Label>
                <Form.Control
                  type="text"
                  list={tagListId}
                  placeholder="e.g. verb, core"
                  value={newTagsInput}
                  disabled={busy}
                  onChange={event => setNewTagsInput(event.target.value)}
                />
                <datalist id={tagListId}>
                  {availableTags.map(tag => (
                    <option key={tag} value={tag} />
                  ))}
                </datalist>
              </Form.Group>

              <div className="d-flex justify-content-end gap-2">
                <Button type="button" variant="outline-secondary" disabled={busy} onClick={onHide}>
                  Cancel
                </Button>
                <Button type="submit" variant="primary" disabled={busy || !newTerm.trim()}>
                  {submittingNew ? 'Creating...' : 'Create term & card'}
                </Button>
              </div>
            </Form>
          </Tab>
        </Tabs>
      </Modal.Body>
    </>
  );
}

export default function SrsAddDeckCardModal({
  show,
  languageId,
  deckId,
  languageName,
  availableTags,
  knownCardAction,
  onHide,
  onCardCreatedOrOpened,
  onOpenExistingCard,
}: Props) {
  const [busy, setBusy] = useState(false);
  const titleId = useId();

  return (
    <Modal
      show={show}
      onHide={() => {
        if (!busy) onHide();
      }}
      backdrop={busy ? 'static' : true}
      keyboard={!busy}
      scrollable
      size="lg"
      centered
      className="srs-add-card-modal"
      aria-labelledby={titleId}
      data-testid="srs-add-deck-card-modal"
    >
      {show && (
        <SrsAddDeckCardModalBody
          languageId={languageId}
          deckId={deckId}
          languageName={languageName}
          availableTags={availableTags}
          knownCardAction={knownCardAction}
          titleId={titleId}
          onBusyChange={setBusy}
          onHide={onHide}
          onCardCreatedOrOpened={onCardCreatedOrOpened}
          onOpenExistingCard={onOpenExistingCard}
        />
      )}
    </Modal>
  );
}
