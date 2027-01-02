export const MIN_READER_CONTENT_WIDTH = 520;
export const MAX_READER_CONTENT_WIDTH = 2560;
export const DEFAULT_READER_CONTENT_WIDTH = 680;
export const FULL_READER_CONTENT_WIDTH = 0;
export const DEFAULT_READER_UI_MODE = 'classic';
export const MIN_READER_TEXT_SIZE = 10;
export const MAX_READER_TEXT_SIZE = 36;
export const MIN_READING_PANE_WIDTH = 10;
export const MAX_READING_PANE_WIDTH = 100;
export const PARAGRAPH_SPACING_OPTIONS = [[0.6, 'Tight'], [1, 'Normal'], [1.6, 'Relaxed']] as const;

export const DEFAULT_READER_APPEARANCE = {
  textSize: 19,
  textFont: 'default',
  readerContentWidth: DEFAULT_READER_CONTENT_WIDTH,
  readingDensity: 'balanced',
  readerParagraphIndent: false,
  readerTextAlignment: 'left',
  leftPanelWidth: 85,
  lineSpacing: 1.75,
  paragraphSpacing: 1,
} as const;

export const readerContentMaxWidth = (width: number | null | undefined): string =>
  width === FULL_READER_CONTENT_WIDTH ? '100%' : `${width ?? DEFAULT_READER_CONTENT_WIDTH}px`;

export function readingPaneRange(availableWidth = MAX_READING_PANE_WIDTH) {
  const max = Math.max(0, Math.min(MAX_READING_PANE_WIDTH, availableWidth));
  return { min: Math.min(MIN_READING_PANE_WIDTH, max), max };
}

const inter = { value: 'inter', label: 'Inter', family: 'var(--font-family-sans-serif)' } as const;

// Keep the stored keys 'default' and 'serif' in sync with existing accounts.
export const READER_FONTS = [
  { value: 'default', label: 'Literata (default)', family: "'Literata Variable', Georgia, serif" },
  { value: 'source-serif-4', label: 'Source Serif 4', family: "'Source Serif 4 Variable', Georgia, serif" },
  { value: 'eb-garamond', label: 'EB Garamond', family: "'EB Garamond Variable', Georgia, serif" },
  { value: 'merriweather', label: 'Merriweather', family: "'Merriweather', serif" },
  { value: 'serif', label: 'Lora', family: 'var(--font-family-serif)' },
  { value: 'roboto-slab', label: 'Roboto Slab', family: "'Roboto Slab', serif" },
  inter,
  { value: 'atkinson', label: 'Atkinson Hyperlegible', family: "'Atkinson Hyperlegible', sans-serif" },
  { value: 'open-sans', label: 'Open Sans', family: "'Open Sans', sans-serif" },
  { value: 'lato', label: 'Lato', family: "'Lato', sans-serif" },
  { value: 'monospace', label: 'Monospace', family: "'Courier New', monospace" },
  { value: 'comic-sans', label: 'Comic Sans', family: "'Comic Sans MS', 'Comic Sans', cursive" },
  { value: 'dyslexic', label: 'OpenDyslexic', family: "'OpenDyslexic', sans-serif" },
] as const;

// Older clients also saved arbitrary font names. Show the same fallback in both pickers and the text.
export const readerFontOption = (font?: string | null) => {
  const key = font?.trim().toLowerCase() || DEFAULT_READER_APPEARANCE.textFont;
  return READER_FONTS.find(option => option.value === key) ?? inter;
};

export const readerFontFamily = (font?: string | null): string => readerFontOption(font).family;
