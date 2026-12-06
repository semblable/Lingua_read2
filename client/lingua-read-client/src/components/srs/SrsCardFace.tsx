import React from 'react';
import type { SrsExampleSentenceDisplay } from '../../utils/api/settings';
import { splitSentenceAroundTerm } from '../../utils/readerText';
import ClozeReviewCard from './ClozeReviewCard';
import SrsOtherExamples from './SrsOtherExamples';

export type SrsCardFaceProps = {
  cardId: number | string;
  presentationKey?: string | number;
  term: string;
  translation: string;
  languageCode?: string;
  characterSubstitutions?: string | null;
  exampleSentenceDisplay: SrsExampleSentenceDisplay;
  primarySentence?: string | null;
  otherPhrases?: ReadonlyArray<{ srsPhraseId?: number; sentence?: string | null }>;
  clozeSentence?: string | null;
  isFlipped: boolean;
  onReveal: () => void;
  answerActions?: React.ReactNode;
  autoFocusCloze?: boolean;
  minHeight?: string;
  revealHint?: React.ReactNode;
};

function renderSrsSentenceWithHighlight(
  sentence: string | null | undefined,
  term: string | null | undefined,
  characterSubstitutions?: string | null,
  languageCode?: string | null
): React.ReactNode {
  if (!sentence || !term) return sentence;
  return splitSentenceAroundTerm(sentence, term, characterSubstitutions, languageCode).map((part, idx) =>
    part.isTerm
      ? <span key={idx} className="srs-term-highlight">{part.text}</span>
      : part.text
  );
}

export default function SrsCardFace({
  cardId,
  presentationKey = 0,
  term,
  translation,
  languageCode,
  characterSubstitutions,
  exampleSentenceDisplay,
  primarySentence,
  otherPhrases = [],
  clozeSentence,
  isFlipped,
  onReveal,
  answerActions,
  autoFocusCloze = true,
  minHeight = '200px',
  revealHint,
}: SrsCardFaceProps) {
  if (clozeSentence) {
    return (
      <div
        className="flex-grow-1 d-flex flex-column justify-content-center align-items-center"
        style={{ minHeight }}
      >
        <ClozeReviewCard
          key={`${presentationKey}-${clozeSentence}`}
          cardId={cardId}
          clozeSentence={clozeSentence}
          term={term}
          languageCode={languageCode}
          translation={translation}
          isFlipped={isFlipped}
          onReveal={onReveal}
          answerActions={answerActions}
          answerExample={exampleSentenceDisplay === 'answer' && primarySentence
            ? renderSrsSentenceWithHighlight(primarySentence, term, characterSubstitutions, languageCode)
            : undefined}
          otherPhrases={otherPhrases}
          autoFocus={autoFocusCloze}
        />
      </div>
    );
  }

  return (
    <div
      className="flex-grow-1 d-flex flex-column justify-content-center align-items-center text-center"
      style={{ cursor: !isFlipped ? 'pointer' : 'default', minHeight }}
      onClick={() => !isFlipped && onReveal()}
      data-testid="translation-review-card"
    >
      {exampleSentenceDisplay === 'front' && primarySentence ? (
        <div>
          <p className="srs-sentence mb-2">
            {renderSrsSentenceWithHighlight(primarySentence, term, characterSubstitutions, languageCode)}
          </p>
        </div>
      ) : (
        <p className="mb-2" style={{ fontSize: '1.5rem' }}>
          <span className="srs-term-highlight">{term}</span>
        </p>
      )}

      {!isFlipped && (
        <div className="mt-3 srs-reveal-hint">
          {revealHint ?? <>Click or press <kbd>Space</kbd> to reveal</>}
        </div>
      )}

      {isFlipped && (
        <div className="srs-answer-area mt-3 pt-3 border-top w-100">
          <h4 className="mb-1" dir="auto">{term}</h4>
          <p className="srs-translation mb-2" dir="auto">
            {translation || <em className="text-muted">No translation</em>}
          </p>

          {answerActions}

          {exampleSentenceDisplay === 'answer' && primarySentence && (
            <p className="srs-sentence mb-2">
              {renderSrsSentenceWithHighlight(primarySentence, term, characterSubstitutions, languageCode)}
            </p>
          )}

          <SrsOtherExamples key={presentationKey} phrases={otherPhrases} />
        </div>
      )}
    </div>
  );
}
