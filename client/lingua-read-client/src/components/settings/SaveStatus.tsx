import { useRef } from 'react';
import { Button, Spinner } from 'react-bootstrap';
import type { AutoSaveStatus } from '../../hooks/useAutoSave';

interface SaveStatusProps {
  status: AutoSaveStatus;
  error: string | null;
  onRetry: () => void;
}

const SaveStatus = ({ status, error, onRetry }: SaveStatusProps) => {
  const statusRef = useRef<HTMLDivElement>(null);
  const isError = status === 'error';
  return (
    <div ref={statusRef} tabIndex={-1} className="settings-save-status" data-status={status}>
      {status === 'idle' && <span>Changes are saved automatically.</span>}
      <div role="status" aria-atomic="true" className="settings-save-status-message">
        {(status === 'pending' || status === 'saving') && (
          <>
            <Spinner animation="border" size="sm" aria-hidden="true" />
            <span>Saving…</span>
          </>
        )}
        {status === 'saved' && (
          <>
            <i className="bi bi-check-circle-fill" aria-hidden="true" />
            <span>All changes saved</span>
          </>
        )}
      </div>
      {isError && (
        <div className="settings-save-status-error">
          <div role="alert" tabIndex={0} className="settings-save-status-message">
            <i className="bi bi-exclamation-triangle-fill" aria-hidden="true" />
            <span>Couldn't save your changes{error ? `: ${error}` : '.'}</span>
          </div>
          <Button variant="outline-secondary" size="sm" type="button" onClick={() => {
            statusRef.current?.focus({ preventScroll: true });
            onRetry();
          }}>
            Retry
          </Button>
        </div>
      )}
    </div>
  );
};

export default SaveStatus;
