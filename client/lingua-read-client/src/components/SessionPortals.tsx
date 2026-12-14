import { forwardRef, useContext, type RefAttributes } from 'react';
import {
  Modal as BootstrapModal, Overlay as BootstrapOverlay, OverlayTrigger as BootstrapOverlayTrigger,
  type ModalProps, type OverlayProps, type OverlayTriggerProps,
} from 'react-bootstrap';
import { SessionPortalContext } from '../contexts/SessionPortalContext';

export function Modal({ ref, ...props }: ModalProps & RefAttributes<HTMLDivElement>) {
  const session = useContext(SessionPortalContext);
  return <BootstrapModal {...props} ref={ref} container={session?.container ?? props.container}
    enforceFocus={session?.blocked ? false : props.enforceFocus}
    autoFocus={session?.blocked ? false : props.autoFocus}
    onEscapeKeyDown={session?.blocked ? event => event.preventDefault() : props.onEscapeKeyDown} />;
}

Modal.Body = BootstrapModal.Body;
Modal.Header = BootstrapModal.Header;
Modal.Title = BootstrapModal.Title;
Modal.Footer = BootstrapModal.Footer;
Modal.Dialog = BootstrapModal.Dialog;

export const Overlay = forwardRef<HTMLElement, OverlayProps>(function Overlay(props, ref) {
  const session = useContext(SessionPortalContext);
  return <BootstrapOverlay {...props} ref={ref} container={session?.container ?? props.container}
    rootCloseDisabled={session?.blocked || props.rootCloseDisabled} />;
});

export function OverlayTrigger(props: OverlayTriggerProps) {
  const session = useContext(SessionPortalContext);
  return <BootstrapOverlayTrigger {...props} container={session?.container ?? props.container}
    rootCloseDisabled={session?.blocked || props.rootCloseDisabled} />;
}
