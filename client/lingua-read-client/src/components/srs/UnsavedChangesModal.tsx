import { useId } from 'react';
import { Button } from 'react-bootstrap';
import { Modal } from '../SessionPortals';

type Props = {
  show: boolean;
  onKeepEditing: () => void;
  onDiscard: () => void;
  onExited?: () => void;
};

export default function UnsavedChangesModal({ show, onKeepEditing, onDiscard, onExited }: Props) {
  const titleId = useId();
  return (
    <Modal
      show={show}
      onHide={onKeepEditing}
      onExited={onExited}
      animation={false}
      restoreFocus={false}
      centered
      aria-labelledby={titleId}
      data-testid="unsaved-changes-modal"
    >
      <Modal.Header closeButton>
        <Modal.Title id={titleId}>Unsaved changes</Modal.Title>
      </Modal.Header>
      <Modal.Body>
        You have unsaved changes to this card. Do you want to keep editing or discard them?
      </Modal.Body>
      <Modal.Footer>
        <Button type="button" variant="primary" onClick={onKeepEditing}>
          Keep editing
        </Button>
        <Button type="button" variant="outline-danger" onClick={onDiscard}>
          Discard changes
        </Button>
      </Modal.Footer>
    </Modal>
  );
}
