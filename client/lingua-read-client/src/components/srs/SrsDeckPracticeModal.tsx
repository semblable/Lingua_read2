import { useEffect, useId, useState } from 'react';
import { Alert, Button, Spinner } from 'react-bootstrap';
import { Modal } from '../SessionPortals';
import type { Language } from '../../utils/api/languages';
import type { SrsExampleSentenceDisplay } from '../../utils/api/settings';
import { getSrsPracticeCards, type SrsPractice, type SrsPracticeRequest } from '../../utils/api/srsDeckTools';
import SrsCardFace from './SrsCardFace';

type Props = {
  languageId: number;
  language?: Language;
  exampleDisplay?: SrsExampleSentenceDisplay;
  request: SrsPracticeRequest;
  onHide: () => void;
};

export default function SrsDeckPracticeModal({ languageId, language, exampleDisplay, request, onHide }: Props) {
  const titleId = useId();
  const [result, setResult] = useState<SrsPractice>();
  const [error, setError] = useState('');
  const [answers, setAnswers] = useState<boolean[]>([]);
  const [flipped, setFlipped] = useState(false);
  const cards = result?.cards ?? [];
  const index = answers.length;
  const card = cards[index];

  useEffect(() => {
    const controller = new AbortController();
    getSrsPracticeCards(languageId, request, controller.signal).then(data => {
      if (!controller.signal.aborted) setResult(data);
    }).catch(problem => {
      if (!controller.signal.aborted) setError(problem instanceof Error ? problem.message : 'Could not load practice cards.');
    });
    return () => controller.abort();
  }, [languageId, request]);

  function answer(remembered: boolean) {
    setAnswers(previous => previous.length === index ? [...previous, remembered] : previous);
    setFlipped(false);
  }

  const display = card?.exampleSentenceDisplay ?? exampleDisplay ?? 'front';
  const primary = card?.phrases?.find(phrase => phrase.srsPhraseId === card.primaryExamplePhraseId);
  const useCloze = result?.cardType === 'cloze' || (result?.cardType === 'mixed' && index % 2 === 0);

  return (
    <Modal show onHide={onHide} size="lg" aria-labelledby={titleId}>
      <Modal.Header closeButton><Modal.Title id={titleId}>Practice these cards</Modal.Title></Modal.Header>
      <Modal.Body>
        <p className="small text-muted">Practice uses up to 50 cards from these results and keeps your schedule and study counts.</p>
        {!result && !error && <Spinner size="sm" animation="border" role="status" aria-label="Loading practice cards" />}
        {error && <Alert variant="danger">{error}</Alert>}
        {result && cards.length === 0 && <p className="mb-0">There are no available cards in these results.</p>}
        {result && cards.length > 0 && !card && (
          <p role="status" className="mb-0">Practice complete. You remembered {answers.filter(Boolean).length} of {cards.length} cards.</p>
        )}
        {card && <>
          <p className="small mb-2" role="status">Card {index + 1} of {cards.length}</p>
          <SrsCardFace key={index} cardId={`practice-${index}`} term={card.term ?? ''} translation={card.translation ?? ''}
            languageCode={language?.code ?? undefined} characterSubstitutions={language?.characterSubstitutions}
            exampleSentenceDisplay={display} primarySentence={primary?.sentence}
            otherPhrases={display === 'hidden' ? [] : card.phrases?.filter(phrase => phrase !== primary)}
            clozeSentence={useCloze ? card.clozeSentence : null} isFlipped={flipped} autoFocusCloze={false}
            onReveal={() => setFlipped(true)} revealHint="Click the card or choose Show answer to reveal" />
        </>}
      </Modal.Body>
      <Modal.Footer>
        <Button variant="secondary" onClick={onHide}>{card ? 'End practice' : 'Close'}</Button>
        {card && (flipped ? <>
          <Button variant="outline-primary" onClick={() => answer(false)}>Didn’t remember</Button>
          <Button onClick={() => answer(true)}>Remembered</Button>
        </> : <Button onClick={() => setFlipped(true)}>Show answer</Button>)}
      </Modal.Footer>
    </Modal>
  );
}
