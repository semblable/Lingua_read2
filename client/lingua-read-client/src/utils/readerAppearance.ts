export const MIN_READER_CONTENT_WIDTH = 520;
export const MAX_READER_CONTENT_WIDTH = 2560;
export const DEFAULT_READER_CONTENT_WIDTH = 740;
export const FULL_READER_CONTENT_WIDTH = 0;

export const readerContentMaxWidth = (width: number | null | undefined): string =>
  width === FULL_READER_CONTENT_WIDTH ? '100%' : `${width ?? DEFAULT_READER_CONTENT_WIDTH}px`;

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
