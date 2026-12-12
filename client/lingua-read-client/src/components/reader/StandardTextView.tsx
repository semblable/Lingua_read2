import { StudyImage } from '../StudyImage';
import React from 'react';
import { Button, Spinner, Badge } from 'react-bootstrap';
import { buildDisplayBlocks, getTitleLineVariant, splitBlockIntoSentences } from '../../utils/readerText';
import type { DisplayBlock, LanguageConfig } from '../../utils/readerText';
import type { Settings } from '../../contexts/SettingsContext';
import type { ReaderText } from '../../hooks/useReaderState';

interface StandardTextViewProps {
  text: ReaderText | null;
  globalSettings: Settings;
  readingUiMode: string;
  mobileReadingConfig: {
    lineSpacing: number;
    blockPadding: string | number;
    chunkSize: number;
  };
  getFontFamilyForList: () => string;
  handleWordSelection: () => void;
  processTextContent: (text: string) => React.ReactNode;
  renderSentence: (
    processed: React.ReactNode,
    sentenceIndex: number
  ) => React.ReactNode;
  languageConfig?: LanguageConfig;
  isMobile: boolean;
  textContentRef: React.RefObject<HTMLDivElement | null>;
  canUseSentenceTts: boolean;
  isSpeakingSentence: boolean;
  sentenceTtsEnabled: boolean;
  setSentenceTtsEnabled: (value: boolean) => void;
  sentenceTtsRate: number;
  setSentenceTtsRate: (value: number | ((prev: number) => number)) => void;
  onSpeakSentence: () => void;
  handleCompleteLesson: () => void;
  handleCompleteWithoutReading?: () => void;
  completing: boolean;
  /** Offer "Finish Book" instead of "Complete Lesson" (see useReaderState). */
  isLastBookPart?: boolean;
  rightToLeft?: boolean;
}

const StandardTextView = React.memo(({
  text,
  globalSettings,
  readingUiMode,
  mobileReadingConfig,
  getFontFamilyForList,
  handleWordSelection,
  processTextContent,
  renderSentence,
  languageConfig,
  isMobile,
  textContentRef,
  canUseSentenceTts,
  isSpeakingSentence,
  sentenceTtsEnabled,
  setSentenceTtsEnabled,
  sentenceTtsRate,
  setSentenceTtsRate,
  onSpeakSentence,
  handleCompleteLesson,
  handleCompleteWithoutReading,
  completing,
  isLastBookPart = false,
  rightToLeft
}: StandardTextViewProps) => {
  if (!text?.content) return null;
  const displayBlocks = buildDisplayBlocks(text.content, text.structuredContent ?? undefined);
  let currentSentenceIndex = 0;
  const groupSentences = (sentenceElements: React.ReactNode[], groupSize: number): React.ReactNode[][] => {
    if (!Array.isArray(sentenceElements) || sentenceElements.length === 0) return [];
    const groups: React.ReactNode[][] = [];
    let currentGroup: React.ReactNode[] = [];
    let sentenceCount = 0;
    sentenceElements.forEach((sentence: React.ReactNode) => {
      currentGroup.push(sentence);
      sentenceCount += 1;
      if (sentenceCount >= groupSize) {
        groups.push(currentGroup);
        currentGroup = [];
        sentenceCount = 0;
      }
    });
    if (currentGroup.length) groups.push(currentGroup);
    return groups;
  };
  const modeClass = readingUiMode === 'modern' ? 'modern' : 'classic';
  const renderLineAsSentences = (lineText: string): React.ReactNode[] => {
    return splitBlockIntoSentences(lineText, languageConfig, text.languageCode, true).map(sentence => {
      const [, leading, body, trailing] = sentence.match(/^(\s*)([\s\S]*?\S)(\s*)$/)!;
      const index = currentSentenceIndex++;
      return <React.Fragment key={index}>{leading}{renderSentence(processTextContent(body), index)}{trailing}</React.Fragment>;
    });
  };
  const renderTitleLine = (line: string, lineIndex: number, blockKey: string, lines: string[]): React.ReactNode => {
    if (!line) {
      return <span key={`${blockKey}-spacer-${lineIndex}`} className="reader-title-line-spacer" style={{ display: 'block' }} aria-hidden="true" />;
    }

    const titleLineVariant = getTitleLineVariant(line, lineIndex, lines);

    return (
      <span
        key={`${blockKey}-line-${lineIndex}`}
        className={`reader-title-line reader-title-line-${modeClass} reader-title-line-${titleLineVariant}`}
        style={{ display: 'block' }}
      >
        {processTextContent(line)}
      </span>
    );
  };

  return (
    <div className="d-flex flex-column gap-2 h-100">
      {sentenceTtsEnabled && (
        <div className="d-flex flex-wrap align-items-center gap-1 px-2 pt-2">
          <Button
            variant="outline-primary"
            size="sm"
            onClick={onSpeakSentence}
            disabled={!canUseSentenceTts || !sentenceTtsEnabled}
            title={canUseSentenceTts ? 'Read the current sentence aloud' : 'Speech synthesis is not supported in this browser'}
          >
            {isSpeakingSentence ? 'Speaking...' : 'Speak Sentence'}
          </Button>
          <Button
            variant={sentenceTtsEnabled ? 'outline-success' : 'outline-secondary'}
            size="sm"
            onClick={() => setSentenceTtsEnabled(!sentenceTtsEnabled)}
            disabled={!canUseSentenceTts}
          >
            {sentenceTtsEnabled ? 'TTS On' : 'TTS Off'}
          </Button>
          <Button
            variant="outline-secondary"
            size="sm"
            onClick={() => setSentenceTtsRate((prev: number) => prev - 0.1)}
            disabled={!canUseSentenceTts || !sentenceTtsEnabled || sentenceTtsRate <= 0.5}
            aria-label="Decrease sentence speech rate"
          >
            -
          </Button>
          <Badge bg="info">Rate: {sentenceTtsRate.toFixed(1)}x</Badge>
          <Button
            variant="outline-secondary"
            size="sm"
            onClick={() => setSentenceTtsRate((prev: number) => prev + 0.1)}
            disabled={!canUseSentenceTts || !sentenceTtsEnabled || sentenceTtsRate >= 1.5}
            aria-label="Increase sentence speech rate"
          >
            +
          </Button>
        </div>
      )}
      <div
        className={`text-content text-content-${modeClass} reader-align-${globalSettings.readerTextAlignment || 'left'} ${globalSettings.readerParagraphIndent ? 'reader-indent-on' : 'reader-indent-off'}`}
        ref={textContentRef}
        lang={text?.languageCode || undefined}
        dir={rightToLeft === undefined ? 'auto' : rightToLeft ? 'rtl' : 'ltr'}
        style={{
          fontSize: `${globalSettings.textSize}px`,
          lineHeight: isMobile ? mobileReadingConfig.lineSpacing : 'var(--reading-line-height)',
          fontFamily: getFontFamilyForList(),
          whiteSpace: 'pre-wrap',
          // Custom properties don't appear in React.CSSProperties; cast at the
          // boundary so the `--mobile-reading-*` vars propagate to children.
          ...({
            '--mobile-reading-block-padding': mobileReadingConfig.blockPadding,
            '--mobile-reading-line-height': mobileReadingConfig.lineSpacing
          } as React.CSSProperties)
        }}
        onMouseUp={handleWordSelection}
        onTouchEnd={handleWordSelection}
      >
        {displayBlocks.map((block: DisplayBlock) => {
          if (block.type === 'image') {
            return (
              <figure key={block.key} className={`reader-image-block reader-image-block-${modeClass}`}>
                <StudyImage
                  src={block.imageUrl ?? undefined}
                  alt={block.altText || block.caption || 'Illustration'}
                  className="reader-inline-image"
                />
                {block.caption && (
                  <figcaption className="reader-image-caption">{block.caption}</figcaption>
                )}
              </figure>
            );
          }

          if (block.isTitleBlock) {
            if (!block.lines.join('').trim()) return null;
            return (
              <div
                key={`${block.key}-title`}
                className={`reader-title-block reader-title-block-${modeClass}`}
              >
                {renderSentence(
                  (block.lines ?? []).map((line: string, lineIndex: number) => renderTitleLine(line, lineIndex, block.key, block.lines ?? [])),
                  currentSentenceIndex++
                )}
              </div>
            );
          }

          const sentenceElements = renderLineAsSentences(block.text ?? '');

          if (isMobile) {
            const grouped = groupSentences(sentenceElements || [], mobileReadingConfig.chunkSize);
            return (
              <div key={block.key} className={`reading-block-group reading-block-group-${modeClass}`}>
                {grouped.map((group: React.ReactNode[], groupIndex: number) => (
                  <p key={`${block.key}-group-${groupIndex}`} className={`reading-block reading-block-${modeClass}`}>
                    {group.map((sentence: React.ReactNode, sentenceIndex: number) => (
                      <React.Fragment key={`${block.key}-group-${groupIndex}-sentence-${sentenceIndex}`}>
                        {sentence}
                      </React.Fragment>
                    ))}
                  </p>
                ))}
              </div>
            );
          }

          return (
            <p key={block.key} className={`reader-paragraph reader-paragraph-${modeClass}`}>
              {sentenceElements}
            </p>
          );
        })}
      </div>
      <div className="reader-end-of-text-actions">
        <Button
          variant="success"
          size="lg"
          onClick={handleCompleteLesson}
          disabled={completing}
        >
          {completing ? <Spinner animation="border" size="sm" /> : (isLastBookPart ? 'Finish Book' : 'Complete Lesson')}
        </Button>
        {handleCompleteWithoutReading && (
          <Button variant="outline-secondary" className="reader-complete-without-credit" onClick={handleCompleteWithoutReading} disabled={completing}>
            Complete without reading credit
          </Button>
        )}
      </div>
    </div>
  );
});

StandardTextView.displayName = 'StandardTextView';

export default StandardTextView;
