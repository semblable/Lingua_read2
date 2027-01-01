import { useEffect, useId, useRef, useState, type ComponentProps } from 'react';
import { Button, ButtonGroup, Form, Popover } from 'react-bootstrap';
import { Overlay } from '../SessionPortals';
import { useTranscriptAppearance } from '../../hooks/useTranscriptAppearance';
import {
  MAX_READER_TEXT_SIZE, MIN_READER_TEXT_SIZE, PARAGRAPH_SPACING_OPTIONS, READER_FONTS, readingPaneRange,
} from '../../utils/readerAppearance';
import type { SecondaryControlsProps } from './SecondaryControls';
import ReaderWidthControl from './ReaderWidthControl';
import './ReaderToolbar.css';

const appearancePopperConfig: ComponentProps<typeof Overlay>['popperConfig'] = {
  strategy: 'fixed',
  modifiers: [
    { name: 'preventOverflow', options: { padding: 12, altAxis: true, tether: false } },
    {
      name: 'observeAppearanceSize',
      enabled: true,
      phase: 'write',
      effect: ({ instance, state }) => {
        if (typeof ResizeObserver === 'undefined') return;
        const observer = new ResizeObserver(() => { void instance.update(); });
        observer.observe(state.elements.popper);
        return () => observer.disconnect();
      },
    },
  ],
};

export function TranscriptAppearanceFields() {
  const { layout, alignment, setLayout, setAlignment } = useTranscriptAppearance();
  const flowId = useId();
  return <>
    <fieldset className="reader-appearance-field">
      <legend>Transcript alignment</legend>
      <ButtonGroup size="sm" aria-label="Transcript alignment">
        {(['left', 'center', 'justify'] as const).map(value => <Button key={value}
          variant="outline-secondary" aria-pressed={alignment === value} onClick={() => setAlignment(value)}>
          {value[0].toUpperCase() + value.slice(1)}
        </Button>)}
      </ButtonGroup>
    </fieldset>
    <Form.Check type="switch" role="switch" id={flowId} label="Flowing text" checked={layout === 'flow'}
      onChange={event => setLayout(event.target.checked ? 'flow' : 'cues')} />
  </>;
}

export default function ReaderAppearance({ isMobile, isAudioTranscript = false, globalSettings: settings,
  isSentenceMode = false, readingPaneWidthLimit, setReadingDensity, setReaderContentWidth,
  setReaderParagraphIndent, setReaderTextAlignment, setTextFont, setTextSize, setLeftPanelWidth,
  handleLineSpacingChange, handleParagraphSpacingChange, resetReadingAppearance,
}: SecondaryControlsProps) {
  const [show, setShow] = useState(false);
  const trigger = useRef<HTMLButtonElement>(null);
  const closeButton = useRef<HTMLButtonElement>(null);
  const id = useId();
  const showDensity = !isSentenceMode && (isMobile || isAudioTranscript);
  const showPanelSplit = !isMobile && settings.showWordInfoPanel;
  const paneRange = readingPaneRange(readingPaneWidthLimit);
  const readingPaneWidth = Math.min(settings.leftPanelWidth, paneRange.max);
  const close = (restoreFocus: boolean) => {
    setShow(false);
    if (restoreFocus) trigger.current?.focus();
  };
  useEffect(() => {
    if (!show) return;
    const frame = requestAnimationFrame(() => closeButton.current?.focus());
    const escape = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      setShow(false);
      trigger.current?.focus();
    };
    document.addEventListener('keydown', escape);
    return () => {
      cancelAnimationFrame(frame);
      document.removeEventListener('keydown', escape);
    };
  }, [show]);
  return <>
    <Button ref={trigger} variant="outline-secondary" size="sm" className="reader-appearance-toggle"
      aria-label="Appearance" aria-expanded={show} aria-controls={show ? id : undefined}
      aria-haspopup="dialog" onClick={() => setShow(value => !value)}>Aa</Button>
    <Overlay show={show} target={() => trigger.current} placement={isMobile ? 'bottom' : 'bottom-end'} rootClose
      onHide={() => close(false)} transition={false}
      popperConfig={appearancePopperConfig}>
      <Popover id={id} role="dialog" aria-label="Reader appearance" className="reader-appearance-popover">
        <div className="reader-appearance-heading">
          <h2>Appearance</h2>
          <Button ref={closeButton} size="sm" variant="link" aria-label="Close appearance" onClick={() => close(true)}>×</Button>
        </div>
        <Popover.Body>
          <Form.Group controlId={`${id}-font`} className="reader-appearance-field">
            <Form.Label>Font family</Form.Label>
            <Form.Select name="textFont" value={settings.textFont} onChange={event => setTextFont(event.target.value)}>
              {READER_FONTS.map(option => (
                <option key={option.value} value={option.value}>{option.label}</option>
              ))}
            </Form.Select>
          </Form.Group>
          <fieldset className="reader-appearance-field">
            <legend>Font size</legend>
            <div className="reader-font-stepper">
              <Button size="sm" variant="outline-secondary" aria-label="Decrease text size"
                disabled={settings.textSize <= MIN_READER_TEXT_SIZE}
                onClick={() => setTextSize(Math.max(MIN_READER_TEXT_SIZE, settings.textSize - 2))}>A−</Button>
              <output aria-label="Current font size">{settings.textSize}px</output>
              <Button size="sm" variant="outline-secondary" aria-label="Increase text size"
                disabled={settings.textSize >= MAX_READER_TEXT_SIZE}
                onClick={() => setTextSize(Math.min(MAX_READER_TEXT_SIZE, settings.textSize + 2))}>A+</Button>
            </div>
          </fieldset>
          <div className="reader-appearance-field reader-appearance-width">
            <ReaderWidthControl width={settings.readerContentWidth} onChange={setReaderContentWidth} />
          </div>
          <fieldset className="reader-appearance-field">
            <legend>Line spacing</legend>
            <ButtonGroup size="sm" aria-label="Line spacing">
              {[1.5, 1.75, 2].map(value => <Button key={value} variant="outline-secondary"
                aria-label={`Set line spacing to ${value}`} aria-pressed={Number(settings.lineSpacing) === value}
                onClick={() => handleLineSpacingChange(value)}>{value.toFixed(value === 1.75 ? 2 : 1)}</Button>)}
            </ButtonGroup>
          </fieldset>
          {!isSentenceMode && <fieldset className="reader-appearance-field">
            <legend>Paragraph spacing</legend>
            <ButtonGroup size="sm" aria-label="Paragraph spacing">
              {PARAGRAPH_SPACING_OPTIONS.map(([value, label]) => <Button key={value}
                variant="outline-secondary" aria-label={`Set ${label.toLowerCase()} paragraph spacing`}
                aria-pressed={Number(settings.paragraphSpacing) === value}
                onClick={() => handleParagraphSpacingChange(value)}>{label}</Button>)}
            </ButtonGroup>
          </fieldset>}
          {isAudioTranscript ? <TranscriptAppearanceFields /> : <>
            <fieldset className="reader-appearance-field">
              <legend>Text alignment</legend>
              <ButtonGroup size="sm" aria-label="Text alignment">
                {(['left', 'justify'] as const).map(value => <Button key={value} variant="outline-secondary"
                  aria-pressed={value === 'justify' ? settings.readerTextAlignment === value : settings.readerTextAlignment !== 'justify'}
                  onClick={() => setReaderTextAlignment(value)}>{value === 'left' ? 'Left' : 'Justify'}</Button>)}
              </ButtonGroup>
            </fieldset>
            {!isSentenceMode && <Form.Check type="switch" role="switch" id={`${id}-indent`} label="Indent paragraphs"
              checked={settings.readerParagraphIndent} onChange={event => setReaderParagraphIndent(event.target.checked)} />}
          </>}
          {(showDensity || showPanelSplit) && <details className="reader-appearance-advanced">
            <summary>Advanced layout</summary>
            {showDensity && <fieldset className="reader-appearance-field">
              <legend>Block density</legend>
              <ButtonGroup size="sm" aria-label="Reading density">
                {([['compact', 'Compact'], ['balanced', 'Balanced'], ['spacious', 'Spacious']] as const).map(([value, label]) =>
                  <Button key={value} variant="outline-secondary" aria-pressed={settings.readingDensity === value}
                    onClick={() => setReadingDensity(value)}>{label}</Button>)}
              </ButtonGroup>
              <p>{isAudioTranscript ? 'Controls transcript padding.' : 'Controls block padding and sentence grouping.'}</p>
            </fieldset>}
            {showPanelSplit && <fieldset className="reader-appearance-field">
              <legend>Reading area / word panel</legend>
              <div className="reader-font-stepper">
                <Button size="sm" variant="outline-secondary" aria-label="Decrease reading area"
                  disabled={readingPaneWidth <= paneRange.min}
                  onClick={() => setLeftPanelWidth(Math.max(paneRange.min, readingPaneWidth - 5))}>−</Button>
                <output aria-label="Reading area width">{readingPaneWidth}%</output>
                <Button size="sm" variant="outline-secondary" aria-label="Increase reading area"
                  disabled={readingPaneWidth >= paneRange.max}
                  onClick={() => setLeftPanelWidth(Math.min(paneRange.max, readingPaneWidth + 5))}>+</Button>
              </div>
              <p>Drag the divider or focus it and use the arrow keys.</p>
            </fieldset>}
          </details>}
          <Button size="sm" variant="outline-secondary" className="mt-2" onClick={resetReadingAppearance}>
            Reset reading appearance
          </Button>
        </Popover.Body>
      </Popover>
    </Overlay>
  </>;
}
