import React, { useEffect, useRef, useState } from 'react';
import { Alert, Badge, Button, Card, Form, ListGroup, Spinner } from 'react-bootstrap';
import {
  LegacyBackupApiError,
  commitLegacyBackup,
  getLegacyBackupJob,
  previewLegacyBackup,
  type LegacyBackupJobResponse,
  type LegacyBackupPreviewResponse
} from './legacyBackupImportApi';

const MAX_CLIENT_FILE_BYTES = 29 * 1024 * 1024;
const POLL_INTERVAL_MS = 1500;
const MAX_POLL_FAILURES = 5;

function isAbortError(error: unknown): boolean {
  return error instanceof Error && error.name === 'AbortError';
}

export function LegacyBackupImportCard({ onImported }: { onImported?: () => Promise<void> | void }) {
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const mountedRef = useRef(true);
  const onImportedRef = useRef(onImported);
  const [selectedFile, setSelectedFile] = useState<File | null>(null);
  const [preview, setPreview] = useState<LegacyBackupPreviewResponse | null>(null);
  const [job, setJob] = useState<LegacyBackupJobResponse | null>(null);
  const [pollTick, setPollTick] = useState(0);
  const [pollFailures, setPollFailures] = useState(0);
  const [busy, setBusy] = useState<'preview' | 'commit' | null>(null);
  const [error, setError] = useState('');

  useEffect(() => {
    onImportedRef.current = onImported;
  }, [onImported]);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  useEffect(() => {
    if (!job || (job.status !== 'queued' && job.status !== 'running')) return;
    if (pollFailures >= MAX_POLL_FAILURES) return;
    let active = true;
    const delayMs = POLL_INTERVAL_MS * Math.min(4, 1 + pollFailures);
    const timer = window.setTimeout(async () => {
      let latest: LegacyBackupJobResponse;
      try {
        latest = await getLegacyBackupJob(job.jobId);
      } catch (err) {
        if (!active || !mountedRef.current || isAbortError(err)) return;
        if (err instanceof LegacyBackupApiError && (err.status === 404 || err.status === 403)) {
          setJob(null);
          setPollFailures(0);
          setPollTick(0);
          setError(
            err.status === 404
              ? 'The server restarted or the import status expired. Refresh and check your library before trying again.'
              : err.message || 'Account access is currently paused or disabled.'
          );
          return;
        }
        setPollFailures(count => count + 1);
        setError(err instanceof Error ? err.message : 'Lost connection while checking import status.');
        setPollTick(tick => tick + 1);
        return;
      }

      if (!active || !mountedRef.current) return;
      setPollFailures(0);
      setError('');
      setJob(latest);
      if (latest.status === 'completed') {
        setPreview(null);
        setSelectedFile(null);
        if (fileInputRef.current) fileInputRef.current.value = '';
        try {
          await onImportedRef.current?.();
        } catch {
          // Isolate post-import callback failures so they never re-trigger polling or fail banners.
        }
      } else if (latest.status === 'failed') {
        setPreview(null);
      } else {
        setPollTick(tick => tick + 1);
      }
    }, delayMs);
    return () => {
      active = false;
      window.clearTimeout(timer);
    };
  }, [job, pollTick, pollFailures]);

  const handlePreview = async (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!selectedFile) return;
    if (selectedFile.size > MAX_CLIENT_FILE_BYTES) {
      setError('Backup file exceeds the 29 MB upload limit.');
      return;
    }
    setBusy('preview');
    setError('');
    setJob(null);
    setPollFailures(0);
    setPollTick(0);
    try {
      const result = await previewLegacyBackup(selectedFile);
      if (!mountedRef.current) return;
      setPreview(result);
    } catch (err) {
      if (!mountedRef.current || isAbortError(err)) return;
      setPreview(null);
      setError(err instanceof Error ? err.message : 'Could not inspect the backup file.');
    } finally {
      if (mountedRef.current) setBusy(null);
    }
  };

  const handleCommit = async () => {
    if (!preview || !preview.canImport) return;
    setBusy('commit');
    setError('');
    try {
      const started = await commitLegacyBackup(preview.previewId, preview.sha256);
      if (!mountedRef.current) return;
      setPreview(null);
      setPollFailures(0);
      setPollTick(0);
      setJob(started);
    } catch (err) {
      if (!mountedRef.current || isAbortError(err)) return;
      setError(err instanceof Error ? err.message : 'Could not start the import.');
    } finally {
      if (mountedRef.current) setBusy(null);
    }
  };

  const handleRetryPoll = () => {
    setError('');
    setPollFailures(0);
    setPollTick(tick => tick + 1);
  };

  const handleStartOver = () => {
    setJob(null);
    setPreview(null);
    setSelectedFile(null);
    setPollFailures(0);
    setPollTick(0);
    setError('');
    if (fileInputRef.current) fileInputRef.current.value = '';
  };

  const handleReset = () => {
    setPreview(null);
    setSelectedFile(null);
    setError('');
    if (job?.status === 'failed') setJob(null);
    if (fileInputRef.current) fileInputRef.current.value = '';
  };

  const isRunning = job?.status === 'queued' || job?.status === 'running';
  const pollPaused = isRunning && pollFailures >= MAX_POLL_FAILURES;

  return (
    <Card className="mt-4">
      <Card.Body>
        <h2 className="h5 mb-2">Import old LinguaRead backup</h2>
        <p className="text-muted small mb-3">
          Migrate your books, texts, vocabulary, flashcards, review history, and study preferences
          from a single-owner LinguaRead <code>.backup</code> file (April 22, 2025 or newer) into
          this empty account. Audio files, book covers, EPUB images, and saved API keys are not
          imported.
        </p>

        {error && <Alert variant="danger" role="alert">{error}</Alert>}

        {job?.status === 'completed' && job.summary && (
          <Alert variant="success" role="status">
            <div className="fw-semibold mb-1">Backup imported into your account.</div>
            <div className="small">
              Imported {job.summary.counts.books.toLocaleString()} book(s),{' '}
              {job.summary.counts.texts.toLocaleString()} text(s),{' '}
              {job.summary.counts.words.toLocaleString()} word(s),{' '}
              {job.summary.counts.srsCards.toLocaleString()} flashcard(s), and{' '}
              {job.summary.counts.srsReviewLogs.toLocaleString()} review log(s).
              {job.summary.sm2CardsUpgraded > 0 && (
                <> Upgraded {job.summary.sm2CardsUpgraded.toLocaleString()} SM-2 card(s) to FSRS.</>
              )}
              {job.summary.textsQueuedForRelink > 0 && (
                <>
                  {' '}
                  {job.summary.textsQueuedForRelink.toLocaleString()} older text(s) are re-linking
                  in the background to the latest tokenizer.
                </>
              )}
            </div>
          </Alert>
        )}

        {job?.status === 'failed' && (
          <Alert variant="danger" role="alert">
            {job.error || 'Import failed. Your account was not modified.'}
          </Alert>
        )}

        {isRunning && !pollPaused && (
          <Alert variant="info" role="status" className="d-flex align-items-center gap-2">
            <Spinner animation="border" size="sm" aria-hidden="true" />
            <span>{job.stage}…</span>
          </Alert>
        )}

        {pollPaused && (
          <Alert variant="warning" role="status" className="d-flex align-items-center justify-content-between gap-2 flex-wrap">
            <span>Status checks paused after connection errors. Your import may still be running on the server.</span>
            <div className="d-flex gap-2">
              <Button type="button" size="sm" variant="outline-dark" onClick={handleRetryPoll}>
                Retry status check
              </Button>
              <Button type="button" size="sm" variant="outline-secondary" onClick={handleStartOver}>
                Start over
              </Button>
            </div>
          </Alert>
        )}

        {!isRunning && job?.status !== 'completed' && (
          <Form onSubmit={handlePreview}>
            <Form.Group controlId="legacy-backup-file" className="mb-3">
              <Form.Label>Legacy backup file (.backup, up to 29 MB)</Form.Label>
              <Form.Control
                ref={fileInputRef}
                type="file"
                accept=".backup"
                disabled={busy !== null}
                onChange={(event: React.ChangeEvent<HTMLInputElement>) => {
                  setSelectedFile(event.target.files?.[0] ?? null);
                  setPreview(null);
                  setError('');
                  if (job?.status === 'failed') setJob(null);
                }}
              />
            </Form.Group>
            <div className="d-flex gap-2">
              <Button
                type="submit"
                variant="outline-primary"
                disabled={!selectedFile || busy !== null}
              >
                {busy === 'preview' ? (
                  <>
                    <Spinner animation="border" size="sm" className="me-2" aria-hidden="true" />
                    Inspecting backup…
                  </>
                ) : (
                  'Preview backup'
                )}
              </Button>
              {preview && (
                <Button type="button" variant="outline-secondary" onClick={handleReset} disabled={busy !== null}>
                  Clear
                </Button>
              )}
            </div>
          </Form>
        )}

        {preview && !isRunning && (
          <div className="mt-3">
            {preview.blockers.length > 0 && (
              <Alert variant="danger">
                <div className="fw-semibold mb-1">Cannot import yet:</div>
                <ul className="mb-0 ps-3">
                  {preview.blockers.map((item, idx) => (
                    <li key={idx}>{item}</li>
                  ))}
                </ul>
              </Alert>
            )}

            {preview.warnings.length > 0 && (
              <Alert variant="warning">
                <div className="fw-semibold mb-1">Automatic adjustments &amp; notes:</div>
                <ul className="mb-0 ps-3 small">
                  {preview.warnings.map((item, idx) => (
                    <li key={idx}>{item}</li>
                  ))}
                </ul>
              </Alert>
            )}

            <ListGroup className="mb-3 small">
              <ListGroup.Item className="d-flex justify-content-between">
                <span>Books / Texts</span>
                <strong>
                  {preview.counts.books.toLocaleString()} / {preview.counts.texts.toLocaleString()}
                </strong>
              </ListGroup.Item>
              <ListGroup.Item className="d-flex justify-content-between">
                <span>Words / Translations</span>
                <strong>
                  {preview.counts.words.toLocaleString()} / {preview.counts.wordTranslations.toLocaleString()}
                </strong>
              </ListGroup.Item>
              <ListGroup.Item className="d-flex justify-content-between">
                <span>Flashcards / Review logs / Mined sentences</span>
                <strong>
                  {preview.counts.srsCards.toLocaleString()} / {preview.counts.srsReviewLogs.toLocaleString()} /{' '}
                  {preview.counts.srsPhrases.toLocaleString()}
                </strong>
              </ListGroup.Item>
              <ListGroup.Item className="d-flex justify-content-between">
                <span>Folders / Tags / Goals / Bookmarks</span>
                <strong>
                  {preview.counts.folders.toLocaleString()} / {preview.counts.tags.toLocaleString()} /{' '}
                  {preview.counts.goals.toLocaleString()} / {preview.counts.bookmarks.toLocaleString()}
                </strong>
              </ListGroup.Item>
              {preview.backupLatestMigration && (
                <ListGroup.Item className="d-flex justify-content-between">
                  <span>Backup schema</span>
                  <code>{preview.backupLatestMigration}</code>
                </ListGroup.Item>
              )}
            </ListGroup>

            {(preview.mappedLanguages.length > 0 || preview.missingLanguages.length > 0) && (
              <div className="mb-3 small">
                <div className="fw-semibold mb-1">Languages in backup</div>
                <div className="d-flex flex-wrap gap-2">
                  {preview.mappedLanguages.map(lang => (
                    <Badge bg="success" key={lang.sourceLanguageId}>
                      {lang.sourceName} ({lang.sourceCode}) → {lang.targetName}
                    </Badge>
                  ))}
                  {preview.missingLanguages.map(lang => (
                    <Badge bg="danger" key={lang.sourceLanguageId}>
                      Missing: {lang.sourceName} ({lang.sourceCode})
                    </Badge>
                  ))}
                </div>
              </div>
            )}

            <Button
              type="button"
              variant="primary"
              disabled={!preview.canImport || busy !== null}
              onClick={handleCommit}
            >
              {busy === 'commit' ? (
                <>
                  <Spinner animation="border" size="sm" className="me-2" aria-hidden="true" />
                  Starting import…
                </>
              ) : (
                'Import into this account'
              )}
            </Button>
          </div>
        )}
      </Card.Body>
    </Card>
  );
}
