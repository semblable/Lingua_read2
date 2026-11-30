import React from 'react';
import { Button, Form, Row, Col } from 'react-bootstrap';
import type { Settings } from '../../contexts/SettingsContext';
import { THEME_OPTIONS } from '../../utils/theme';
import {
  MAX_READER_TEXT_SIZE, MAX_READING_PANE_WIDTH, MIN_READER_TEXT_SIZE, MIN_READING_PANE_WIDTH,
  PARAGRAPH_SPACING_OPTIONS, readerContentMaxWidth, readerFontFamily,
} from '../../utils/readerAppearance';
import ReaderWidthControl from '../reader/ReaderWidthControl';

export type SettingsChangeHandler = (
  event: React.ChangeEvent<HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement>
) => void;

interface AppearanceSettingsProps {
  settings: Settings;
  handleChange: SettingsChangeHandler;
  setReaderContentWidth: (width: number) => void;
  resetReadingAppearance: () => void;
}

const AppearanceSettings = ({ settings, handleChange, setReaderContentWidth, resetReadingAppearance }: AppearanceSettingsProps) => {
  return (
    <>
      <div className="settings-control-group">
        <Row>
          <Col md={6}>
            <Form.Group className="mb-3" controlId="theme">
              <Form.Label>Theme</Form.Label>
              <Form.Select name="theme" value={settings.theme} onChange={handleChange}>
                {THEME_OPTIONS.map(option => (
                  <option key={option.value} value={option.value}>{option.label}</option>
                ))}
              </Form.Select>
              <Form.Text className="text-muted">
                High Contrast themes are optional. System Default follows your device&apos;s light or dark appearance.
              </Form.Text>
            </Form.Group>
          </Col>
          <Col md={6}>
            <Form.Group className="mb-3" controlId="textFont">
              <Form.Label>Font Family</Form.Label>
              <Form.Select name="textFont" value={settings.textFont} onChange={handleChange}>
                <option value="default">Default (Inter)</option>
                <option value="serif">Serif (Lora)</option>
                <option value="open-sans">Open Sans</option>
                <option value="lato">Lato</option>
                <option value="atkinson">Atkinson Hyperlegible</option>
                <option value="merriweather">Merriweather</option>
                <option value="roboto-slab">Roboto Slab</option>
                <option value="monospace">Monospace</option>
                <option value="comic-sans">Comic Sans</option>
                <option value="dyslexic">OpenDyslexic</option>
              </Form.Select>
            </Form.Group>
          </Col>
        </Row>
      </div>

      <div className="settings-control-group">
        <h3 className="h6">Reading comfort</h3>
        <p className="small text-muted">Try the font, spacing and width that work for your reading.</p>
        <Row>
          <Col md={4}>
            <Form.Group className="mb-3" controlId="textSize">
              <Form.Label>Text Size ({settings.textSize}px)</Form.Label>
              <Form.Range name="textSize" min={MIN_READER_TEXT_SIZE} max={MAX_READER_TEXT_SIZE} value={settings.textSize} onChange={handleChange} />
              <div className="d-flex justify-content-between">
                <small className="text-muted">Small</small>
                <small className="text-muted">Large</small>
              </div>
            </Form.Group>
          </Col>
          <Col md={4}>
            <Form.Group className="mb-3" controlId="lineSpacing">
              <Form.Label>Line Spacing</Form.Label>
              <Form.Select name="lineSpacing" value={settings.lineSpacing} onChange={handleChange}>
                <option value={1.5}>Default (1.5)</option>
                <option value={1.75}>Relaxed (1.75)</option>
                <option value={2.0}>Spacious (2.0)</option>
              </Form.Select>
            </Form.Group>
          </Col>
          <Col md={4}>
            <Form.Group className="mb-3" controlId="paragraphSpacing">
              <Form.Label>Paragraph Spacing</Form.Label>
              <Form.Select name="paragraphSpacing" value={settings.paragraphSpacing} onChange={handleChange}>
                {PARAGRAPH_SPACING_OPTIONS.every(([value]) => value !== settings.paragraphSpacing) &&
                  <option value={settings.paragraphSpacing}>{settings.paragraphSpacing} em (custom)</option>}
                {PARAGRAPH_SPACING_OPTIONS.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
              </Form.Select>
            </Form.Group>
          </Col>
        </Row>
      </div>

      <div className="settings-control-group">
        <Row>
          <Col md={6}>
            <Form.Group className="mb-3" controlId="readingUiMode">
              <Form.Label>Reader Display Mode</Form.Label>
              <Form.Select name="readingUiMode" value={settings.readingUiMode} onChange={handleChange}>
                <option value="classic">Classic</option>
                <option value="modern">Modern</option>
              </Form.Select>
            </Form.Group>
          </Col>
          <Col md={6}>
            <Form.Group className="mb-3" controlId="readingDensity">
              <Form.Label>Reading Density</Form.Label>
              <Form.Select name="readingDensity" value={settings.readingDensity} onChange={handleChange}>
                <option value="compact">Compact</option>
                <option value="balanced">Balanced</option>
                <option value="spacious">Spacious</option>
              </Form.Select>
            <Form.Text>Applies to mobile text and audio transcripts.</Form.Text>
            </Form.Group>
          </Col>
        </Row>
      </div>

      <div className="settings-control-group">
        <Form.Group className="mb-3" controlId="leftPanelWidth">
          <Form.Label>Preferred Reading Panel Width ({settings.leftPanelWidth}%)</Form.Label>
          <Form.Range name="leftPanelWidth" min={MIN_READING_PANE_WIDTH} max={MAX_READING_PANE_WIDTH} value={settings.leftPanelWidth} onChange={handleChange} />
          <Form.Text>Word Info keeps a minimum width on desktop.</Form.Text>
        </Form.Group>

        <ReaderWidthControl width={settings.readerContentWidth} onChange={setReaderContentWidth} />
      </div>

      <div className="settings-control-group">
        <Form.Group className="mb-3" controlId="readerTextAlignment">
          <Form.Label>Body Text Alignment</Form.Label>
          <Form.Select name="readerTextAlignment" value={settings.readerTextAlignment} onChange={handleChange}>
            <option value="left">Start of line (follows reading direction)</option>
            <option value="justify">Justified</option>
          </Form.Select>
        </Form.Group>

        <Form.Group className="mb-3" controlId="showWordInfoPanel">
          <Form.Check
            type="switch"
            name="showWordInfoPanel"
            label="Show word info side panel by default on desktop"
            checked={settings.showWordInfoPanel}
            onChange={handleChange}
          />
        </Form.Group>

        <Form.Group className="mb-0" controlId="readerParagraphIndent">
          <Form.Check
            type="switch"
            name="readerParagraphIndent"
            label="Indent body paragraphs"
            checked={settings.readerParagraphIndent}
            onChange={handleChange}
          />
        </Form.Group>
      </div>

      <div className="settings-control-group">
        <Form.Group className="mb-3" controlId="readerStatusMarkersEnabled">
          <Form.Check
            type="switch"
            name="readerStatusMarkersEnabled"
            label="Experimental word-status markers"
            checked={settings.readerStatusMarkersEnabled}
            onChange={handleChange}
            aria-describedby="readerStatusMarkersHelp"
          />
          <Form.Text id="readerStatusMarkersHelp" className="text-muted">
            Adds non-color cues independently of your theme. Off by default; these styles await multilingual and user review.
            Known and Ignored words remain plain.
          </Form.Text>
        </Form.Group>
        <figure className="settings-reading-preview" aria-label="Synthetic reading preview">
          <div className="settings-reading-preview-text" lang="en" style={{
            maxWidth: readerContentMaxWidth(settings.readerContentWidth),
            fontSize: `${settings.textSize}px`, lineHeight: settings.lineSpacing,
            fontFamily: readerFontFamily(settings.textFont), rowGap: `${settings.paragraphSpacing}em`,
            textIndent: settings.readerParagraphIndent ? '1.5em' : 0,
            textAlign: settings.readerTextAlignment === 'justify' ? 'justify' : 'start',
          }}>
            <p>
              A <span className="highlighted-word word-status-0">quiet</span>{' '}
              <span className="highlighted-word word-status-1">garden</span>{' '}
              <span className="highlighted-word word-status-2">welcomes</span>{' '}
              <span className="highlighted-word word-status-3">curious</span>{' '}
              <span className="highlighted-word word-status-4">readers</span>{' '}
              <span className="word-status-5">each</span> <span className="word-status-6">day.</span>{' '}
              In the morning, sunlight reaches the stone path before it warms the benches.
            </p>
            <p>
              By afternoon, the garden fills with the rustle of pages. Someone has left a book
              beside the gate for the next visitor.
            </p>
          </div>
          <figcaption className="text-muted">
            Word statuses shown in order are Untracked, New, Learning, Familiar, Advanced, Known, and Ignored.
          </figcaption>
        </figure>
        <Button type="button" variant="outline-secondary" size="sm" className="mt-3"
          onClick={resetReadingAppearance}>Reset reading appearance</Button>
      </div>
    </>
  );
};

export default AppearanceSettings;
