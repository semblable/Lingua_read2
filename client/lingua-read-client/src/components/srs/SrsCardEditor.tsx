import { useEffect, useId, useState, type FormEvent, type ReactNode } from 'react';
import { Alert, Button, Form, Modal, Spinner } from 'react-bootstrap';
import {
  generateSrsCardExamples, getSrsCardExamples, saveSrsCardContent,
  type SrsCardContent, type SrsCardContentUpdate, type SrsCardExampleOptions, type SrsExampleSuggestion,
} from '../../utils/api/srsCardContent';

type Props = {
  cardId: number;
  term: string;
  currentExampleId?: number;
  onClose: () => void;
  onSaved: (content: SrsCardContent) => void;
};

type Choice = {
  value: string;
  example: NonNullable<SrsCardContentUpdate['example']>;
};

const maxSentenceLength = 1000;

const messageFrom = (error: unknown, fallback: string) => error instanceof Error ? error.message : fallback;

export default function SrsCardEditor({ cardId, term, currentExampleId, onClose, onSaved }: Props) {
  const titleId = useId();
  const formId = useId();
  const [options, setOptions] = useState<SrsCardExampleOptions | null>(null);
  const [translation, setTranslation] = useState('');
  const [choice, setChoice] = useState<Choice | null>(null);
  const [manualSentence, setManualSentence] = useState('');
  const [texts, setTexts] = useState<SrsExampleSuggestion[] | null>(null);
  const [generated, setGenerated] = useState<SrsExampleSuggestion[]>([]);
  const [lookingUp, setLookingUp] = useState<'texts' | 'ai' | null>(null);
  const [saving, setSaving] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [suggestionError, setSuggestionError] = useState<string | null>(null);
  const [saveError, setSaveError] = useState<string | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    getSrsCardExamples(cardId, false, controller.signal).then(result => {
      if (controller.signal.aborted) return;
      setOptions(result);
      setTranslation(result.translation ?? '');
    }).catch(error => {
      if (!controller.signal.aborted) setLoadError(messageFrom(error, 'Could not load the card.'));
    });
    return () => controller.abort();
  }, [cardId]);

  const searchTexts = async () => {
    setLookingUp('texts');
    setSuggestionError(null);
    try {
      const result = await getSrsCardExamples(cardId, true);
      setTexts(result.sources ?? []);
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

  const savedExampleId = options?.selectedExamplePhraseId ?? currentExampleId;
  const currentChoice = options?.exampleSentenceDisabled || savedExampleId == null
    ? 'none' : `saved-${savedExampleId}`;
  const translationChanged = options != null && translation !== (options.translation ?? '');
  const canSave = !saving && options != null && (translationChanged || choice != null)
    && (choice?.value !== 'manual' || manualSentence.trim().length > 0);

  const save = async (event: FormEvent) => {
    event.preventDefault();
    if (!canSave) return;
    setSaving(true);
    setSaveError(null);
    try {
      const content = await saveSrsCardContent(cardId, {
        ...(translationChanged ? { translation, expectedTranslation: options.translation ?? '' } : {}),
        ...(choice ? {
          example: choice.value === 'manual' ? { sentence: manualSentence.trim() } : choice.example,
          expectedExample: {
            selectedExamplePhraseId: options.selectedExamplePhraseId ?? null,
            exampleSentenceDisabled: options.exampleSentenceDisabled ?? false,
          },
        } : {}),
      });
      onSaved(content);
    } catch (error) {
      setSaveError(messageFrom(error, 'Could not save the card.'));
      setSaving(false);
    }
  };

  const renderChoice = (value: string, label: ReactNode, example: Choice['example']) => (
    <Form.Check
      key={value}
      className="mb-2"
      type="radio"
      id={`${formId}-${value}`}
      name={`${formId}-example`}
      label={label}
      checked={(choice?.value ?? currentChoice) === value}
      onChange={() => {
        if (value === 'manual' && !manualSentence) {
          const source = choice?.example.sentence ?? options?.saved?.find(
            phrase => phrase.srsPhraseId === (choice?.example.phraseId ?? savedExampleId)
          )?.sentence;
          if (source && source.length <= maxSentenceLength) setManualSentence(source);
        }
        setChoice(value === currentChoice && value !== 'none' ? null : { value, example });
      }}
    />
  );

  const renderSuggestion = (source: 'text' | 'ai', suggestion: SrsExampleSuggestion, index: number) =>
    renderChoice(`${source}-${index}`, (
      <>
        <span dir="auto">{suggestion.sentence}</span>
        {suggestion.textTitle && <small className="text-muted d-block">{suggestion.textTitle}</small>}
      </>
    ), { sentence: suggestion.sentence, textId: suggestion.textId });

  return (
    <Modal
      show
      onHide={saving ? undefined : onClose}
      keyboard={!saving}
      backdrop={saving ? 'static' : true}
      size="lg"
      scrollable
      aria-labelledby={titleId}
    >
      <Modal.Header closeButton={!saving}>
        <Modal.Title id={titleId}>Edit card <span dir="auto">{term}</span></Modal.Title>
      </Modal.Header>
      <Modal.Body>
        {loadError && <Alert variant="danger">{loadError}</Alert>}
        {!loadError && !options && <Spinner animation="border" size="sm" role="status" aria-label="Loading card" />}
        {options && (
          <Form id={formId} onSubmit={save}>
            <fieldset disabled={saving}>
              <Form.Group controlId={`${formId}-translation`} className="mb-4">
                <Form.Label>Translation</Form.Label>
                <Form.Control as="textarea" rows={2} dir="auto" value={translation}
                  onChange={event => setTranslation(event.target.value)} />
              </Form.Group>
              <fieldset>
                <legend className="fs-6 fw-semibold">Example sentence</legend>
                {renderChoice('none', currentChoice === 'none' && !options.exampleSentenceDisabled && !options.saved?.length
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
                  />
                )}

                <div className="d-flex flex-wrap align-items-center gap-2 my-3">
                  <Button type="button" variant="outline-secondary" size="sm"
                    onClick={searchTexts} disabled={lookingUp != null || texts != null}>
                    {lookingUp === 'texts' ? 'Searching texts…' : 'Find in my texts'}
                  </Button>
                  <Button type="button" variant="outline-secondary" size="sm"
                    onClick={generateExamples} disabled={lookingUp != null}>
                    {lookingUp === 'ai' ? 'Generating examples…' : 'Generate with AI'}
                  </Button>
                </div>
                {suggestionError && <Alert variant="warning">{suggestionError}</Alert>}
                {texts && (
                  <div className="mb-3">
                    {texts.length > 0 ? (
                      <>
                        <h3 className="fs-6">From your texts</h3>
                        {texts.map((example, index) => renderSuggestion('text', example, index))}
                      </>
                    ) : (
                      <small className="text-muted" role="status">No additional matches in the texts searched.</small>
                    )}
                  </div>
                )}
                {generated.length > 0 && (
                  <div className="mb-3">
                    <h3 className="fs-6">AI suggestions</h3>
                    {generated.map((example, index) => renderSuggestion('ai', example, index))}
                  </div>
                )}
              </fieldset>
              {saveError && <Alert variant="danger">{saveError}</Alert>}
            </fieldset>
          </Form>
        )}
      </Modal.Body>
      <Modal.Footer>
        <Button type="button" variant="secondary" disabled={saving} onClick={onClose}>Cancel</Button>
        <Button type="submit" form={formId} disabled={!canSave}>{saving ? 'Saving…' : 'Save changes'}</Button>
      </Modal.Footer>
    </Modal>
  );
}
