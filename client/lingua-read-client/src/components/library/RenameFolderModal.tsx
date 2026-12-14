import React, { useState, useEffect } from 'react';
import { Form, Button, Alert } from 'react-bootstrap';
import { Modal } from '../SessionPortals';
import { DEFAULT_FOLDER_COLOR, FOLDER_COLORS } from './folderColors';
import type { LibraryFolder } from '../../utils/store';

interface RenameFolderModalProps {
  show: boolean;
  onHide: () => void;
  folder: LibraryFolder | null;
  onSubmit: (folderId: number, payload: { name: string; color: string }) => Promise<void> | void;
}

const RenameFolderModal = ({ show, onHide, folder, onSubmit }: RenameFolderModalProps) => {
  const [name, setName] = useState('');
  const [color, setColor] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (folder) {
      setName(folder.name ?? '');
      setColor(folder.color || '');
    }
    setError(null);
  }, [folder]);

  const handleSubmit = async (e: React.FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    if (!name.trim() || !folder) return;
    setSubmitting(true);
    setError(null);
    try {
      await onSubmit(folder.folderId as number, { name: name.trim(), color: color || '' });
      onHide();
    } catch (err: unknown) {
      setError((err as Error)?.message || 'Failed to rename folder');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <Modal show={show} onHide={onHide} centered>
      <Form onSubmit={handleSubmit}>
        <Modal.Header closeButton>
          <Modal.Title>Edit Folder</Modal.Title>
        </Modal.Header>
        <Modal.Body>
          {error && <Alert variant="danger" className="py-2 mb-2">{error}</Alert>}
          <Form.Group className="mb-3">
            <Form.Label>Folder Name</Form.Label>
            <Form.Control
              type="text"
              value={name}
              onChange={(e) => setName(e.target.value)}
              autoFocus
              maxLength={200}
              required
            />
          </Form.Group>
          <Form.Group>
            <Form.Label>Color (optional)</Form.Label>
            <div className="d-flex gap-2 flex-wrap">
              <button
                type="button"
                aria-label="Use default folder color"
                aria-pressed={color === ''}
                onClick={() => setColor('')}
                style={{
                  width: 28,
                  height: 28,
                  borderRadius: '50%',
                  backgroundColor: DEFAULT_FOLDER_COLOR,
                  display: 'inline-block',
                  cursor: 'pointer',
                  border: color === '' ? '3px solid #000' : '3px solid transparent',
                  transition: 'border-color 0.15s'
                }}
                title="Default"
               />
              {Object.entries(FOLDER_COLORS).map(([colorName, colorValue]) => (
                <button
                  type="button"
                  aria-label={`Select ${colorName} folder color`}
                  aria-pressed={color === colorName}
                  key={colorName}
                  onClick={() => setColor(color === colorName ? '' : colorName)}
                  style={{
                    width: 28,
                    height: 28,
                    borderRadius: '50%',
                    backgroundColor: colorValue,
                    display: 'inline-block',
                    cursor: 'pointer',
                    border: color === colorName ? '3px solid #000' : '3px solid transparent',
                    transition: 'border-color 0.15s'
                  }}
                  title={colorName}
                 />
              ))}
            </div>
          </Form.Group>
        </Modal.Body>
        <Modal.Footer>
          <Button variant="secondary" onClick={onHide}>Cancel</Button>
          <Button variant="primary" type="submit" disabled={!name.trim() || submitting}>
            {submitting ? 'Saving...' : 'Save'}
          </Button>
        </Modal.Footer>
      </Form>
    </Modal>
  );
};

export default RenameFolderModal;
