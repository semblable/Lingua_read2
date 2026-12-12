import { useEffect, useRef, useState, type RefObject } from 'react';
import { readingPaneRange } from '../../utils/readerAppearance';

interface ReaderPaneDividerProps {
  containerRef: RefObject<HTMLDivElement | null>;
  wordPanelRef: RefObject<HTMLDivElement | null>;
  readingPaneId: string;
  width: number;
  widthLimit: number;
  onWidthChange: (width: number) => void;
  onWidthLimitChange: (limit: number) => void;
}

export default function ReaderPaneDivider({
  containerRef, wordPanelRef, readingPaneId, width, widthLimit, onWidthChange, onWidthLimitChange,
}: ReaderPaneDividerProps) {
  const drag = useRef<{ offset: number; width: number } | null>(null);
  const [draggedWidth, setDraggedWidth] = useState<number | null>(null);
  const range = readingPaneRange(widthLimit);
  const appliedWidth = Math.min(width, range.max);
  const displayedWidth = Math.min(draggedWidth ?? appliedWidth, range.max);

  useEffect(() => {
    const container = containerRef.current;
    const wordPanel = wordPanelRef.current;
    if (!container || !wordPanel) return;

    const measure = () => {
      const availableWidth = container.getBoundingClientRect().width;
      if (availableWidth <= 0) return;
      const sidebarMinimum = parseFloat(getComputedStyle(wordPanel).minWidth) || 0;
      onWidthLimitChange(Math.round((1 - sidebarMinimum / availableWidth) * 100));
    };
    measure();
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(measure);
    observer?.observe(container);
    observer?.observe(wordPanel);
    return () => {
      observer?.disconnect();
      container.style.removeProperty('--reader-drag-pane-width');
    };
  }, [containerRef, wordPanelRef, onWidthLimitChange]);

  const clamp = (requestedWidth: number) =>
    Math.max(range.min, Math.min(range.max, Math.round(requestedWidth)));
  const resize = (requestedWidth: number) => {
    const nextWidth = clamp(requestedWidth);
    if (nextWidth !== appliedWidth) onWidthChange(nextWidth);
  };
  const clearDrag = () => {
    drag.current = null;
    containerRef.current?.style.removeProperty('--reader-drag-pane-width');
    setDraggedWidth(null);
  };

  return <div
    className="reader-pane-divider"
    role="separator"
    aria-label="Reading pane width"
    aria-orientation="vertical"
    aria-controls={readingPaneId}
    aria-valuemin={range.min}
    aria-valuemax={range.max}
    aria-valuenow={displayedWidth}
    aria-valuetext={`${displayedWidth}% reading pane`}
    tabIndex={0}
    onPointerDown={event => {
      if (!event.isPrimary || event.button !== 0) return;
      const divider = event.currentTarget;
      const bounds = divider.getBoundingClientRect();
      drag.current = { offset: event.clientX - (bounds.left + bounds.width / 2), width: appliedWidth };
      divider.focus({ preventScroll: true });
      divider.setPointerCapture(event.pointerId);
      event.preventDefault();
    }}
    onPointerMove={event => {
      const current = drag.current;
      const container = containerRef.current;
      if (!current || !container || !event.currentTarget.hasPointerCapture(event.pointerId)) return;
      const bounds = container.getBoundingClientRect();
      if (!bounds.width) return;
      const nextWidth = clamp(((event.clientX - current.offset - bounds.left) / bounds.width) * 100);
      if (nextWidth === current.width) return;
      current.width = nextWidth;
      // Reflow the panes while dragging without updating the entire lesson on every move.
      container.style.setProperty('--reader-drag-pane-width', `${nextWidth}%`);
      setDraggedWidth(nextWidth);
    }}
    onPointerUp={event => {
      if (!drag.current || !event.currentTarget.hasPointerCapture(event.pointerId)) return;
      const nextWidth = drag.current.width;
      clearDrag();
      resize(nextWidth);
    }}
    onLostPointerCapture={() => { if (drag.current) clearDrag(); }}
    onKeyDown={event => {
      const step = event.shiftKey ? 5 : 1;
      let requestedWidth: number | undefined;
      switch (event.key) {
        case 'ArrowLeft': requestedWidth = appliedWidth - step; break;
        case 'ArrowRight': requestedWidth = appliedWidth + step; break;
        case 'Home': requestedWidth = range.min; break;
        case 'End': requestedWidth = range.max; break;
        case 'Escape':
          if (!drag.current) return;
          // Keep the pointer captured until release so it can't click the lesson.
          clearDrag();
          break;
        default: return;
      }
      if (requestedWidth !== undefined && !drag.current) resize(requestedWidth);
      event.preventDefault();
      event.stopPropagation();
    }}
  />;
}
