import { Form } from 'react-bootstrap';
import type { SrsExampleSentenceDisplay } from '../../utils/api/settings';

const displayLabels: Record<SrsExampleSentenceDisplay, string> = {
  front: 'On the question',
  answer: 'After revealing the answer',
  hidden: 'Hidden',
};

type ExampleSentenceSelectProps = {
  id: string;
  value: SrsExampleSentenceDisplay | null;
  sharedDefault?: SrsExampleSentenceDisplay;
  onChange: (value: SrsExampleSentenceDisplay | null) => void;
};

export function SrsExampleSentenceSelect({ id, value, sharedDefault, onChange }: ExampleSentenceSelectProps) {
  return (
    <Form.Group controlId={id} className="mb-3">
      <Form.Label>Example sentence display</Form.Label>
      <Form.Select value={value ?? ''} onChange={event => {
        const choice = event.target.value;
        onChange(choice === 'front' || choice === 'answer' || choice === 'hidden' ? choice : null);
      }} aria-describedby={`${id}-help`}>
        {sharedDefault && <option value="">Use shared default ({displayLabels[sharedDefault]})</option>}
        <option value="front">{displayLabels.front}</option>
        <option value="answer">{displayLabels.answer}</option>
        <option value="hidden">{displayLabels.hidden}</option>
      </Form.Select>
      <Form.Text id={`${id}-help`}>
        Applies to flashcard review. Cloze cards use the masked sentence as the prompt.
      </Form.Text>
    </Form.Group>
  );
}

type SrsCardDisplaySettingsProps = {
  autoCaptureExampleSentence: boolean;
  exampleSentenceDisplay: SrsExampleSentenceDisplay;
  onAutoCaptureExampleSentenceChange: (value: boolean) => void;
  onExampleSentenceDisplayChange: (value: SrsExampleSentenceDisplay) => void;
};

export default function SrsCardDisplaySettings({
  autoCaptureExampleSentence, exampleSentenceDisplay,
  onAutoCaptureExampleSentenceChange, onExampleSentenceDisplayChange,
}: SrsCardDisplaySettingsProps) {
  return (
    <fieldset className="border-top pt-3 mb-3">
      <legend className="fs-6">Example sentences</legend>
      <SrsExampleSentenceSelect id="srs-example-sentence-display" value={exampleSentenceDisplay}
        onChange={value => { if (value) onExampleSentenceDisplayChange(value); }} />
      <Form.Check id="srs-auto-capture-example-sentence" type="switch"
        label="Save the source sentence when adding a learning word"
        checked={autoCaptureExampleSentence}
        onChange={event => onAutoCaptureExampleSentenceChange(event.target.checked)} />
    </fieldset>
  );
}
