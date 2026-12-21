import { useCallback, useContext, useEffect, useId, useRef, useState, type ReactNode } from 'react';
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
  const reducedMotion = useReducedMotion();
  const [transition, setTransition] = useState(() => ({ show, animated: !reducedMotion }));
  if (transition.show !== show) {
    // Keep the same transition mounted through exit so Bootstrap can finish cleanup.
    setTransition({ show, animated: show ? !reducedMotion : transition.animated });
  }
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
      // The exit callback may be absent if the modal never mounted.
      if (!modalEnteredRef.current) {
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
  }, [backgroundId, releaseInert, show]);
  useEffect(() => () => releaseInert(), [releaseInert]);
  return (
    <Modal show={show} onHide={onClose}
      onEnter={(node?: HTMLElement) => {
        dialogNodeRef.current = node ?? null;
        modalEnteredRef.current = true;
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
      animation={transition.animated} aria-labelledby={titleId} dialogClassName="word-info-sheet-dialog"
      contentClassName="word-info-sheet" scrollable onKeyDown={containModalTabKey}>
      <Modal.Header closeButton closeLabel="Close word information">
        <Modal.Title id={titleId} as="h2" className="h5">Word information</Modal.Title>
      </Modal.Header>
      <Modal.Body className="word-info-sheet-content">{children}</Modal.Body>
    </Modal>
  );
}
