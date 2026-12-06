import { useCallback, useEffect, useState } from 'react';
import { Alert, Badge, Button, Card, Col, Container, Row, Spinner } from 'react-bootstrap';
import { Link } from 'react-router-dom';
import { getSrsDecks, type SrsDeckSummary } from '../utils/api/srs';
import './SrsDeckBrowser.css';

type FetchState = {
  token: number;
  decks: SrsDeckSummary[];
  error: string | null;
} | null;

export default function SrsDecks() {
  const [reloadToken, setReloadToken] = useState(0);
  const [fetchState, setFetchState] = useState<FetchState>(null);

  const retry = useCallback(() => {
    setReloadToken(token => token + 1);
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    getSrsDecks(controller.signal)
      .then(data => {
        if (!controller.signal.aborted) {
          setFetchState({ token: reloadToken, decks: data ?? [], error: null });
        }
      })
      .catch(err => {
        if (!controller.signal.aborted) {
          setFetchState({
            token: reloadToken,
            decks: [],
            error: err instanceof Error ? err.message : 'Failed to load flashcard decks.',
          });
        }
      });
    return () => controller.abort();
  }, [reloadToken]);

  const loading = fetchState?.token !== reloadToken;
  const decks = fetchState?.decks ?? [];
  const error = fetchState?.token === reloadToken ? fetchState.error : null;

  return (
    <main className="container py-4 srs-decks-page">
      <Container fluid className="px-0">
        <div className="d-flex flex-wrap align-items-center justify-content-between gap-2 mb-4">
          <div>
            <h1 className="h2 mb-1">Flashcard decks</h1>
            <p className="text-muted mb-0">
              Browse every card in a language deck, fix translations or examples, and preview cards without starting a review.
            </p>
          </div>
          <Link to="/srs" className="btn btn-outline-secondary">
            Card Review
          </Link>
        </div>

        {loading && (
          <div className="text-center py-5">
            <Spinner animation="border" role="status">
              <span className="visually-hidden">Loading flashcard decks...</span>
            </Spinner>
          </div>
        )}

        {!loading && error && (
          <Alert variant="danger" className="d-flex flex-wrap align-items-center justify-content-between gap-2">
            <span>{error}</span>
            <Button type="button" size="sm" variant="outline-danger" onClick={retry}>
              Retry
            </Button>
          </Alert>
        )}

        {!loading && !error && decks.length === 0 && (
          <Card className="text-center py-4">
            <Card.Body>
              <h2 className="h5 mb-2">No flashcard decks yet</h2>
              <p className="text-muted mb-3">
                Save words while reading or configure deck options to create your first language deck.
              </p>
              <Link to="/library" className="btn btn-primary">
                Go to Library
              </Link>
            </Card.Body>
          </Card>
        )}

        {!loading && !error && decks.length > 0 && (
          <Row xs={1} md={2} lg={3} className="g-3">
            {decks.map(deck => {
              const total = deck.totalCards ?? 0;
              const due = deck.dueCount ?? 0;
              const available = deck.availableTodayCount ?? 0;
              return (
                <Col key={deck.languageId}>
                  <Card className="h-100 srs-deck-summary-card">
                    <Card.Body className="d-flex flex-column">
                      <div className="d-flex align-items-start justify-content-between gap-2 mb-3">
                        <div>
                          <h2 className="h5 mb-0" dir="auto">{deck.languageName}</h2>
                          {deck.languageCode && (
                            <small className="text-muted text-uppercase">{deck.languageCode}</small>
                          )}
                        </div>
                        <Badge bg="secondary">{total.toLocaleString()} total</Badge>
                      </div>

                      <dl className="row small mb-3 g-1">
                        <dt className="col-7 text-muted fw-normal">Total cards</dt>
                        <dd className="col-5 text-end fw-semibold mb-0">{total.toLocaleString()}</dd>
                        <dt className="col-7 text-muted fw-normal">Due</dt>
                        <dd className="col-5 text-end fw-semibold mb-0">{due.toLocaleString()}</dd>
                        <dt className="col-7 text-muted fw-normal">Available to study today</dt>
                        <dd className="col-5 text-end fw-semibold mb-0">{available.toLocaleString()}</dd>
                      </dl>

                      <div className="mt-auto d-flex flex-wrap gap-2">
                        <Link
                          to={`/srs/decks/${deck.languageId}`}
                          className="btn btn-primary btn-sm flex-grow-1"
                        >
                          Browse cards
                        </Link>
                        <Link
                          to={`/srs?languageId=${deck.languageId}`}
                          className="btn btn-outline-secondary btn-sm"
                        >
                          Study
                        </Link>
                      </div>
                    </Card.Body>
                  </Card>
                </Col>
              );
            })}
          </Row>
        )}
      </Container>
    </main>
  );
}
