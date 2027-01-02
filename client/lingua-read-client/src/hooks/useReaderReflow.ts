import { useCallback, useEffect, useLayoutEffect, useRef, type RefObject } from 'react';
import type { Settings } from '../contexts/SettingsContext';

type ReadingAnchor = { word: Element; top: number; pane: HTMLElement | null };

// Keep the line near the middle of the visible passage in place. The modern
// desktop reader scrolls its own pane, other layouts scroll the page.
function capturePassage(ref: RefObject<HTMLDivElement | null>): ReadingAnchor | null {
  const content = ref.current;
  if (!content?.classList.contains('text-content')) return null;
  const surface = content.closest<HTMLElement>('.reader-main-surface');
  const pane = surface && getComputedStyle(surface).overflowY === 'auto' ? surface : null;
  const bounds = (pane ?? content).getBoundingClientRect();
  if (pane ? !pane.scrollTop : bounds.top >= 0) return null;
  const top = Math.max(bounds.top, 0);
  const bottom = Math.min(bounds.bottom, window.innerHeight);
  if (bottom <= top) return null;

  // The text is in reading order. Probe only a handful of word boxes, even
  // in long chapters, and leave the browser's selection untouched.
  const words = content.getElementsByClassName('clickable-word');
  const middle = (top + bottom) / 2;
  let low = 0;
  let high = words.length;
  while (low < high) {
    const index = Math.floor((low + high) / 2);
    if (words[index].getBoundingClientRect().bottom < middle) low = index + 1;
    else high = index;
  }
  const word = words.item(low);
  if (!word) return null;
  const y = word.getBoundingClientRect().top;
  return y < bottom ? { word, top: y, pane } : null;
}

// Failed CSS font faces stay in the error state even after connectivity
// returns. Recreate their declarations in place, keeping the original URLs,
// unicode ranges and weights so only the subsets in use are requested.
function retryFailedFonts() {
  const failed = new Set<string>();
  const unquote = (family: string) => family.replace(/^["']|["']$/g, '');
  document.fonts?.forEach(face => {
    if (face.status === 'error') failed.add(unquote(face.family));
  });
  if (!failed.size) return;
  for (const sheet of document.styleSheets) {
    if (!sheet.href || new URL(sheet.href).origin !== location.origin) continue;
    const rules = sheet.cssRules;
    for (let i = 0; i < rules.length; i++) {
      const rule = rules[i];
      if (rule instanceof CSSFontFaceRule && failed.has(unquote(rule.style.getPropertyValue('font-family')))) {
        sheet.insertRule(rule.cssText, i);
        sheet.deleteRule(i + 1);
      }
    }
  }
}

function restorePassage(content: RefObject<HTMLDivElement | null>, anchor: ReadingAnchor | null) {
  if (!anchor) return;
  const { word, top, pane } = anchor;
  const restore = () => {
    if (!content.current?.contains(word)) return;
    const offset = word.getBoundingClientRect().top - top;
    if (Math.abs(offset) < 1) return;
    if (pane) pane.scrollTop += offset;
    else window.scrollBy({ top: offset, behavior: 'instant' });
  };
  restore();
  // A cold font can replace its fallback a frame or more after React
  // commits. Stop following the old anchor if the reader moves on.
  if (document.fonts?.status !== 'loading') return;
  const controller = new AbortController();
  const cancel = () => controller.abort();
  for (const event of ['wheel', 'touchstart', 'pointerdown', 'keydown']) {
    window.addEventListener(event, cancel, { capture: true, signal: controller.signal });
  }
  void document.fonts.ready.then(() => {
    if (!controller.signal.aborted) restore();
    cancel();
  });
  return cancel;
}

export function useReaderReflow(
  content: RefObject<HTMLDivElement | null>,
  settings: Settings,
  save: (patch: Partial<Settings>) => void,
) {
  const pending = useRef<ReadingAnchor | null>(null);
  useEffect(() => {
    let cancel: (() => void) | undefined;
    const reconnect = () => {
      cancel?.();
      const anchor = capturePassage(content);
      retryFailedFonts();
      cancel = restorePassage(content, anchor);
    };
    // The connection may have returned while the reader was unmounted.
    if (navigator.onLine) retryFailedFonts();
    window.addEventListener('online', reconnect);
    return () => {
      cancel?.();
      window.removeEventListener('online', reconnect);
    };
  }, [content]);
  useLayoutEffect(() => {
    const anchor = pending.current;
    pending.current = null;
    return restorePassage(content, anchor);
  }, [content, settings.textFont, settings.textSize, settings.lineSpacing, settings.paragraphSpacing,
    settings.readerContentWidth, settings.readerParagraphIndent, settings.readerTextAlignment,
    settings.readingDensity, settings.leftPanelWidth]);
  return useCallback((patch: Partial<Settings>) => {
    pending.current = capturePassage(content);
    save(patch);
  }, [content, save]);
}
