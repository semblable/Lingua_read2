import { useMemo, useState } from 'react';
import { Alert, Badge, Button, ButtonGroup, Card, Spinner } from 'react-bootstrap';
import type { SrsExampleSentenceDisplay } from '../../utils/api/settings';
import type { SrsCardPreview as SrsCardPreviewData } from '../../utils/api/srsCardContent';
import SrsCardFace from './SrsCardFace';

type Props = {
  preview: SrsCardPreviewData | null;
  loading?: boolean;
  error?: string | null;
  translationOverride?: string;
  onRetry?: () => void;
};

const DISPLAY_LABELS: Record<SrsExampleSentenceDisplay, string> = {
  front: 'Example on front',
  answer: 'Example on answer',
  hidden: 'Example hidden',
};

export default function SrsCardPreview({
  preview,
  loading = false,
  error = null,
  translationOverride,
  onRetry,
}: Props) {
  const [isFlipped, setIsFlipped] = useState(false);
  const [mixedStyle, setMixedStyle] = useState<'cloze' | 'translation'>('cloze');

  const previewResetKey = preview
    ? `${preview.srsCardReviewId}:${preview.primaryExamplePhraseId ?? ''}:${preview.primaryExample?.sentence ?? ''}:${preview.clozeSentence ?? ''}:${preview.exampleSentenceDisabled}`
    : '';
  const [prevResetKey, setPrevResetKey] = useState(previewResetKey);
  if (prevResetKey !== previewResetKey) {
    setPrevResetKey(previewResetKey);
    setIsFlipped(false);
  }

  const effectiveDisplay: SrsExampleSentenceDisplay =
    preview?.exampleSentenceDisplay ?? 'front';
  const cardType = preview?.cardType ?? 'translation';
  const canSwitchMixedStyle = cardType === 'mixed' && Boolean(preview?.clozeSentence);
  const effectiveClozeSentence = useMemo(() => {
    if (!preview?.clozeSentence) return null;
    if (cardType === 'cloze') return preview.clozeSentence;
    if (cardType === 'mixed') return mixedStyle === 'cloze' ? preview.clozeSentence : null;
    return null;
  }, [preview?.clozeSentence, cardType, mixedStyle]);

  const primaryPhrase = preview?.exampleSentenceDisabled ? null : (preview?.primaryExample ?? null);
  const otherPhrases = useMemo(() => {
    if (!preview || preview.exampleSentenceDisabled || effectiveDisplay === 'hidden') return [];
    const phrases = preview.phrases ?? [];
    if (!primaryPhrase) return phrases;
    return phrases.filter(phrase =>
      primaryPhrase.srsPhraseId != null &&
      primaryPhrase.srsPhraseId > 0 &&
      phrase.srsPhraseId != null &&
      phrase.srsPhraseId > 0
        ? phrase.srsPhraseId !== primaryPhrase.srsPhraseId
        : phrase.sentence !== primaryPhrase.sentence
    );
  }, [preview, effectiveDisplay, primaryPhrase]);

  const effectiveTranslation = translationOverride !== undefined
    ? translationOverride.trim()
    : (preview?.translation ?? '');

  return (
    <Card className="srs-deck-preview-card" data-testid="srs-card-preview">
      <Card.Header className="d-flex flex-wrap align-items-center justify-content-between gap-2 py-2">
        <div className="d-flex flex-wrap align-items-center gap-2">
          <span className="small fw-semibold">Preview</span>
          {preview && (
            <>
              <Badge bg="secondary">{DISPLAY_LABELS[effectiveDisplay]}</Badge>
              {preview.exampleSentenceDisabled && (
                <Badge bg="dark" data-testid="srs-preview-examples-off">Examples turned off</Badge>
              )}
              {!preview.exampleSentenceDisabled && preview.fallsBackToTranslation && (
                <Badge bg="warning" text="dark" data-testid="srs-preview-fallback">
                  Falls back to translation
                </Badge>
              )}
              {!preview.exampleSentenceDisabled && !preview.primaryExample && !preview.fallsBackToTranslation && (
                <Badge bg="light" text="dark" className="border">No saved example</Badge>
              )}
            </>
          )}
        </div>
        <div className="d-flex flex-wrap align-items-center gap-2">
          {canSwitchMixedStyle && (
            <ButtonGroup size="sm" aria-label="Mixed mode preview style">
              <Button
                type="button"
                variant={mixedStyle === 'cloze' ? 'primary' : 'outline-secondary'}
                onClick={() => {
                  setMixedStyle('cloze');
                  setIsFlipped(false);
                }}
              >
                Cloze
              </Button>
              <Button
                type="button"
                variant={mixedStyle === 'translation' ? 'primary' : 'outline-secondary'}
                onClick={() => {
                  setMixedStyle('translation');
                  setIsFlipped(false);
                }}
              >
                Translation
              </Button>
            </ButtonGroup>
          )}
          {preview && (
            <Button
              type="button"
              size="sm"
              variant="outline-primary"
              onClick={() => setIsFlipped(flipped => !flipped)}
            >
              {isFlipped ? 'Show prompt' : 'Show answer'}
            </Button>
          )}
        </div>
      </Card.Header>
      <Card.Body className="d-flex flex-column justify-content-center">
        {loading && (
          <div className="text-center py-3">
            <Spinner animation="border" size="sm" role="status" aria-label="Loading preview" />
          </div>
        )}
        {!loading && error && (
          <Alert variant="warning" className="mb-0 d-flex align-items-center justify-content-between gap-2">
            <span>{error}</span>
            {onRetry && (
              <Button type="button" size="sm" variant="outline-dark" onClick={onRetry}>
                Retry
              </Button>
            )}
          </Alert>
        )}
        {!loading && !error && preview && (
          <SrsCardFace
            cardId={`preview-${preview.srsCardReviewId ?? 0}`}
            presentationKey={previewResetKey}
            term={preview.term ?? ''}
            translation={effectiveTranslation}
            languageCode={preview.languageCode ?? undefined}
            characterSubstitutions={preview.characterSubstitutions}
            exampleSentenceDisplay={effectiveDisplay}
            primarySentence={primaryPhrase?.sentence}
            otherPhrases={otherPhrases}
            clozeSentence={effectiveClozeSentence}
            isFlipped={isFlipped}
            onReveal={() => setIsFlipped(true)}
            autoFocusCloze={false}
            minHeight="140px"
            revealHint="Click the card or choose Show answer to preview the back"
          />
        )}
      </Card.Body>
    </Card>
  );
}
