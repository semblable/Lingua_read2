export const MIN_READER_CONTENT_WIDTH = 520;
export const MAX_READER_CONTENT_WIDTH = 2560;
export const DEFAULT_READER_CONTENT_WIDTH = 740;
export const FULL_READER_CONTENT_WIDTH = 0;
export const DEFAULT_READER_UI_MODE = 'classic';
export const MIN_READER_TEXT_SIZE = 10;
export const MAX_READER_TEXT_SIZE = 36;
export const MIN_READING_PANE_WIDTH = 10;
export const MAX_READING_PANE_WIDTH = 100;
export const PARAGRAPH_SPACING_OPTIONS = [[0.6, 'Tight'], [1, 'Normal'], [1.6, 'Relaxed']] as const;

export const DEFAULT_READER_APPEARANCE = {
  textSize: 16,
  textFont: 'default',
  readerContentWidth: DEFAULT_READER_CONTENT_WIDTH,
  readingDensity: 'balanced',
  readerParagraphIndent: true,
  readerTextAlignment: 'left',
  leftPanelWidth: 85,
  lineSpacing: 1.5,
  paragraphSpacing: 1,
} as const;

export const readerContentMaxWidth = (width: number | null | undefined): string =>
  width === FULL_READER_CONTENT_WIDTH ? '100%' : `${width ?? DEFAULT_READER_CONTENT_WIDTH}px`;

export function readingPaneRange(availableWidth = MAX_READING_PANE_WIDTH) {
  const max = Math.max(0, Math.min(MAX_READING_PANE_WIDTH, availableWidth));
  return { min: Math.min(MIN_READING_PANE_WIDTH, max), max };
}

// Shared by the synthetic settings preview and reader presentations.
export const readerFontFamily = (font: string): string => {
  switch (font) {
    case 'serif': return 'var(--font-family-serif)';
    case 'lato': return "'Lato', sans-serif";
    case 'open-sans': return "'Open Sans', sans-serif";
    case 'atkinson': return "'Atkinson Hyperlegible', sans-serif";
    case 'merriweather': return "'Merriweather', serif";
    case 'roboto-slab': return "'Roboto Slab', serif";
    case 'comic-sans': return "'Comic Sans MS', 'Comic Sans', cursive";
    case 'monospace': return "'Courier New', monospace";
    case 'dyslexic': return "'OpenDyslexic', sans-serif";
    default: return 'var(--font-family-sans-serif)';
  }
};
