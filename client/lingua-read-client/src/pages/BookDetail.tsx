import { can, isMultiUser } from '../utils/accountSession';
import { StudyImage } from '../components/StudyImage';
import React, { useState, useEffect, useCallback, useMemo, useContext, useRef } from 'react'; // Add useCallback, useMemo
import { Container, Card, Button, Alert, Spinner, ListGroup, Badge, ProgressBar, Form, Dropdown } from 'react-bootstrap';
import { Modal } from '../components/SessionPortals'; // Add Form
import { useParams, useNavigate, useLocation } from 'react-router-dom';
import { LinkContainer } from 'react-router-bootstrap';
import type { Book } from '../utils/api/books';
import type { HardcoverCandidate } from '../utils/api/hardcover';
import { SettingsContext } from '../contexts/SettingsContext';
import { rememberSentenceProgress } from '../utils/sentenceProgress';

type ReadingAction = { kind: 'undo-finish'; finishedAt: string } | { kind: 'reread' };
type EditingBookDraft = { bookId?: number; title?: string | null };
type EditingTextDraft = { textId?: number; title?: string | null; content?: string | null; tag?: string };
type HardcoverMessage = { type: string; text: string };
type HardcoverModalIntent = 'match' | 'import' | 'sync';
type HardcoverModalAction = { type: 'search' } | { type: 'apply'; bookId: number } | null;
type FinishSubmitMode = 'with-rating' | 'without-rating' | null;
import {
  getBook,
  finishBook,
  undoBookFinish,
  startBookReread,
  updateBook,
  deleteBook,
  getText,
  updateText,
  deleteText,
  uploadAudiobookTracks,
  matchHardcoverBook,
  unlinkHardcoverBook,
  importHardcoverMetadata,
  syncHardcoverProgress,
  previewReSplitBook,
  reSplitBook
} from '../utils/api'; // Import new API functions + uploadAudiobookTracks
import { formatDate, libraryPath } from '../utils/helpers';
// Removed AudiobookPlayer import
import SplitPreview from '../components/library/SplitPreview';

const normalizeCoverUrl = (value: string | null | undefined): string | null => {
  if (!value) return null;
  if (/^(https?:)?\/\//i.test(value) || value.startsWith('/')) {
    return value;
  }

  return `/${value.replace(/^\/+/, '')}`;
};

const BookDetail = () => {
  const { bookId } = useParams();
  const settingsContext = useContext(SettingsContext);
  const [book, setBook] = useState<Book | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const navigate = useNavigate();
  const location = useLocation();
  const [finishingBook, setFinishingBook] = useState(false);
  const [submittingFinishMode, setSubmittingFinishMode] = useState<FinishSubmitMode>(null);
  const [showRatingModal, setShowRatingModal] = useState(false);
  const [pendingRating, setPendingRating] = useState<number | null>(null); // 0.5 .. 5.0 or null
  const [finishError, setFinishError] = useState('');
  const [readingAction, setReadingAction] = useState<ReadingAction | null>(null);
  const [savingReadingAction, setSavingReadingAction] = useState(false);
  const [readingActionError, setReadingActionError] = useState('');
  const [readingActionMessage, setReadingActionMessage] = useState('');
  const readingActionRequestRef = useRef(0);

  // State for Edit/Delete Modals and Data
  const [showEditBookModal, setShowEditBookModal] = useState(false);
  const [showEditTextModal, setShowEditTextModal] = useState(false);
  const [editingBook, setEditingBook] = useState<EditingBookDraft | null>(null);
  const [editingText, setEditingText] = useState<EditingTextDraft | null>(null);
  const [modalLoading, setModalLoading] = useState(false);
  const [modalError, setModalError] = useState('');

  // State for Audiobook Upload
  const [selectedFiles, setSelectedFiles] = useState<File[]>([]);
  const [uploadingAudio, setUploadingAudio] = useState(false);
  const [uploadError, setUploadError] = useState('');
  const [uploadSuccess, setUploadSuccess] = useState('');
  const [uploadProgress, setUploadProgress] = useState(0); // Progress state

  // Hardcover state
  const [hardcoverLoading, setHardcoverLoading] = useState(false);
  const [hardcoverModalAction, setHardcoverModalAction] = useState<HardcoverModalAction>(null);
  const [hardcoverMessage, setHardcoverMessage] = useState<HardcoverMessage | null>(null);
  const [hardcoverModalMessage, setHardcoverModalMessage] = useState<HardcoverMessage | null>(null);
  const [hardcoverCandidates, setHardcoverCandidates] = useState<HardcoverCandidate[]>([]);
  const [showHardcoverCandidates, setShowHardcoverCandidates] = useState(false);
  const [hardcoverSearchQuery, setHardcoverSearchQuery] = useState('');
  const [selectedHardcoverEditions, setSelectedHardcoverEditions] = useState<Record<number, number>>({});
  const [hardcoverModalIntent, setHardcoverModalIntent] = useState<HardcoverModalIntent>('match');

  const fetchBookRequestRef = useRef(0);
  const hardcoverRequestRef = useRef(0);

  // Re-split state
  const [showReSplitModal, setShowReSplitModal] = useState(false);
  const [reSplitMethod, setReSplitMethod] = useState('chapter');
  const [reSplitMaxSegmentSize, setReSplitMaxSegmentSize] = useState<number | string>(3000);

  const getEffectiveReSplitMaxSegmentSize = (): number => {
    const val = parseInt(String(reSplitMaxSegmentSize), 10);
    if (isNaN(val) || val < 500) return 500;
    if (val > 50000) return 50000;
    return val;
  };
  const [reSplitSubSplitOversized, setReSplitSubSplitOversized] = useState(true);
  const [reSplitLoading, setReSplitLoading] = useState(false);
  const [reSplitPreviewLoading, setReSplitPreviewLoading] = useState(false);
  const [showReSplitPreviewModal, setShowReSplitPreviewModal] = useState(false);
  const [reSplitPreviewData, setReSplitPreviewData] = useState<any>(null);
  const [reSplitError, setReSplitError] = useState('');


  const fetchBook = useCallback(async ({ silent = false }: { silent?: boolean } = {}) => { // Wrap in useCallback
    if (!bookId) return;
    const requestId = ++fetchBookRequestRef.current;
    if (!silent) {
      setLoading(true);
    }
    try {
      const data = await getBook(bookId);
      if (requestId !== fetchBookRequestRef.current) return;
      setBook(data);
      if (!silent) {
        setError('');
      }
    } catch (err: unknown) {
      if (requestId !== fetchBookRequestRef.current) return;
      if (!silent) {
        setError((err as Error)?.message || 'Failed to load book details');
      } else {
        console.error('Failed to silently refresh book details:', err);
      }
    } finally {
      if (!silent && requestId === fetchBookRequestRef.current) {
        setLoading(false);
      }
    }
  }, [bookId]); // Add bookId as dependency

  useEffect(() => {
    void fetchBook();
    return () => {
      fetchBookRequestRef.current += 1;
    };
  }, [fetchBook]); // Use fetchBook as dependency

  useEffect(() => {
    hardcoverRequestRef.current += 1;
    setHardcoverLoading(false);
    setHardcoverModalAction(null);
    setHardcoverMessage(null);
    setHardcoverModalMessage(null);
    setHardcoverCandidates([]);
    setShowHardcoverCandidates(false);
    setHardcoverSearchQuery('');
    setSelectedHardcoverEditions({});
    setHardcoverModalIntent('match');
    setShowRatingModal(false);
    setPendingRating(null);
    setFinishError('');
    setSubmittingFinishMode(null);
    setFinishingBook(false);
    setReadingAction(null);
    setSavingReadingAction(false);
    setReadingActionError('');
    setReadingActionMessage('');

    return () => {
      hardcoverRequestRef.current += 1;
      readingActionRequestRef.current += 1;
    };
  }, [bookId]);

  useEffect(() => {
    if (location.state?.audioUploadWarning) {
      setUploadError(location.state.audioUploadWarning);
    }
  }, [location.state]);

  // Sort parts by their part number (the order they were imported in)
  const sortedParts = useMemo(() => {
    if (!book || !book.parts) return [];
    return [...book.parts].sort((a, b) => (a.partNumber ?? 0) - (b.partNumber ?? 0));
  }, [book]);

  // Strict bookId narrowed for API call sites that require non-null
  const bookIdStr = bookId ?? '';

  // SettingsContext defaults to `loadingSettings: true` only when rendered outside SettingsProvider
  // (e.g. isolated unit tests). Once loaded from SettingsProvider, enforce token + sync toggles too.
  const settingsLoaded = Boolean(settingsContext && !settingsContext.loadingSettings);
  const hardcoverConfiguredInSettings = !settingsLoaded
    || (Boolean(settingsContext.settings?.hasHardcoverApiToken) && Boolean(settingsContext.settings?.hardcoverSyncEnabled));
  const isLinkedToHardcover = (!isMultiUser() || can('integrations')) && Boolean(book?.hardcoverBookId);
  const isRereading = !!book?.rereadStartedAt && !book?.isFinished;
  const canRateOnHardcover = isLinkedToHardcover && hardcoverConfiguredInSettings;

  const handleOpenFinishModal = () => {
    setPendingRating(null);
    setFinishError('');
    setSubmittingFinishMode(null);
    setShowRatingModal(true);
  };

  const handleCloseRatingModal = () => {
    if (finishingBook) return;
    setShowRatingModal(false);
    setFinishError('');
  };

  const submitFinishBook = async (rating: number | null, mode: 'with-rating' | 'without-rating') => {
    setFinishingBook(true);
    setSubmittingFinishMode(mode);
    setFinishError('');
    try {
      await finishBook(bookIdStr, rating);
      setBook(prev => prev ? { ...prev, isFinished: true } : prev);
      setReadingActionMessage('Book marked finished. Choose Undo finish from More to restore its progress.');
      setShowRatingModal(false);
      setPendingRating(null);
      await fetchBook({ silent: true });
    } catch (err: unknown) {
      setFinishError((err as Error)?.message || 'Failed to mark book as finished.');
    } finally {
      setFinishingBook(false);
      setSubmittingFinishMode(null);
    }
  };

  const openReadingAction = (action: ReadingAction) => {
    setReadingActionError('');
    setReadingAction(action);
  };

  const submitReadingAction = async () => {
    if (!readingAction || !book || savingReadingAction) return;
    const requestId = ++readingActionRequestRef.current;
    setSavingReadingAction(true);
    setReadingActionError('');
    try {
      if (readingAction.kind === 'reread') {
        const startedAt = await startBookReread(bookIdStr);
        if (requestId !== readingActionRequestRef.current) return;
        for (const section of book.parts ?? []) {
          if (section.textId != null) rememberSentenceProgress(section.textId, { cursorResetAt: startedAt });
        }
      } else {
        await undoBookFinish(bookIdStr, readingAction.finishedAt);
      }
      if (requestId !== readingActionRequestRef.current) return;
      setReadingAction(null);
      setReadingActionMessage(readingAction.kind === 'reread' ? 'Reread started.' : 'Book progress restored.');
      await fetchBook({ silent: true });
    } catch (err: unknown) {
      if (requestId === readingActionRequestRef.current) {
        setReadingActionError((err as Error)?.message || 'Could not update book progress.');
      }
    } finally {
      if (requestId === readingActionRequestRef.current) setSavingReadingAction(false);
    }
  };

  // --- Edit/Delete Handlers ---

  const handleOpenEditBookModal = () => {
    if (!book) return;
    setEditingBook({ bookId: book.bookId, title: book.title });
    setModalError('');
    setShowEditBookModal(true);
  };

  const handleOpenEditTextModal = async (textId: number | string) => {
    setModalLoading(true);
    setModalError('');
    try {
      const textData = await getText(textId);
      setEditingText({
        textId: textData.textId,
        title: textData.title,
        content: textData.content,
        tag: textData.tag || ''
      });
      setShowEditTextModal(true);
    } catch (err: unknown) {
      setModalError(`Failed to load text details: ${(err as Error)?.message}`);
    } finally {
      setModalLoading(false);
    }
  };

  const handleCloseModals = () => {
    setShowEditBookModal(false);
    setShowEditTextModal(false);
    setEditingBook(null);
    setEditingText(null);
    setModalError('');
  };

  const handleBookUpdate = async () => {
    if (!editingBook || !editingBook.title || editingBook.bookId == null) {
      setModalError('Book title cannot be empty.');
      return;
    }
    setModalLoading(true);
    setModalError('');
    try {
      await updateBook(editingBook.bookId, { title: editingBook.title });
      // Refresh book data after update
      await fetchBook();
      handleCloseModals();
    } catch (err: unknown) {
      setModalError(`Failed to update book: ${(err as Error)?.message}`);
    } finally {
      setModalLoading(false);
    }
  };

  const handleTextUpdate = async () => {
    if (!editingText || !editingText.title || !editingText.content || editingText.textId == null) {
      setModalError('Text title and content cannot be empty.');
      return;
    }
    setModalLoading(true);
    setModalError('');
    try {
      await updateText(editingText.textId, {
        title: editingText.title,
        content: editingText.content,
        tag: editingText.tag || null // Send null if tag is empty
      });
      // Refresh book data to show updated text title/info in the list
      await fetchBook();
      handleCloseModals();
    } catch (err: unknown) {
      setModalError(`Failed to update text: ${(err as Error)?.message}`);
    } finally {
      setModalLoading(false);
    }
  };

  const handleBookDelete = async () => {
    if (!book) return;
    if (window.confirm(`Are you sure you want to delete the book "${book.title}"? This cannot be undone.`)) {
      setLoading(true); // Use main loading indicator
      setError('');
      try {
        await deleteBook(bookIdStr);
        navigate(libraryPath(book.folderId)); // Back to the book's Library folder after deletion
      } catch (err: unknown) {
        setError(`Failed to delete book: ${(err as Error)?.message}. Ensure all parts are deleted first if necessary.`);
        setLoading(false);
      }
      // No finally setLoading(false) because we navigate away on success
    }
  };

  const handleTextDelete = async (textId: number | string, textTitle: string) => {
    if (window.confirm(`Are you sure you want to delete the text part "${textTitle}"? This cannot be undone.`)) {
      setLoading(true); // Use main loading indicator for simplicity
      setError('');
      try {
        await deleteText(textId);
        // Refresh book data to remove the text from the list
        await fetchBook();
      } catch (err: unknown) {
        setError(`Failed to delete text part: ${(err as Error)?.message}`);
      } finally {
        setLoading(false);
      }
    }
  };

  // --- End Edit/Delete Handlers ---

  // --- Audiobook Upload Handlers ---
  const handleFileChange = (event: React.ChangeEvent<HTMLInputElement>) => {
    setSelectedFiles(Array.from(event.target.files || [])); // Convert FileList to Array
    setUploadError(''); // Clear previous errors on new selection
    setUploadSuccess('');
  };

  const handleAudioUpload = async () => {
    if (selectedFiles.length === 0) {
      setUploadError('Please select one or more audio files to upload.');
      return;
    }

    setUploadingAudio(true);
    setUploadError('');
    setUploadSuccess('');

    // Sort files naturally by name to ensure 1.mp3 comes before 10.mp3 if 2.mp3 exists, etc.
    const sortedFiles = [...selectedFiles].sort((a, b) =>
      a.name.localeCompare(b.name, undefined, { numeric: true, sensitivity: 'base' })
    );

    try {
      setUploadSuccess(`Uploading ${sortedFiles.length} audio track${sortedFiles.length > 1 ? 's' : ''}...`);
      setUploadProgress(0);

      const formData = new FormData();
      sortedFiles.forEach(f => formData.append('Files', f));

      await uploadAudiobookTracks(bookIdStr, formData, (progress) => {
        setUploadProgress(progress);
      });

      setUploadSuccess(`Successfully uploaded ${sortedFiles.length} audio track(s).`);
      setUploadProgress(0);

      setSelectedFiles([]);
      // Refresh book data to show the new tracks
      await fetchBook();
    } catch (err: unknown) {
      setUploadError((err as Error)?.message || 'Failed to process audiobook upload.');
    } finally {
      setUploadingAudio(false);
      // Clear the file input visually (important for UX)
      const fileInput = document.getElementById('audiobook-upload-input') as HTMLInputElement | null;
      if (fileInput) {
        fileInput.value = '';
      }
    }
  };
  // --- End Audiobook Upload Handlers ---

  const getActiveEditionId = (candidate: HardcoverCandidate): number | undefined => {
    const editions = candidate.editions ?? [];
    const selected = candidate.bookId != null ? selectedHardcoverEditions[candidate.bookId] : undefined;
    if (selected != null) {
      return selected;
    }
    if (
      candidate.bookId != null &&
      candidate.bookId === book?.hardcoverBookId &&
      book.hardcoverEditionId != null &&
      editions.some(e => e.editionId === book.hardcoverEditionId)
    ) {
      return book.hardcoverEditionId;
    }
    return candidate.editionId ?? editions[0]?.editionId ?? undefined;
  };

  const handleCloseHardcoverModal = () => {
    if (hardcoverLoading) return;
    hardcoverRequestRef.current += 1;
    setShowHardcoverCandidates(false);
    setHardcoverModalMessage(null);
    setHardcoverModalAction(null);
  };

  const handleHardcoverMatch = async () => {
    const requestId = ++hardcoverRequestRef.current;
    setHardcoverLoading(true);
    setHardcoverMessage(null);
    setHardcoverModalMessage(null);
    try {
      const result = await matchHardcoverBook(bookIdStr);
      if (requestId !== hardcoverRequestRef.current) return;
      if (result.applied) {
        setHardcoverMessage({ type: 'success', text: result.message || 'Matched Hardcover book.' });
        await fetchBook({ silent: true });
      } else {
        setHardcoverModalIntent('match');
        setHardcoverSearchQuery(book?.title ?? '');
        setSelectedHardcoverEditions({});
        setHardcoverCandidates(result.candidates || []);
        setHardcoverModalMessage({ type: 'warning', text: result.message || 'Review Hardcover candidates.' });
        setShowHardcoverCandidates(true);
      }
    } catch (err: unknown) {
      if (requestId !== hardcoverRequestRef.current) return;
      setHardcoverMessage({ type: 'danger', text: (err as Error)?.message || 'Hardcover match failed.' });
    } finally {
      if (requestId === hardcoverRequestRef.current) {
        setHardcoverLoading(false);
      }
    }
  };

  const handleHardcoverSearch = async (event?: React.FormEvent) => {
    event?.preventDefault();
    const trimmed = hardcoverSearchQuery.trim();
    if (!trimmed || hardcoverLoading) return;
    const requestId = ++hardcoverRequestRef.current;
    setHardcoverLoading(true);
    setHardcoverModalAction({ type: 'search' });
    setHardcoverModalMessage(null);
    try {
      const result = await matchHardcoverBook(bookIdStr, { query: trimmed });
      if (requestId !== hardcoverRequestRef.current) return;
      const candidates = result.candidates || [];
      setHardcoverCandidates(candidates);
      setSelectedHardcoverEditions({});
      setShowHardcoverCandidates(true);
      if (!candidates.length) {
        setHardcoverModalMessage({ type: 'warning', text: result.message || 'No Hardcover candidates found.' });
      }
    } catch (err: unknown) {
      if (requestId !== hardcoverRequestRef.current) return;
      setHardcoverCandidates([]);
      setSelectedHardcoverEditions({});
      setHardcoverModalMessage({ type: 'danger', text: (err as Error)?.message || 'Hardcover search failed.' });
    } finally {
      if (requestId === hardcoverRequestRef.current) {
        setHardcoverLoading(false);
        setHardcoverModalAction(null);
      }
    }
  };

  const handleHardcoverImport = async () => {
    const requestId = ++hardcoverRequestRef.current;
    setHardcoverLoading(true);
    setHardcoverMessage(null);
    setHardcoverModalMessage(null);
    try {
      const result = await importHardcoverMetadata(bookIdStr);
      if (requestId !== hardcoverRequestRef.current) return;
      if (result.success) {
        setHardcoverMessage({ type: 'success', text: result.message || 'Imported Hardcover metadata.' });
        await fetchBook({ silent: true });
      } else {
        setHardcoverModalIntent('import');
        setHardcoverSearchQuery(book?.title ?? '');
        setSelectedHardcoverEditions({});
        setHardcoverCandidates(result.candidates || []);
        setHardcoverModalMessage({ type: 'warning', text: result.message || 'Review Hardcover candidates.' });
        setShowHardcoverCandidates(true);
      }
    } catch (err: unknown) {
      if (requestId !== hardcoverRequestRef.current) return;
      setHardcoverMessage({ type: 'danger', text: (err as Error)?.message || 'Hardcover metadata import failed.' });
    } finally {
      if (requestId === hardcoverRequestRef.current) {
        setHardcoverLoading(false);
      }
    }
  };

  const handleHardcoverSync = async () => {
    const requestId = ++hardcoverRequestRef.current;
    setHardcoverLoading(true);
    setHardcoverMessage(null);
    setHardcoverModalMessage(null);
    try {
      const result = await syncHardcoverProgress(bookIdStr);
      if (requestId !== hardcoverRequestRef.current) return;

      if (!book?.hardcoverBookId && result.skipped && hardcoverConfiguredInSettings && !isRereading) {
        try {
          const matchResult = await matchHardcoverBook(bookIdStr);
          if (requestId !== hardcoverRequestRef.current) return;
          if (matchResult.applied) {
            const retrySync = await syncHardcoverProgress(bookIdStr);
            if (requestId !== hardcoverRequestRef.current) return;
            setHardcoverMessage({
              type: retrySync.success ? 'success' : 'warning',
              text: retrySync.message || 'Hardcover progress sync completed.'
            });
            await fetchBook({ silent: true });
            return;
          }
          setHardcoverModalIntent('sync');
          setHardcoverSearchQuery(book?.title ?? '');
          setSelectedHardcoverEditions({});
          setHardcoverCandidates(matchResult.candidates || []);
          setHardcoverModalMessage({
            type: 'warning',
            text: result.message || matchResult.message || 'Select a Hardcover match to sync progress.'
          });
          setShowHardcoverCandidates(true);
          return;
        } catch {
          if (requestId !== hardcoverRequestRef.current) return;
          // Fall back to showing the skipped warning if candidate lookup fails.
        }
      }

      setHardcoverMessage({
        type: result.success ? 'success' : 'warning',
        text: result.message || 'Hardcover progress sync completed.'
      });
      await fetchBook({ silent: true });
    } catch (err: unknown) {
      if (requestId !== hardcoverRequestRef.current) return;
      setHardcoverMessage({ type: 'danger', text: (err as Error)?.message || 'Hardcover progress sync failed.' });
    } finally {
      if (requestId === hardcoverRequestRef.current) {
        setHardcoverLoading(false);
      }
    }
  };

  const handleHardcoverUnlink = async () => {
    if (!window.confirm(
      `Unlink "${book?.title || 'this book'}" from Hardcover? This cancels pending Hardcover updates and preserves your local metadata and reading progress.`
    )) {
      return;
    }
    const requestId = ++hardcoverRequestRef.current;
    setHardcoverLoading(true);
    setHardcoverMessage(null);
    try {
      await unlinkHardcoverBook(bookIdStr);
      if (requestId !== hardcoverRequestRef.current) return;
      setShowHardcoverCandidates(false);
      setHardcoverCandidates([]);
      setSelectedHardcoverEditions({});
      setHardcoverModalMessage(null);
      setHardcoverMessage({ type: 'success', text: 'Unlinked Hardcover book.' });
      await fetchBook({ silent: true });
    } catch (err: unknown) {
      if (requestId !== hardcoverRequestRef.current) return;
      setHardcoverMessage({ type: 'danger', text: (err as Error)?.message || 'Failed to unlink Hardcover book.' });
    } finally {
      if (requestId === hardcoverRequestRef.current) {
        setHardcoverLoading(false);
      }
    }
  };

  const handleApplyHardcoverCandidate = async (candidate: HardcoverCandidate) => {
    if (candidate.bookId == null) return;
    const requestId = ++hardcoverRequestRef.current;
    const activeEditionId = getActiveEditionId(candidate);
    setHardcoverLoading(true);
    setHardcoverModalAction({ type: 'apply', bookId: candidate.bookId });
    setHardcoverModalMessage(null);
    try {
      const result = await matchHardcoverBook(bookIdStr, {
        hardcoverBookId: candidate.bookId,
        ...(activeEditionId != null ? { hardcoverEditionId: activeEditionId } : {})
      });
      if (requestId !== hardcoverRequestRef.current) return;

      if (!result.applied) {
        setHardcoverModalMessage({
          type: 'warning',
          text: result.message || 'Could not apply Hardcover match.'
        });
        return;
      }

      if (hardcoverModalIntent === 'import') {
        try {
          const importResult = await importHardcoverMetadata(bookIdStr);
          if (requestId !== hardcoverRequestRef.current) return;
          setShowHardcoverCandidates(false);
          setHardcoverModalMessage(null);
          setHardcoverModalIntent('match');
          setHardcoverMessage({
            type: importResult.success ? 'success' : 'warning',
            text: importResult.message || (importResult.success
              ? 'Imported Hardcover metadata.'
              : 'Matched Hardcover book, but metadata import did not complete.')
          });
        } catch (importErr: unknown) {
          if (requestId !== hardcoverRequestRef.current) return;
          setShowHardcoverCandidates(false);
          setHardcoverModalMessage(null);
          setHardcoverModalIntent('match');
          setHardcoverMessage({
            type: 'warning',
            text: `Matched Hardcover book, but metadata import failed: ${(importErr as Error)?.message || 'Unknown error.'}`
          });
        }
        await fetchBook({ silent: true });
        return;
      }

      if (hardcoverModalIntent === 'sync') {
        try {
          const syncResult = await syncHardcoverProgress(bookIdStr);
          if (requestId !== hardcoverRequestRef.current) return;
          setShowHardcoverCandidates(false);
          setHardcoverModalMessage(null);
          setHardcoverModalIntent('match');
          setHardcoverMessage({
            type: syncResult.success ? 'success' : 'warning',
            text: syncResult.message || 'Synced progress to Hardcover.'
          });
        } catch (syncErr: unknown) {
          if (requestId !== hardcoverRequestRef.current) return;
          setShowHardcoverCandidates(false);
          setHardcoverModalMessage(null);
          setHardcoverModalIntent('match');
          setHardcoverMessage({
            type: 'warning',
            text: `Matched Hardcover book, but progress sync failed: ${(syncErr as Error)?.message || 'Unknown error.'}`
          });
        }
        await fetchBook({ silent: true });
        return;
      }

      setShowHardcoverCandidates(false);
      setHardcoverModalMessage(null);
      setHardcoverModalIntent('match');
      setHardcoverMessage({
        type: 'success',
        text: result.message || 'Hardcover candidate applied.'
      });
      await fetchBook({ silent: true });
    } catch (err: unknown) {
      if (requestId !== hardcoverRequestRef.current) return;
      setHardcoverModalMessage({ type: 'danger', text: (err as Error)?.message || 'Failed to apply Hardcover candidate.' });
    } finally {
      if (requestId === hardcoverRequestRef.current) {
        setHardcoverLoading(false);
        setHardcoverModalAction(null);
      }
    }
  };

  const handleOpenReSplitModal = () => {
    setReSplitError('');
    setShowReSplitModal(true);
  };

  const handlePreviewReSplit = async () => {
    if (!bookId) return;
    setReSplitPreviewLoading(true);
    setReSplitError('');
    try {
      const preview = await previewReSplitBook(bookId, {
        splitMethod: reSplitMethod,
        maxSegmentSize: getEffectiveReSplitMaxSegmentSize(),
        subSplitOversized: reSplitSubSplitOversized
      });
      setReSplitPreviewData(preview);
      setShowReSplitPreviewModal(true);
    } catch (err: any) {
      setReSplitError(err.message || 'Failed to generate re-split preview');
    } finally {
      setReSplitPreviewLoading(false);
    }
  };

  const handleExecuteReSplit = async (chapterTitles: string[] = [], chapterGroupings: number[][] = []) => {
    if (!bookId) return;
    setReSplitLoading(true);
    setReSplitError('');
    try {
      await reSplitBook(bookId, {
        splitMethod: reSplitMethod,
        maxSegmentSize: getEffectiveReSplitMaxSegmentSize(),
        subSplitOversized: reSplitSubSplitOversized,
        chapterTitles,
        chapterGroupings
      });
      setShowReSplitPreviewModal(false);
      setShowReSplitModal(false);
      await fetchBook();
    } catch (err: any) {
      setReSplitError(err.message || 'Failed to re-split book');
    } finally {
      setReSplitLoading(false);
    }
  };

  if (loading) {
    return (
      <Container className="py-5 text-center">
        <Spinner animation="border" role="status">
          <span className="visually-hidden">Loading...</span>
        </Spinner>
      </Container>
    );
  }

  if (error) {
    return (
      <Container className="py-5">
        <Alert variant="danger">
          {error}
          <div className="mt-3">
            <Button variant="outline-primary" onClick={() => navigate(libraryPath(book?.folderId))}>
              Back to Library
            </Button>
          </div>
        </Alert>
      </Container>
    );
  }

  if (!book) {
    return (
      <Container className="py-5">
        <Alert variant="warning">
          Book not found
          <div className="mt-3">
            <Button variant="outline-primary" onClick={() => navigate(libraryPath())}>
              Back to Library
            </Button>
          </div>
        </Alert>
      </Container>
    );
  }

  const canStartReread = !!book.isFinished && sortedParts.length > 0;
  const undoFinishAt = book.undoFinishAt;
  const isUndoFinish = readingAction?.kind === 'undo-finish';

  return (
    <Container className="py-5">
      {readingActionMessage && <Alert variant="success" role="status">{readingActionMessage}</Alert>}
      <div className="d-flex justify-content-between align-items-start mb-4 gap-4 flex-wrap">
        <div className="d-flex gap-4 flex-wrap align-items-start">
          {book.coverImagePath && (
            <Card className="shadow-sm" style={{ width: 'min(220px, 100%)', flexShrink: 0 }}>
              <StudyImage className="card-img" src={normalizeCoverUrl(book.coverImagePath) ?? undefined} alt={`${book.title} cover`} />
            </Card>
          )}
          <div>
          <h1 className="mb-1">
            {book.title}
            {book.isFinished && (
              <Badge bg="success" className="ms-2 align-middle" style={{ fontSize: '0.5em' }}>
                <i className="bi bi-check-circle-fill me-1"></i>
                Completed
              </Badge>
            )}
            {isRereading && (
              <Badge bg="primary" className="ms-2 align-middle" style={{ fontSize: '0.5em' }}>
                Rereading
              </Badge>
            )}
          </h1>
          <p className="text-muted mb-2">
            Language: {book.languageName} |
            Parts: {book.parts?.length ?? 0} |
            Added: {formatDate(book.createdAt ?? '')}
          </p>
          {book.description && (
            <p className="lead">{book.description}</p>
          )}
        </div>
        </div>
        <div className="d-flex flex-column gap-2">
          {/* Add prominent reading button */}
          {sortedParts.length > 0 && (
            book.lastReadTextId ? (
              <Button
                variant="primary"
                size="lg"
                onClick={() => navigate(`/texts/${book.lastReadTextId}`)}
              >
                Continue Reading
              </Button>
            ) : (
              <Button
                variant="primary"
                size="lg"
                onClick={() => navigate(`/texts/${sortedParts[0].textId}`)}
              >
                Start Reading
              </Button>
            )
          )}
          <Button
            variant="outline-secondary"
            onClick={() => navigate(libraryPath(book.folderId))}
          >
            Back to Library
          </Button>
          {/* Finish Book button — only shown when not finished */}
          {!book.isFinished && (
            <Button
              variant="success"
              onClick={handleOpenFinishModal}
              disabled={finishingBook}
            >
              <i className="bi bi-check-circle me-1"></i>
              Finish Book
            </Button>
          )}
          <Dropdown>
            <Dropdown.Toggle id="book-more-actions" variant="outline-secondary" className="w-100">
              More
            </Dropdown.Toggle>
            <Dropdown.Menu align="end">
              {undoFinishAt && (
                <Dropdown.Item onClick={() => openReadingAction({ kind: 'undo-finish', finishedAt: undoFinishAt })}>
                  Undo finish
                </Dropdown.Item>
              )}
              {canStartReread && (
                <Dropdown.Item onClick={() => openReadingAction({ kind: 'reread' })}>Start reread</Dropdown.Item>
              )}
              {(undoFinishAt || canStartReread) && <Dropdown.Divider />}
              <Dropdown.Item onClick={handleOpenEditBookModal}>Edit Book</Dropdown.Item>
              <Dropdown.Item onClick={handleOpenReSplitModal}>Re-split Book</Dropdown.Item>
              <Dropdown.Item className="text-danger" onClick={handleBookDelete}>Delete Book</Dropdown.Item>
            </Dropdown.Menu>
          </Dropdown>
        </div>
      </div>

      {(!isMultiUser() || can('integrations')) && <Card className="shadow-sm mb-4">
        <Card.Header as="h5">Hardcover</Card.Header>
        <Card.Body>
          {hardcoverMessage && <Alert variant={hardcoverMessage.type}>{hardcoverMessage.text}</Alert>}
          <div className="mb-3">
            {book.hardcoverBookId ? (
              <div className="text-muted small">
                Linked to Hardcover book #{book.hardcoverBookId}
                {book.hardcoverEditionId != null && <> (edition #{book.hardcoverEditionId})</>}
                {' | '}
                <a
                  href={`https://hardcover.app/id/book/${book.hardcoverBookId}`}
                  target="_blank"
                  rel="noopener noreferrer"
                >
                  View on Hardcover
                </a>
                {book.hardcoverLastSyncedAt && <> | Last synced: {formatDate(book.hardcoverLastSyncedAt)}</>}
              </div>
            ) : (
              <div className="text-muted small">This book is not linked to Hardcover yet.</div>
            )}
            {(book.author || book.isbn13 || book.publisher || book.pageCount) && (
              <div className="text-muted small mt-1">
                {book.author && <>Author: {book.author} </>}
                {book.publisher && <>| Publisher: {book.publisher} </>}
                {book.isbn13 && <>| ISBN-13: {book.isbn13} </>}
                {book.pageCount && <>| Pages: {book.pageCount}</>}
              </div>
            )}
            {(book.totalWords ?? 0) > 0 && book.unknownWordPercentage != null && (
              <div className="text-muted small mt-1">
                Unknown words: {book.unknownWordPercentage.toFixed(1)}% ({book.unknownWords} of {book.totalWords})
              </div>
            )}
          </div>
          <div className="d-flex flex-wrap gap-2">
            <Button
              variant="outline-primary"
              size="sm"
              onClick={handleHardcoverMatch}
              disabled={hardcoverLoading}
            >
              {book.hardcoverBookId ? 'Re-match' : 'Match'}
            </Button>
            <Button
              variant="outline-secondary"
              size="sm"
              onClick={handleHardcoverImport}
              disabled={hardcoverLoading}
            >
              Import Missing Metadata
            </Button>
            <Button
              variant="outline-success"
              size="sm"
              onClick={handleHardcoverSync}
              disabled={hardcoverLoading}
            >
              Sync Progress
            </Button>
            {book.hardcoverBookId && (
              <Button
                variant="outline-danger"
                size="sm"
                onClick={handleHardcoverUnlink}
                disabled={hardcoverLoading}
              >
                Unlink
              </Button>
            )}
            {hardcoverLoading && <Spinner animation="border" size="sm" />}
          </div>
        </Card.Body>
      </Card>}

      <Card className="shadow-sm mb-4">
        <Card.Header as="h5" className="d-flex flex-wrap align-items-center justify-content-between gap-2">
          Book Sections
          {isRereading && (
            <span className="small text-muted">
              {sortedParts.filter(part => part.isFinished).length} of {sortedParts.length} finished
            </span>
          )}
        </Card.Header>
        <ListGroup variant="flush">
          {sortedParts.map((part, index) => (
            <LinkContainer key={part.textId} to={`/texts/${part.textId}`}>
              <ListGroup.Item
                action
                className="d-flex justify-content-between align-items-center"
              >
              {/* text-start: .App centres text globally, which centred title and meta against each other */}
              <div className="text-start">
                 <h6 className="mb-0">
                   {part.title}
                   {isRereading && part.isFinished && (
                     <i className="bi bi-check-circle-fill text-success ms-2" role="img" aria-label="Finished this pass" />
                   )}
                 </h6>
                <small className="text-muted">
                  Added: {formatDate(part.createdAt ?? '')}
                  {(part.totalWords ?? 0) > 0 && part.unknownWordPercentage != null && (
                    <span className="ms-2" title={`${part.unknownWords} of ${part.totalWords} word tokens not yet known`}>
                      · {part.unknownWordPercentage.toFixed(1)}% new
                    </span>
                  )}
                </small>
              </div>
              <div>
                <Badge bg="primary" pill className="me-2">
                  Part {part.partNumber}
                </Badge>
                {/* Add Edit/Delete Text Buttons */}
                <Button
                  variant="outline-secondary"
                  size="sm"
                  className="me-1"
                  onClick={(e) => {
                    e.preventDefault(); // Prevent navigation
                    e.stopPropagation(); // Prevent ListGroup item click
                    if (part.textId != null) handleOpenEditTextModal(part.textId);
                  }}
                >
                  Edit
                </Button>
                <Button
                  variant="outline-danger"
                  size="sm"
                  onClick={(e) => {
                    e.preventDefault(); // Prevent navigation
                    e.stopPropagation(); // Prevent ListGroup item click
                    if (part.textId != null) handleTextDelete(part.textId, part.title ?? '');
                  }}
                >
                  Delete
                </Button>
              </div>
              </ListGroup.Item>
            </LinkContainer>
          ))}
        </ListGroup>
      </Card>

      {/* Audiobook Upload Section */}
      {(!isMultiUser() || can('audio')) && <Card className="shadow-sm mb-4">
        <Card.Header as="h5">Audiobook</Card.Header>
        <Card.Body>
          {uploadError && <Alert variant="danger">{uploadError}</Alert>}
          {uploadSuccess && <Alert variant="success">{uploadSuccess}</Alert>}
          <Form>
            <Form.Group controlId="audiobook-upload-input" className="mb-3">
              <Form.Label>Upload Audio Tracks</Form.Label>
              <Form.Control
                type="file"
                multiple
                accept=".mp3,.m4b,.m4a,.ogg,.flac,.wav"
                onChange={handleFileChange}
                disabled={uploadingAudio}
              />
              <Form.Text className="text-muted">
                Select one or more audio files (MP3, M4B, M4A, OGG, FLAC, WAV) for the audiobook. They will be ordered based on upload sequence or filename.
              </Form.Text>
            </Form.Group>
            <Button
              variant="info"
              onClick={handleAudioUpload}
              disabled={uploadingAudio || selectedFiles.length === 0}
            >
              {uploadingAudio ? (
                <>
                  <Spinner size="sm" animation="border" className="me-2" />
                  Uploading...
                </>
              ) : (
                'Upload Selected Tracks'
              )}
            </Button>
            {uploadingAudio && (
              <div className="mt-3">
                <ProgressBar now={uploadProgress} label={`${uploadProgress}%`} animated variant="info" />
              </div>
            )}
          </Form>

          {/* Offline audio downloads are paused until caching is fixed. */}
        </Card.Body>
      </Card>}

      {/* Removed Audiobook Player integration */}

      {(book.parts?.length ?? 0) === 0 && (
        <Alert variant="info">
          This book doesn't have any parts yet.
        </Alert>
      )}

      <Modal
        show={readingAction !== null}
        onHide={() => { if (!savingReadingAction) setReadingAction(null); }}
        backdrop={savingReadingAction ? 'static' : true}
        keyboard={!savingReadingAction}
        aria-labelledby="book-reading-action-title"
      >
        <Modal.Header closeButton={!savingReadingAction}>
          <Modal.Title id="book-reading-action-title">{isUndoFinish ? 'Undo finish' : 'Start reread'}</Modal.Title>
        </Modal.Header>
        <Modal.Body>
          <p className="mb-0">
            {isUndoFinish
              ? 'Restore the section progress from before you marked this book finished.'
              : 'Begin a new reading pass at the first section. Your reading totals, bookmarks, and audiobook position are kept.'}
          </p>
          {isUndoFinish && isLinkedToHardcover && (
            <p className="text-muted mt-2 mb-0">Edit any status or rating already synced directly on Hardcover.</p>
          )}
          {readingActionError && <Alert variant="danger" className="mt-3 mb-0">{readingActionError}</Alert>}
        </Modal.Body>
        <Modal.Footer>
          <Button variant="outline-secondary" disabled={savingReadingAction} onClick={() => setReadingAction(null)}>
            Cancel
          </Button>
          <Button disabled={savingReadingAction} onClick={submitReadingAction}>
            {savingReadingAction ? 'Saving…' : isUndoFinish ? 'Undo finish' : 'Start reread'}
          </Button>
        </Modal.Footer>
      </Modal>

      {/* Finish Book / Rating Modal */}
      <Modal
        show={showRatingModal}
        onHide={handleCloseRatingModal}
        backdrop={finishingBook ? 'static' : true}
        keyboard={!finishingBook}
      >
        <Modal.Header closeButton={!finishingBook}>
          <Modal.Title>Finish book</Modal.Title>
        </Modal.Header>
        <Modal.Body>
          <p>
            Mark <strong>{book.title}</strong> as completed?
          </p>
          {canRateOnHardcover ? (
            <>
              <p className="text-muted small mb-2">
                Optionally rate it on Hardcover. Half-star ratings are supported.
              </p>
              <StarRatingPicker
                value={pendingRating}
                onChange={setPendingRating}
                disabled={finishingBook}
              />
            </>
          ) : (
            <p className="text-muted small mb-0">
              {!isLinkedToHardcover
                ? 'Link this book to Hardcover to sync ratings.'
                : !settingsContext.settings?.hasHardcoverApiToken
                  ? 'Add a Hardcover API token in Settings to sync ratings.'
                  : 'Enable Hardcover sync in Settings to sync ratings.'}
            </p>
          )}
          {finishError && (
            <Alert variant="danger" className="mt-3 mb-0">
              {finishError}
            </Alert>
          )}
        </Modal.Body>
        <Modal.Footer>
          <Button
            variant="outline-secondary"
            onClick={handleCloseRatingModal}
            disabled={finishingBook}
          >
            Cancel
          </Button>
          {canRateOnHardcover ? (
            <>
              <Button
                variant="outline-success"
                onClick={() => submitFinishBook(null, 'without-rating')}
                disabled={finishingBook}
              >
                {submittingFinishMode === 'without-rating' ? <Spinner size="sm" animation="border" className="me-2" /> : null}
                Finish without rating
              </Button>
              <Button
                variant="success"
                onClick={() => submitFinishBook(pendingRating, 'with-rating')}
                disabled={finishingBook || pendingRating == null}
              >
                {submittingFinishMode === 'with-rating' ? <Spinner size="sm" animation="border" className="me-2" /> : null}
                Finish with rating
              </Button>
            </>
          ) : (
            <Button
              variant="success"
              onClick={() => submitFinishBook(null, 'without-rating')}
              disabled={finishingBook}
            >
              {submittingFinishMode === 'without-rating' ? <Spinner size="sm" animation="border" className="me-2" /> : null}
              Finish book
            </Button>
          )}
        </Modal.Footer>
      </Modal>

      <Modal
        show={showHardcoverCandidates}
        onHide={handleCloseHardcoverModal}
        backdrop={hardcoverLoading ? 'static' : true}
        keyboard={!hardcoverLoading}
        size="lg"
      >
        <Modal.Header closeButton={!hardcoverLoading}>
          <Modal.Title>Review Hardcover Matches</Modal.Title>
        </Modal.Header>
        <Modal.Body>
          <Form onSubmit={handleHardcoverSearch} className="mb-3">
            <div className="d-flex gap-2">
              <Form.Control
                type="text"
                aria-label="Search Hardcover"
                placeholder="Search by title, author, ISBN-13, or Hardcover URL / ID"
                value={hardcoverSearchQuery}
                onChange={(e) => setHardcoverSearchQuery(e.target.value)}
                disabled={hardcoverLoading}
              />
              <Button
                type="submit"
                variant="outline-primary"
                disabled={hardcoverLoading || !hardcoverSearchQuery.trim()}
              >
                {hardcoverModalAction?.type === 'search' && (
                  <Spinner size="sm" animation="border" className="me-1" />
                )}
                Search
              </Button>
            </div>
          </Form>
          {hardcoverModalMessage && (
            <Alert variant={hardcoverModalMessage.type} className="mb-3">
              {hardcoverModalMessage.text}
            </Alert>
          )}
          {hardcoverCandidates.length === 0 ? (
            !hardcoverLoading && !hardcoverModalMessage && (
              <Alert variant="info">No candidates were returned by Hardcover.</Alert>
            )
          ) : (
            <ListGroup>
              {hardcoverCandidates.map(candidate => {
                const editions = candidate.editions ?? [];
                const activeEditionId = getActiveEditionId(candidate);
                const activeEdition = editions.find(e => e.editionId === activeEditionId);
                const displayPages = activeEdition?.pages ?? candidate.pages;
                const displayIsbn = activeEdition?.isbn13 ?? candidate.isbn13;
                const isCurrentMatch = candidate.bookId != null && candidate.bookId === book.hardcoverBookId;
                const isApplyingCandidate =
                  hardcoverModalAction?.type === 'apply' && hardcoverModalAction.bookId === candidate.bookId;

                return (
                  <ListGroup.Item key={candidate.bookId} className="d-flex justify-content-between align-items-start gap-3">
                    <div className="flex-grow-1">
                      <h6 className="mb-1 d-flex align-items-center gap-2 flex-wrap">
                        <span>{candidate.title}</span>
                        {isCurrentMatch && (
                          <Badge bg="secondary" pill>Current match</Badge>
                        )}
                      </h6>
                      <div className="text-muted small">
                        {candidate.author && <>Author: {candidate.author} </>}
                        {activeEdition?.language && <>| Language: {activeEdition.language} </>}
                        {activeEdition?.format && <>| Format: {activeEdition.format} </>}
                        {displayPages && <>| Pages: {displayPages} </>}
                        {displayIsbn && <>| ISBN-13: {displayIsbn} </>}
                        | Confidence: {Math.round((candidate.score || 0) * 100)}%
                      </div>
                      {editions.length > 1 && candidate.bookId != null && (
                        <Form.Select
                          size="sm"
                          aria-label={`Edition for ${candidate.title}`}
                          className="mt-2"
                          value={activeEditionId ?? ''}
                          onChange={(e) => {
                            const rawValue = e.target.value;
                            if (rawValue === '') return;
                            const nextId = Number(rawValue);
                            if (Number.isInteger(nextId) && nextId > 0 && candidate.bookId != null) {
                              setSelectedHardcoverEditions(prev => ({ ...prev, [candidate.bookId!]: nextId }));
                            }
                          }}
                          disabled={hardcoverLoading}
                        >
                          {editions.map(ed => (
                            <option key={ed.editionId} value={ed.editionId}>
                              {[
                                ed.language || ed.languageCode || 'Unknown language',
                                ed.format || 'Edition',
                                ed.pages ? `${ed.pages}p` : null,
                                ed.publisher,
                                ed.isbn13
                              ].filter(Boolean).join(' · ')}
                            </option>
                          ))}
                        </Form.Select>
                      )}
                    </div>
                    <Button
                      size="sm"
                      variant="primary"
                      onClick={() => handleApplyHardcoverCandidate(candidate)}
                      disabled={hardcoverLoading || candidate.bookId == null}
                    >
                      {isApplyingCandidate && (
                        <Spinner size="sm" animation="border" className="me-1" />
                      )}
                      Use This Match
                    </Button>
                  </ListGroup.Item>
                );
              })}
            </ListGroup>
          )}
        </Modal.Body>
      </Modal>

      {/* Edit Book Modal */}
      <Modal show={showEditBookModal} onHide={handleCloseModals}>
        <Modal.Header closeButton>
          <Modal.Title>Edit Book Title</Modal.Title>
        </Modal.Header>
        <Modal.Body>
          {modalError && <Alert variant="danger">{modalError}</Alert>}
          <Form>
            <Form.Group className="mb-3" controlId="editBookTitle">
              <Form.Label>Title</Form.Label>
              <Form.Control
                type="text"
                value={editingBook?.title || ''}
                onChange={(e) => setEditingBook((prev: any) => ({ ...prev, title: e.target.value }))}
                required
                disabled={modalLoading}
              />
            </Form.Group>
          </Form>
        </Modal.Body>
        <Modal.Footer>
          <Button variant="secondary" onClick={handleCloseModals} disabled={modalLoading}>
            Cancel
          </Button>
          <Button variant="primary" onClick={handleBookUpdate} disabled={modalLoading}>
            {modalLoading ? <Spinner size="sm" animation="border" /> : 'Save Changes'}
          </Button>
        </Modal.Footer>
      </Modal>

      {/* Edit Text Modal */}
      <Modal show={showEditTextModal} onHide={handleCloseModals} size="lg">
        <Modal.Header closeButton>
          <Modal.Title>Edit Text Part</Modal.Title>
        </Modal.Header>
        <Modal.Body>
          {modalError && <Alert variant="danger">{modalError}</Alert>}
          {editingText && (
            <Form>
              <Form.Group className="mb-3" controlId="editTextTitle">
                <Form.Label>Title</Form.Label>
                <Form.Control
                  type="text"
                  value={editingText.title ?? ''}
                  onChange={(e) => setEditingText(prev => prev ? { ...prev, title: e.target.value } : prev)}
                  required
                  disabled={modalLoading}
                />
              </Form.Group>
              <Form.Group className="mb-3" controlId="editTextContent">
                <Form.Label>Content</Form.Label>
                <Form.Control
                  as="textarea"
                  rows={10}
                  value={editingText.content ?? ''}
                  onChange={(e) => setEditingText(prev => prev ? { ...prev, content: e.target.value } : prev)}
                  required
                  disabled={modalLoading}
                />
              </Form.Group>
              <Form.Group className="mb-3" controlId="editTextTag">
                <Form.Label>Tag (Optional)</Form.Label>
                <Form.Control
                  type="text"
                  value={editingText.tag}
                  onChange={(e) => setEditingText((prev: any) => ({ ...prev, tag: e.target.value }))}
                  maxLength={100}
                  disabled={modalLoading}
                />
              </Form.Group>
            </Form>
          )}
        </Modal.Body>
        <Modal.Footer>
          <Button variant="secondary" onClick={handleCloseModals} disabled={modalLoading}>
            Cancel
          </Button>
          <Button variant="primary" onClick={handleTextUpdate} disabled={modalLoading}>
            {modalLoading ? <Spinner size="sm" animation="border" /> : 'Save Changes'}
          </Button>
        </Modal.Footer>
      </Modal>

      {/* Re-split Book Modal */}
      <Modal 
        show={showReSplitModal} 
        onHide={() => { if (!reSplitLoading && !reSplitPreviewLoading) setShowReSplitModal(false); }} 
        className="split-preview-modal" 
        centered
      >
        <Modal.Header closeButton={!reSplitLoading && !reSplitPreviewLoading} className="split-preview-header">
          <Modal.Title className="split-preview-title">⚙️ Re-split Book Options</Modal.Title>
        </Modal.Header>
        <Modal.Body className="split-preview-body">
          <div className="preview-summary-card mb-4" style={{ borderLeft: '4px solid #f0883e', background: 'rgba(240, 136, 62, 0.05)' }}>
            <div className="small-label" style={{ color: '#f0883e', fontWeight: 'bold' }}>⚠️ Destructive Action Warning</div>
            <p className="mb-0 text-muted" style={{ fontSize: '0.9rem', color: '#f3f3f6' }}>
              Re-splitting a book is a <strong>destructive operation</strong>. It will recreate the book's text parts from the raw content stored in the database. This will <strong>reset your reading progress</strong> for this book, and any existing sentence progress, audio sync, or bookmarks will be permanently deleted.
            </p>
          </div>

          {reSplitError && <Alert variant="danger">{reSplitError}</Alert>}

          <Form>
            <Form.Group className="mb-3" controlId="reSplitMethodSelect">
              <Form.Label>Split Method</Form.Label>
              <Form.Select
                value={reSplitMethod}
                onChange={(e) => setReSplitMethod(e.target.value)}
                disabled={reSplitLoading || reSplitPreviewLoading}
                style={{ background: 'rgba(0, 0, 0, 0.2)', border: '1px solid rgba(255, 255, 255, 0.08)', color: '#fff' }}
              >
                <option value="chapter" style={{ background: '#1e1e24' }}>By Chapters (Auto-detect)</option>
                <option value="paragraph" style={{ background: '#1e1e24' }}>By Paragraphs</option>
                <option value="sentence" style={{ background: '#1e1e24' }}>By Sentences</option>
                <option value="length" style={{ background: '#1e1e24' }}>By Character Length</option>
              </Form.Select>
              <Form.Text className="text-muted">
                Choose how to split the book content. Chapter splitting is highly recommended.
              </Form.Text>
            </Form.Group>

            {reSplitMethod === 'chapter' && (
              <Form.Group className="mb-3" controlId="reSplitSubSplitOversizedCheckbox">
                <Form.Check
                  type="checkbox"
                  id="re-split-checkbox-subsplit"
                  label="Sub-split large chapters"
                  checked={reSplitSubSplitOversized}
                  onChange={(e) => setReSplitSubSplitOversized(e.target.checked)}
                  disabled={reSplitLoading || reSplitPreviewLoading}
                />
                <Form.Text className="text-muted block">
                  Splits oversized chapters into readable chunks.
                </Form.Text>
              </Form.Group>
            )}

            <Form.Group className="mb-3" controlId="reSplitMaxSegmentSizeInput">
              <Form.Label>
                {reSplitMethod === 'chapter' ? 'Maximum Chapter Segment Size' : 'Maximum Size Per Section'}
              </Form.Label>
              <Form.Control
                type="number"
                min="500"
                max="50000"
                step="any"
                value={reSplitMaxSegmentSize}
                onChange={(e) => setReSplitMaxSegmentSize(e.target.value)}
                onBlur={() => {
                  const val = parseInt(String(reSplitMaxSegmentSize), 10);
                  if (isNaN(val) || val < 500) {
                    setReSplitMaxSegmentSize(500);
                  } else if (val > 50000) {
                    setReSplitMaxSegmentSize(50000);
                  } else {
                    setReSplitMaxSegmentSize(val);
                  }
                }}
                onWheel={(e) => e.currentTarget.blur()}
                onKeyDown={(e) => {
                  if (e.key === 'ArrowUp') {
                    e.preventDefault();
                    const parsed = parseInt(String(reSplitMaxSegmentSize), 10);
                    if (isNaN(parsed) || parsed < 500) {
                      setReSplitMaxSegmentSize(500);
                    } else {
                      setReSplitMaxSegmentSize(Math.min(50000, parsed + 500));
                    }
                  } else if (e.key === 'ArrowDown') {
                    e.preventDefault();
                    const parsed = parseInt(String(reSplitMaxSegmentSize), 10);
                    if (isNaN(parsed) || parsed <= 500) {
                      setReSplitMaxSegmentSize(500);
                    } else {
                      setReSplitMaxSegmentSize(Math.max(500, parsed - 500));
                    }
                  }
                }}
                disabled={reSplitLoading || reSplitPreviewLoading}
                style={{ background: 'rgba(0, 0, 0, 0.2)', border: '1px solid rgba(255, 255, 255, 0.08)', color: '#fff' }}
              />
              <Form.Text className="text-muted">
                Max characters per segment (500-50,000).
              </Form.Text>
            </Form.Group>
          </Form>
        </Modal.Body>
        <Modal.Footer className="split-preview-footer">
          <Button
            variant="outline-secondary"
            onClick={() => setShowReSplitModal(false)}
            disabled={reSplitLoading || reSplitPreviewLoading}
          >
            Cancel
          </Button>
          <Button
            variant="outline-primary"
            onClick={handlePreviewReSplit}
            disabled={reSplitLoading || reSplitPreviewLoading}
          >
            {reSplitPreviewLoading ? (
              <>
                <Spinner size="sm" animation="border" className="me-2" />
                Analyzing Book...
              </>
            ) : (
              'Preview Chapters'
            )}
          </Button>
          <Button
            variant="danger"
            onClick={() => handleExecuteReSplit([])}
            disabled={reSplitLoading || reSplitPreviewLoading}
          >
            {reSplitLoading ? (
              <>
                <Spinner size="sm" animation="border" className="me-2" />
                Re-splitting...
              </>
            ) : (
              'Quick Re-split'
            )}
          </Button>
        </Modal.Footer>
      </Modal>

      <SplitPreview
        show={showReSplitPreviewModal}
        onHide={() => setShowReSplitPreviewModal(false)}
        previewData={reSplitPreviewData}
        onConfirm={handleExecuteReSplit}
        submitting={reSplitLoading}
      />

    </Container>
  );
};

// Star rating picker — 1-5 stars with half-star precision (0.5 increments).
// Click a star or its left half to set the rating; clicking the currently
// active value clears it back to "no rating".
const StarRatingPicker = ({ value, onChange, disabled }: { value: number | null; onChange: (v: number | null) => void; disabled?: boolean }) => {
  const stars = [1, 2, 3, 4, 5];
  const handleClick = (selected: number) => {
    if (disabled) return;
    onChange(value === selected ? null : selected);
  };

  const renderStar = (i: number) => {
    const fullThreshold = i;
    const halfThreshold = i - 0.5;
    let icon = 'bi-star';
    if (value != null && value >= fullThreshold) icon = 'bi-star-fill';
    else if (value != null && value >= halfThreshold) icon = 'bi-star-half';

    return (
      <span
        key={i}
        role="presentation"
        style={{
          position: 'relative',
          display: 'inline-block',
          width: '1.6rem',
          fontSize: '1.6rem',
          cursor: disabled ? 'not-allowed' : 'pointer',
          color: '#ffc107',
          lineHeight: 1,
        }}
      >
        <i className={`bi ${icon}`} aria-hidden="true"></i>
        {/* Left half-star clickable region */}
        <button
          type="button"
          aria-label={`Rate ${halfThreshold} of 5`}
          disabled={disabled}
          onClick={() => handleClick(halfThreshold)}
          style={{
            position: 'absolute',
            left: 0,
            top: 0,
            width: '50%',
            height: '100%',
            background: 'transparent',
            border: 'none',
            padding: 0,
            cursor: disabled ? 'not-allowed' : 'pointer',
          }}
        />
        {/* Right full-star clickable region */}
        <button
          type="button"
          aria-label={`Rate ${fullThreshold} of 5`}
          disabled={disabled}
          onClick={() => handleClick(fullThreshold)}
          style={{
            position: 'absolute',
            left: '50%',
            top: 0,
            width: '50%',
            height: '100%',
            background: 'transparent',
            border: 'none',
            padding: 0,
            cursor: disabled ? 'not-allowed' : 'pointer',
          }}
        />
      </span>
    );
  };

  return (
    <div className="d-flex align-items-center gap-2">
      <div>{stars.map(renderStar)}</div>
      <span className="text-muted small">
        {value == null ? 'No rating' : `${value} / 5`}
      </span>
    </div>
  );
};

export default BookDetail;
