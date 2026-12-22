import { useCallback, useEffect, useId, useMemo, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { Alert, Button, Form, Spinner } from 'react-bootstrap';
import { Modal } from '../SessionPortals';
import { type Blocker } from 'react-router-dom';
import { ApiError } from '../../utils/api/client';
import { can, isMultiUser } from '../../utils/accountSession';
import {
  generateSrsCardExamples, getSrsCardExamples, previewSrsCard, saveSrsCardContent,
  type SrsCardContent, type SrsCardContentUpdate, type SrsCardExampleOptions,
  type SrsCardPreview as SrsCardPreviewData, type SrsExampleSuggestion,
} from '../../utils/api/srsCardContent';
import { useBeforeUnloadGuard } from '../../hooks/useBeforeUnloadGuard';
import DictionaryLookup, { type ReaderDictionary } from '../reader/DictionaryLookup';
import SrsCardPreview from './SrsCardPreview';
import SrsRetranslateTray from './SrsRetranslateTray';
import UnsavedChangesModal from './UnsavedChangesModal';
import UnsavedNavigationBlocker from './UnsavedNavigationBlocker';

type Props = {
  cardId: number;
  term: string;
  currentExampleId?: number;
  sourceLanguageCode?: string;
  targetLanguageCode?: string;
  wordTranslationProvider?: string;
  dictionaries?: readonly ReaderDictionary[] | null;
  sentenceContext?: string;
  mode?: 'card' | 'examples' | 'find-example';
  variant?: 'modal' | 'inline';
  onDirtyChange?: (dirty: boolean) => void;
  dirtyRef?: React.MutableRefObject<boolean>;
  focusEditorRef?: React.MutableRefObject<(() => void) | null>;
  onClose: () => void;
  onSaved: (content: SrsCardContent, meta?: { exampleSentenceDisabled: boolean }) => void;
};

type Choice = {
  value: string;
  example: NonNullable<SrsCardContentUpdate['example']>;
};

type AdditionalExample = NonNullable<SrsCardContentUpdate['additionalExamples']>[number];

const maxSentenceLength = 1000;
const maxAdditionalExamples = 12;

const messageFrom = (error: unknown, fallback: string) => error instanceof Error ? error.message : fallback;

const suggestionChoice = (source: 'text' | 'ai', suggestion: SrsExampleSuggestion, index: number): Choice => ({
  value: `${source}-${index}`,
  example: { sentence: suggestion.sentence, textId: suggestion.textId },
});

const describeSavedExample = (options: SrsCardExampleOptions): string => {
  if (options.exampleSentenceDisabled) return 'Examples turned off';
  const selected = options.saved?.find(p => p.srsPhraseId === options.selectedExamplePhraseId);
  if (selected?.sentence) return selected.sentence;
  return 'No primary example selected';
};

export default function SrsCardEditor({
  cardId,
  term,
  currentExampleId,
  sourceLanguageCode,
  targetLanguageCode = 'EN',
  wordTranslationProvider,
  dictionaries,
  sentenceContext,
  mode = 'card',
  variant = 'modal',
  onDirtyChange,
  dirtyRef,
  focusEditorRef,
  onClose,
  onSaved,
}: Props) {
  const providerActionsAvailable = !isMultiUser() || can('providers');
  const titleId = useId();
  const formId = useId();
  const [options, setOptions] = useState<SrsCardExampleOptions | null>(null);
  const [translation, setTranslation] = useState('');
  const [retranslateOpen, setRetranslateOpen] = useState(false);
  const [retranslateManualContext, setRetranslateManualContext] = useState<string | undefined>(undefined);
  const retranslateTriggerRef = useRef<HTMLButtonElement | null>(null);
  const translationInputRef = useRef<HTMLTextAreaElement | null>(null);
  const editorContainerRef = useRef<HTMLDivElement | null>(null);
  const [choice, setChoice] = useState<Choice | null>(null);
  const [autoChoiceValue, setAutoChoiceValue] = useState<string | null>(null);
  const choseExampleRef = useRef(false);
  const [manualSentence, setManualSentence] = useState('');
  const [texts, setTexts] = useState<SrsExampleSuggestion[] | null>(null);
  const [extraExamples, setExtraExamples] = useState<Map<string, AdditionalExample>>(() => new Map());
  const [generated, setGenerated] = useState<SrsExampleSuggestion[]>([]);
  const [lookingUp, setLookingUp] = useState<'texts' | 'ai' | null>(null);
  const [saving, setSaving] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [suggestionError, setSuggestionError] = useState<string | null>(null);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [conflictCurrent, setConflictCurrent] = useState<SrsCardExampleOptions | null>(null);
  const [confirmDiscardOpen, setConfirmDiscardOpen] = useState(false);
  const [blockedNav, setBlockedNav] = useState<Blocker | null>(null);
  const internalDirtyRef = useRef(false);
  const restoreFocusOnDiscardCloseRef = useRef(false);
  const currentExampleIdRef = useRef(currentExampleId);

  useEffect(() => {
    currentExampleIdRef.current = currentExampleId;
  }, [currentExampleId]);

  // Preview state (card mode only)
  const [previewOpen, setPreviewOpen] = useState(false);
  const [previewData, setPreviewData] = useState<SrsCardPreviewData | null>(null);
  const [previewLoading, setPreviewLoading] = useState(false);
  const [previewError, setPreviewError] = useState<string | null>(null);
  const [previewReloadToken, setPreviewReloadToken] = useState(0);

  const focusEditor = useCallback(() => {
    if (translationInputRef.current) {
      translationInputRef.current.focus();
      return;
    }
    const firstControl = editorContainerRef.current?.querySelector<HTMLElement>(
      'textarea, input, button:not([disabled]), select'
    );
    firstControl?.focus();
  }, []);

  useEffect(() => {
    if (!focusEditorRef) return;
    focusEditorRef.current = focusEditor;
    return () => {
      if (focusEditorRef.current === focusEditor) {
        focusEditorRef.current = null;
      }
    };
  }, [focusEditorRef, focusEditor]);

  useEffect(() => {
    const controller = new AbortController();
    const load = async () => {
      let searchedTexts = mode === 'find-example';
      try {
        const result = await getSrsCardExamples(cardId, searchedTexts, controller.signal).catch(async error => {
          if (!searchedTexts || controller.signal.aborted) throw error;
          searchedTexts = false;
          const basic = await getSrsCardExamples(cardId, false, controller.signal);
          if (!controller.signal.aborted) setSuggestionError(messageFrom(error, 'Could not search your texts.'));
          return basic;
        });
        if (controller.signal.aborted) return;
        setOptions(result);
        setTranslation(result.translation ?? '');
        if (searchedTexts) {
          const matches = result.sources ?? [];
          setTexts(matches);
          const hasPrimary = !result.exampleSentenceDisabled && (result.selectedExamplePhraseId != null
            || (currentExampleIdRef.current != null && result.saved?.some(phrase => phrase.srsPhraseId === currentExampleIdRef.current)));
          if (!hasPrimary && matches[0]) {
            const firstChoice = suggestionChoice('text', matches[0], 0);
            setChoice(firstChoice);
            setAutoChoiceValue(firstChoice.value);
          }
        }
      } catch (error) {
        if (!controller.signal.aborted) setLoadError(messageFrom(error, 'Could not load the card.'));
      }
    };
    void load();
    return () => controller.abort();
  }, [cardId, mode]);

  const searchTexts = async () => {
    setLookingUp('texts');
    setSuggestionError(null);
    try {
      const result = await getSrsCardExamples(cardId, true);
      const matches = result.sources ?? [];
      setTexts(matches);
      if (mode === 'find-example' && currentChoice === 'none' && !choseExampleRef.current && matches[0]) {
        const firstChoice = suggestionChoice('text', matches[0], 0);
        setChoice(previous => previous ?? firstChoice);
        setAutoChoiceValue(firstChoice.value);
      }
    } catch (error) {
      setSuggestionError(messageFrom(error, 'Could not search your texts.'));
    } finally {
      setLookingUp(null);
    }
  };

  const generateExamples = async () => {
    setLookingUp('ai');
    setSuggestionError(null);
    try {
      const result = await generateSrsCardExamples(cardId, {
        translation: translation.trim().slice(0, maxSentenceLength),
      });
      setGenerated(previous => {
        const bySentence = new Map(previous.map(example => [example.sentence, example]));
        result.forEach(example => bySentence.set(example.sentence, example));
        return [...bySentence.values()];
      });
    } catch (error) {
      setSuggestionError(messageFrom(error, 'Could not generate example sentences.'));
    } finally {
      setLookingUp(null);
    }
  };

  useEffect(() => {
    if (!retranslateOpen || saving) return;
    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.defaultPrevented || event.isComposing) return;
      if (event.key === 'Escape') {
        event.preventDefault();
        event.stopPropagation();
        setRetranslateOpen(false);
        retranslateTriggerRef.current?.focus();
      }
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [retranslateOpen, saving]);

  const savedExampleId = options?.selectedExamplePhraseId
    ?? options?.saved?.find(phrase => phrase.srsPhraseId === currentExampleId)?.srsPhraseId;
  const currentChoice = options?.exampleSentenceDisabled || savedExampleId == null
    ? 'none' : `saved-${savedExampleId}`;
  const noSavedExamples = currentChoice === 'none' && !options?.exampleSentenceDisabled && !options?.saved?.length;
  const selectedSavedPhraseId = choice ? choice.example.phraseId : savedExampleId;
  const activeSentenceContext = (choice?.value ?? currentChoice) === 'none'
    ? undefined
    : choice?.value === 'manual'
      ? retranslateManualContext
      : choice?.example.sentence
        ?? options?.saved?.find(phrase => phrase.srsPhraseId === selectedSavedPhraseId)?.sentence
        ?? (selectedSavedPhraseId === currentExampleId ? sentenceContext : undefined);
  const translationChanged = options != null && translation !== (options.translation ?? '');
  const additionalExamples = useMemo(
    () => [...extraExamples].flatMap(([value, example]) => value === choice?.value ? [] : [example]),
    [extraExamples, choice?.value]
  );
  const preservedExample = useMemo(
    () => (currentChoice !== 'none' ? { phraseId: savedExampleId }
      : options?.exampleSentenceDisabled ? {} : undefined),
    [currentChoice, savedExampleId, options?.exampleSentenceDisabled]
  );
  const example = choice?.value === 'manual' ? { sentence: manualSentence.trim() } : choice?.example
    ?? (additionalExamples.length > 0 ? preservedExample : undefined);
  const needsPrimary = additionalExamples.length > 0 && example == null;
  const exceedsExampleLimit = additionalExamples.length > maxAdditionalExamples;
  const canSave = !saving && options != null && (translationChanged || example != null) && !needsPrimary && !exceedsExampleLimit
    && (choice?.value !== 'manual' || manualSentence.trim().length > 0);

  const savedPrimarySentence = currentChoice === 'none'
    ? ''
    : (options?.saved?.find(phrase => phrase.srsPhraseId === savedExampleId)?.sentence ?? '').trim();
  const hasManualEdit = choice?.value === 'manual'
    && manualSentence.trim().length > 0
    && manualSentence.trim() !== savedPrimarySentence;
  const hasUserSelectedChoice = choice != null && choice.value !== 'manual' && choice.value !== autoChoiceValue;
  const hasUnsavedChanges = options != null && (
    translationChanged ||
    hasUserSelectedChoice ||
    hasManualEdit ||
    extraExamples.size > 0
  );

  useEffect(() => {
    internalDirtyRef.current = hasUnsavedChanges;
    if (dirtyRef) {
      dirtyRef.current = hasUnsavedChanges;
    }
    onDirtyChange?.(hasUnsavedChanges);
  }, [hasUnsavedChanges, dirtyRef, onDirtyChange]);

  useEffect(() => () => {
    internalDirtyRef.current = false;
    if (dirtyRef) dirtyRef.current = false;
    onDirtyChange?.(false);
  }, [dirtyRef, onDirtyChange]);

  useBeforeUnloadGuard(variant === 'modal' && hasUnsavedChanges);

  // Build draft example request for preview (never includes manual empty string)
  const previewExamplePayload = useMemo(() => {
    if (choice?.value === 'manual') {
      const trimmed = manualSentence.trim();
      return trimmed.length > 0 ? { sentence: trimmed } : undefined;
    }
    return choice?.example ?? (additionalExamples.length > 0 ? preservedExample : undefined);
  }, [choice, manualSentence, additionalExamples.length, preservedExample]);

  const previewAdditionalPayload = useMemo(
    () => (previewExamplePayload != null && additionalExamples.length > 0 ? additionalExamples : undefined),
    [previewExamplePayload, additionalExamples]
  );

  const isManualPreviewDraft = choice?.value === 'manual';
  const isManualEmptyPreview = isManualPreviewDraft && manualSentence.trim().length === 0;

  useEffect(() => {
    if (!previewOpen || mode !== 'card' || options == null || isManualEmptyPreview || exceedsExampleLimit) {
      setPreviewLoading(false);
      return;
    }
    const controller = new AbortController();
    const runPreview = async () => {
      setPreviewLoading(true);
      setPreviewError(null);
      try {
        const result = await previewSrsCard(
          cardId,
          {
            ...(previewExamplePayload !== undefined ? { example: previewExamplePayload } : {}),
            ...(previewAdditionalPayload !== undefined ? { additionalExamples: previewAdditionalPayload } : {}),
          },
          controller.signal
        );
        if (!controller.signal.aborted) {
          setPreviewData(result);
        }
      } catch (error) {
        if (!controller.signal.aborted) {
          setPreviewError(messageFrom(error, 'Could not load preview for this draft.'));
        }
      } finally {
        if (!controller.signal.aborted) {
          setPreviewLoading(false);
        }
      }
    };

    const delayMs = isManualPreviewDraft ? 250 : 0;
    const timer = setTimeout(() => {
      void runPreview();
    }, delayMs);

    return () => {
      clearTimeout(timer);
      controller.abort();
    };
  }, [
    previewOpen,
    mode,
    options,
    cardId,
    previewExamplePayload,
    previewAdditionalPayload,
    isManualPreviewDraft,
    isManualEmptyPreview,
    exceedsExampleLimit,
    previewReloadToken,
  ]);

  const handleBlocked = useCallback((blocker: Blocker) => {
    setBlockedNav(blocker);
  }, []);

  const handleUnblocked = useCallback(() => {
    setBlockedNav(null);
  }, []);

  const requestClose = () => {
    if (saving) return;
    if (variant === 'inline' && dirtyRef) {
      onClose();
      return;
    }
    if (hasUnsavedChanges) {
      setConfirmDiscardOpen(true);
      return;
    }
    onClose();
  };

  const handleConfirmDiscard = () => {
    restoreFocusOnDiscardCloseRef.current = false;
    setConfirmDiscardOpen(false);
    internalDirtyRef.current = false;
    if (dirtyRef) dirtyRef.current = false;
    onDirtyChange?.(false);
    const navBlocker = blockedNav;
    setBlockedNav(null);
    if (navBlocker && navBlocker.state === 'blocked') {
      navBlocker.proceed();
      return;
    }
    onClose();
  };

  const handleKeepEditing = () => {
    restoreFocusOnDiscardCloseRef.current = true;
    setConfirmDiscardOpen(false);
    const navBlocker = blockedNav;
    setBlockedNav(null);
    if (navBlocker && navBlocker.state === 'blocked') {
      navBlocker.reset();
    }
    setTimeout(() => focusEditor(), 0);
  };

  const save = async (event: FormEvent) => {
    event.preventDefault();
    if (!canSave) return;
    setSaving(true);
    setSaveError(null);
    setConflictCurrent(null);
    try {
      const content = await saveSrsCardContent(cardId, {
        ...(translationChanged ? { translation, expectedTranslation: options.translation ?? '' } : {}),
        ...(example ? {
          example,
          expectedExample: {
            selectedExamplePhraseId: options.selectedExamplePhraseId ?? null,
            exampleSentenceDisabled: options.exampleSentenceDisabled ?? false,
          },
        } : {}),
        ...(additionalExamples.length > 0 ? { additionalExamples } : {}),
      });
      const nextExampleSentenceDisabled = example != null
        ? (example.phraseId == null && (!('sentence' in example) || !example.sentence?.trim()))
        : (options.exampleSentenceDisabled ?? false);
      internalDirtyRef.current = false;
      if (dirtyRef) dirtyRef.current = false;
      onDirtyChange?.(false);
      onSaved(content, { exampleSentenceDisabled: nextExampleSentenceDisabled });
    } catch (error) {
      const isConflict = error instanceof ApiError && error.status === 409;
      if (isConflict) {
        setSaveError(messageFrom(error, 'This card changed in another session.'));
        try {
          const latest = await getSrsCardExamples(cardId, false);
          setConflictCurrent(latest);
        } catch {
          // If reloading latest fails, keep conflict error visible with draft intact.
        }
      } else {
        const offlineHint = typeof navigator !== 'undefined' && navigator.onLine === false
          ? ' You appear to be offline; your draft has been kept.'
          : '';
        setSaveError(`${messageFrom(error, 'Could not save the card.')}${offlineHint}`);
      }
      setSaving(false);
    }
  };

  const handleReloadConflict = () => {
    if (!conflictCurrent) return;
    setOptions(conflictCurrent);
    setTranslation(conflictCurrent.translation ?? '');
    setChoice(null);
    setAutoChoiceValue(null);
    setManualSentence('');
    setExtraExamples(new Map());
    setConflictCurrent(null);
    setSaveError(null);
  };

  const handleKeepDraftOnConflict = () => {
    if (!conflictCurrent) return;
    setOptions(conflictCurrent);
    setConflictCurrent(null);
    setSaveError(null);
    setTimeout(() => focusEditor(), 0);
  };

  const renderChoice = (value: string, label: ReactNode, exampleChoice: Choice['example']) => (
    <Form.Check
      key={value}
      className="mb-2 text-break"
      type="radio"
      id={`${formId}-${value}`}
      name={`${formId}-example`}
      label={label}
      checked={(choice?.value ?? currentChoice) === value}
      onChange={() => {
        choseExampleRef.current = true;
        setAutoChoiceValue(null);
        if (value === 'manual') {
          let seed = manualSentence;
          if (!seed) {
            const source = choice?.example.sentence ?? options?.saved?.find(
              phrase => phrase.srsPhraseId === (choice?.example.phraseId ?? savedExampleId)
            )?.sentence;
            if (source && source.length <= maxSentenceLength) {
              setManualSentence(source);
              seed = source;
            }
          }
          setRetranslateManualContext(seed.trim() || undefined);
        }
        const restoresCurrent = value === currentChoice
          && (value !== 'none' || noSavedExamples || options?.exampleSentenceDisabled);
        setChoice(restoresCurrent ? null : { value, example: exampleChoice });
      }}
    />
  );

  const renderSuggestion = (source: 'text' | 'ai', suggestion: SrsExampleSuggestion, index: number) => {
    const draft = suggestionChoice(source, suggestion, index);
    const { sentence, textId, textTitle } = suggestion;
    const radio = renderChoice(draft.value, (
      <>
        <span dir="auto">{sentence}</span>
        {textTitle && <small className="text-muted d-block">{textTitle}</small>}
      </>
    ), draft.example);
    if (!sentence || (source === 'text' && textId == null)) return radio;
    const isPrimary = choice?.value === draft.value;
    return (
      <div key={draft.value} className="mb-3">
        {radio}
        {!isPrimary && (
          <Form.Check
            className="ms-4 small"
            id={`${formId}-extra-${draft.value}`}
            label="Save as another example"
            aria-label={`Save as another example: ${sentence}`}
            checked={extraExamples.has(draft.value)}
            onChange={event => {
              const checked = event.target.checked;
              setExtraExamples(previous => {
                const next = new Map(previous);
                if (checked) next.set(draft.value, { sentence, textId });
                else next.delete(draft.value);
                return next;
              });
            }}
          />
        )}
      </div>
    );
  };

  const firstTextMatch = texts && (
    <div className="mb-3">
      {texts.length > 0 ? (
        <>
          <h3 className="fs-6">From your texts</h3>
          {renderSuggestion('text', texts[0], 0)}
        </>
      ) : (
        <small className="text-muted" role="status">
          {options?.saved?.length ? 'No additional matches in the texts searched.' : 'No matches in your texts.'}
        </small>
      )}
    </div>
  );
  const moreTextMatches = texts?.slice(1) ?? [];
  const selectedMoreMatches = moreTextMatches.filter((_, index) => {
    const value = `text-${index + 1}`;
    return extraExamples.has(value) || choice?.value === value;
  }).length;

  const draftExampleSummary = choice?.value === 'manual'
    ? (manualSentence.trim() || 'Empty manual sentence')
    : choice?.value === 'none'
      ? 'Examples turned off'
      : choice?.example.sentence
        ?? options?.saved?.find(p => p.srsPhraseId === choice?.example.phraseId)?.sentence
        ?? (options ? describeSavedExample(options) : '');

  const editorTitle = (
    <>
      {mode === 'card' ? 'Edit card' : mode === 'find-example' ? 'Find an example for' : 'Examples for'}{' '}
      <span dir="auto">{term}</span>
    </>
  );

  const editorFooter = (
    <>
      <Button type="button" variant="secondary" disabled={saving} onClick={requestClose}>Cancel</Button>
      <Button type="submit" form={formId} disabled={!canSave}>
        {saving ? 'Saving…' : mode === 'card' ? 'Save changes' : 'Save examples'}
      </Button>
    </>
  );

  const editorBody = (
    <div ref={editorContainerRef}>
      {loadError && <Alert variant="danger">{loadError}</Alert>}
      {!loadError && !options && <Spinner animation="border" size="sm" role="status" aria-label="Loading card" />}
      {!options && variant === 'inline' && (
        <div className="d-flex justify-content-end gap-2 border-top pt-3 mt-3">
          {editorFooter}
        </div>
      )}
      {options && (
        <Form id={formId} onSubmit={save}>
          <fieldset disabled={saving}>
            {mode === 'card' && (
              <Form.Group controlId={`${formId}-translation`} className="mb-4">
                <div className="d-flex align-items-center justify-content-between gap-2 mb-1">
                  <Form.Label className="mb-0">Translation</Form.Label>
                  {providerActionsAvailable && Boolean(sourceLanguageCode?.trim() && term.trim()) && (
                    <Button
                      ref={retranslateTriggerRef}
                      type="button"
                      variant="link"
                      size="sm"
                      className="p-0 srs-answer-tool-link"
                      aria-expanded={retranslateOpen}
                      onClick={() => {
                        if (!retranslateOpen && choice?.value === 'manual') {
                          setRetranslateManualContext(manualSentence.trim() || undefined);
                        }
                        setRetranslateOpen(open => !open);
                      }}
                    >
                      ↻ Re-translate
                    </Button>
                  )}
                </div>
                <Form.Control
                  ref={translationInputRef}
                  as="textarea"
                  rows={2}
                  dir="auto"
                  value={translation}
                  onChange={event => setTranslation(event.target.value)}
                />
                <Form.Text className="text-muted d-block">
                  Saving a translation also updates this term in the reader.
                </Form.Text>
                {retranslateOpen && Boolean(sourceLanguageCode?.trim() && term.trim()) && (
                  <SrsRetranslateTray
                    cardId={cardId}
                    term={term}
                    currentTranslation={translation}
                    sourceLanguageCode={sourceLanguageCode!}
                    targetLanguageCode={targetLanguageCode}
                    wordTranslationProvider={wordTranslationProvider}
                    sentenceContext={activeSentenceContext}
                    busy={saving}
                    onReplace={next => setTranslation(next)}
                    onAppend={combined => setTranslation(combined)}
                    onClose={() => {
                      setRetranslateOpen(false);
                      retranslateTriggerRef.current?.focus();
                    }}
                  />
                )}
                {!!dictionaries?.length && term && (
                  <div className="srs-card-editor-dictionaries">
                    <DictionaryLookup key={term} dictionaries={dictionaries} term={term} />
                  </div>
                )}
              </Form.Group>
            )}
            <fieldset>
              <legend className="fs-6 fw-semibold">Primary example</legend>
              <p className="small text-muted mb-3">Used during review and when you re-translate the term.</p>
              {mode === 'find-example' && firstTextMatch}
              {renderChoice('none', noSavedExamples
                ? 'No example' : (
                  <>
                    <span>Hide examples on this card</span>
                    <small className="text-muted d-block">Saved examples stay available here.</small>
                  </>
                ), {})}
              {(options.saved ?? []).map(phrase => phrase.srsPhraseId == null ? null :
                renderChoice(`saved-${phrase.srsPhraseId}`, (
                  <>
                    <span dir="auto">{phrase.sentence}</span>
                    {phrase.textTitle && <small className="text-muted d-block">{phrase.textTitle}</small>}
                  </>
                ), { phraseId: phrase.srsPhraseId })
              )}
              {renderChoice('manual', 'Write or edit an example', {})}
              {choice?.value === 'manual' && (
                <Form.Control
                  className="mb-3"
                  as="textarea"
                  rows={3}
                  dir="auto"
                  aria-label="Write an example sentence"
                  maxLength={maxSentenceLength}
                  value={manualSentence}
                  onChange={event => setManualSentence(event.target.value)}
                  onBlur={event => setRetranslateManualContext(event.target.value.trim() || undefined)}
                />
              )}

              <div className="d-flex flex-wrap align-items-center gap-2 my-3">
                {(mode !== 'find-example' || texts == null) && (
                  <Button type="button" variant="outline-secondary" size="sm"
                    className="srs-card-editor-action-btn"
                    onClick={searchTexts} disabled={lookingUp != null || texts != null}>
                    {lookingUp === 'texts' ? 'Searching texts…' : 'Find in my texts'}
                  </Button>
                )}
                {providerActionsAvailable && <Button type="button" variant="outline-secondary" size="sm"
                  className="srs-card-editor-action-btn"
                  onClick={generateExamples} disabled={lookingUp != null}>
                  {lookingUp === 'ai' ? 'Generating examples…' : 'Generate with AI'}
                </Button>}
                {mode === 'card' && (
                  <Button
                    type="button"
                    variant={previewOpen ? 'secondary' : 'outline-primary'}
                    size="sm"
                    aria-expanded={previewOpen}
                    onClick={() => setPreviewOpen(open => !open)}
                  >
                    {previewOpen ? 'Hide preview' : 'Preview'}
                  </Button>
                )}
              </div>
              {suggestionError && <Alert variant="warning">{suggestionError}</Alert>}
              {mode === 'card' && previewOpen && (
                <div className="mb-3">
                  {isManualEmptyPreview ? (
                    <Alert variant="light" className="border small mb-0">
                      Type an example sentence above to preview it.
                    </Alert>
                  ) : (
                    <SrsCardPreview
                      preview={previewData}
                      loading={previewLoading}
                      error={previewError}
                      translationOverride={translation}
                      onRetry={() => setPreviewReloadToken(token => token + 1)}
                    />
                  )}
                </div>
              )}
              {mode !== 'find-example' && firstTextMatch}
              {moreTextMatches.length > 0 && (
                <details className="mb-3">
                  <summary className="small">
                    More matches ({moreTextMatches.length})
                    {selectedMoreMatches > 0 && ` · ${selectedMoreMatches} selected`}
                  </summary>
                  <div className="mt-2">
                    {moreTextMatches.map((suggestion, index) => renderSuggestion('text', suggestion, index + 1))}
                  </div>
                </details>
              )}
              {generated.length > 0 && (
                <div className="mb-3">
                  <h3 className="fs-6">AI suggestions</h3>
                  {generated.map((item, index) => renderSuggestion('ai', item, index))}
                </div>
              )}
              {needsPrimary && <small className="text-muted d-block mb-3" role="status">Choose a primary example before saving the other examples.</small>}
              {exceedsExampleLimit && (
                <Alert variant="warning">Choose up to {maxAdditionalExamples} additional examples per save.</Alert>
              )}
            </fieldset>
            {saveError && !conflictCurrent && <Alert variant="danger">{saveError}</Alert>}
            {conflictCurrent && (
              <Alert variant="warning" data-testid="srs-editor-conflict-alert">
                <div className="fw-semibold mb-1">{saveError || 'This card changed while you were editing.'}</div>
                <div className="small mb-2">
                  <div><strong>Current saved translation:</strong> {conflictCurrent.translation || <em>Empty</em>}</div>
                  <div><strong>Your draft translation:</strong> {translation || <em>Empty</em>}</div>
                  <div className="mt-1"><strong>Current saved example:</strong> {describeSavedExample(conflictCurrent)}</div>
                  <div><strong>Your draft example:</strong> {draftExampleSummary}</div>
                </div>
                <div className="d-flex flex-wrap gap-2">
                  <Button type="button" size="sm" variant="outline-dark" onClick={handleReloadConflict}>
                    Reload current values
                  </Button>
                  <Button type="button" size="sm" variant="warning" onClick={handleKeepDraftOnConflict}>
                    Keep my draft &amp; retry
                  </Button>
                </div>
              </Alert>
            )}
          </fieldset>
          {variant === 'inline' && (
            <div className="d-flex justify-content-end gap-2 border-top pt-3 mt-3">
              {editorFooter}
            </div>
          )}
        </Form>
      )}
    </div>
  );

  if (variant === 'inline') {
    return (
      <>
        <div className="srs-inline-card-editor border rounded p-3" data-testid="srs-inline-card-editor">
          <div className="d-flex align-items-center justify-content-between gap-2 border-bottom pb-2 mb-3">
            <h3 className="fs-5 mb-0" id={titleId}>{editorTitle}</h3>
          </div>
          {editorBody}
        </div>
        <UnsavedChangesModal
          show={confirmDiscardOpen}
          onKeepEditing={handleKeepEditing}
          onDiscard={handleConfirmDiscard}
          onExited={() => {
            if (restoreFocusOnDiscardCloseRef.current) {
              restoreFocusOnDiscardCloseRef.current = false;
              focusEditor();
            }
          }}
        />
      </>
    );
  }

  return (
    <>
      <UnsavedNavigationBlocker
        dirtyRef={internalDirtyRef}
        onBlocked={handleBlocked}
        onUnblocked={handleUnblocked}
      />
      <Modal
        show
        onHide={requestClose}
        keyboard={!saving && !retranslateOpen && !confirmDiscardOpen && blockedNav?.state !== 'blocked'}
        backdrop={saving ? 'static' : true}
        size="lg"
        scrollable
        aria-labelledby={titleId}
      >
        <Modal.Header closeButton={!saving}>
          <Modal.Title id={titleId}>
            {editorTitle}
          </Modal.Title>
        </Modal.Header>
        <Modal.Body>{editorBody}</Modal.Body>
        <Modal.Footer>{editorFooter}</Modal.Footer>
      </Modal>
      <UnsavedChangesModal
        show={confirmDiscardOpen || blockedNav?.state === 'blocked'}
        onKeepEditing={handleKeepEditing}
        onDiscard={handleConfirmDiscard}
        onExited={() => {
          if (restoreFocusOnDiscardCloseRef.current) {
            restoreFocusOnDiscardCloseRef.current = false;
            focusEditor();
          }
        }}
      />
    </>
  );
}
