import { useCallback, useContext, useEffect, useId, useRef, type ReactNode } from 'react';
import { Modal } from '../SessionPortals';
import { SessionPortalContext } from '../../contexts/SessionPortalContext';
import { useReducedMotion } from '../../hooks/useReducedMotion';
import { containModalTabKey } from '../../utils/keyboard';

/** The narrow lookup uses the same native modal lifecycle as other app dialogs. */
export default function WordLookupSheet({ show, onClose, onRestoreFocus, children }: {
  show: boolean;
  onClose: () => void;
  onRestoreFocus: () => void;
  children: ReactNode;
}) {
  const titleId = useId();
  const restorePending = useRef(false);
  const inertTargetRef = useRef<{ element: HTMLElement; wasInert: boolean } | null>(null);
  const dialogNodeRef = useRef<HTMLElement | null>(null);
  const modalEnteredRef = useRef(false);
  const enteredReducedMotionRef = useRef(false);
  const reducedMotion = useReducedMotion();
  const session = useContext(SessionPortalContext);
  const backgroundId = session?.backgroundId ?? 'root';
  const sessionBlocked = Boolean(session?.blocked);
  const releaseInert = useCallback(() => {
    const target = inertTargetRef.current;
    if (!target) return;
    inertTargetRef.current = null;
    target.element.inert = target.wasInert;
  }, []);
  useEffect(() => {
    if (!show) {
      // Release immediately if Modal never entered (e.g. unresolved container) or if
      // reducedMotion toggled from true -> false on the same render as closing.
      if (!modalEnteredRef.current || enteredReducedMotionRef.current) {
        modalEnteredRef.current = false;
        dialogNodeRef.current = null;
        releaseInert();
      }
      return;
    }
    restorePending.current = true;
    // The session guard owns a separate background so its dialog stays interactive.
    const background = document.getElementById(backgroundId);
    if (!background) {
      releaseInert();
      return;
    }
    if (inertTargetRef.current?.element !== background) {
      releaseInert();
      inertTargetRef.current = { element: background, wasInert: background.inert };
      background.inert = true;
    }
  }, [backgroundId, reducedMotion, releaseInert, show]);
  useEffect(() => () => releaseInert(), [releaseInert]);
  return (
    <Modal show={show} onHide={onClose}
      onEnter={(node?: HTMLElement) => {
        dialogNodeRef.current = node ?? null;
        modalEnteredRef.current = true;
        enteredReducedMotionRef.current = reducedMotion;
      }}
      onExiting={(node?: HTMLElement) => {
        if (node) dialogNodeRef.current = node;
      }}
      onExited={(node?: HTMLElement) => {
        const dialogNode = node ?? dialogNodeRef.current;
        dialogNodeRef.current = null;
        modalEnteredRef.current = false;
        releaseInert();
        // NoopTransition also calls onExited on the initial closed mount.
        if (!restorePending.current) return;
        restorePending.current = false;
        if (sessionBlocked || document.getElementById(backgroundId)?.closest('[hidden],[inert]')) return;
        const active = document.activeElement;
        const focusMovedElsewhere = active instanceof HTMLElement
          && active !== document.body
          && active !== document.documentElement
          && !dialogNode?.contains(active);
        if (focusMovedElsewhere) return;
        onRestoreFocus();
      }} restoreFocus={false}
      animation={!reducedMotion} aria-labelledby={titleId} dialogClassName="word-info-sheet-dialog"
      contentClassName="word-info-sheet" scrollable onKeyDown={containModalTabKey}>
      <Modal.Header closeButton closeLabel="Close word information">
        <Modal.Title id={titleId} as="h2" className="h5">Word information</Modal.Title>
      </Modal.Header>
      <Modal.Body className="word-info-sheet-content">{children}</Modal.Body>
    </Modal>
  );
}
