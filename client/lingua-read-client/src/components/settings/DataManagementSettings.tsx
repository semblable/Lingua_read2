import { isMultiUser } from '../../utils/accountSession';
import React from 'react';
import { Button, Form, Alert, Spinner, Row, Col } from 'react-bootstrap';
import type { ResponseOf } from '../../utils/fetchApi';

type AudioStorageInfo = ResponseOf<'/api/UserSettings/audio-storage-size', 'get'>;

interface MessageBanner {
  type?: string;
  text?: string;
}

interface DataManagementSettingsProps {
  audioStorage: AudioStorageInfo | null;
  loadingStorage: boolean;
  storageError?: string | null;
  isBackingUp: boolean;
  backupMessage: MessageBanner;
  onBackupClick: () => void;
  restoreFile: File | null;
  isRestoring: boolean;
  restoreMessage: MessageBanner;
  onRestoreFileChange: (e: React.ChangeEvent<HTMLInputElement>) => void;
  onRestoreClick: () => void;
  fileInputRef: React.RefObject<HTMLInputElement | null>;
  isResettingStats: boolean;
  resetStatsMessage: MessageBanner;
  onResetStatistics: () => void;
}

const DataManagementSettings = ({
  audioStorage,
  loadingStorage,
  storageError,
  isBackingUp,
  backupMessage,
  onBackupClick,
  restoreFile,
  isRestoring,
  restoreMessage,
  onRestoreFileChange,
  onRestoreClick,
  fileInputRef,
  isResettingStats,
  resetStatsMessage,
  onResetStatistics
}: DataManagementSettingsProps) => {
  return (
    <>
      <div className="settings-control-group">
        <h3 className="settings-subheading mb-2">Audio storage</h3>
        <p className="text-muted small mb-2">Total size of your audiobooks and audio lessons.</p>
        {loadingStorage && <Spinner animation="border" size="sm" role="status">
          <span className="visually-hidden">Loading audio storage…</span>
        </Spinner>}
        {storageError && <Alert variant="danger" className="mt-2">{storageError}</Alert>}
        {audioStorage && !loadingStorage && (
          <Row>
            <Col md={6}>
              <strong>Total size</strong>{' '}
              {(audioStorage.totalSizeGB ?? 0) > 0.1
                ? `${audioStorage.totalSizeGB ?? 0} GB`
                : `${audioStorage.totalSizeMB ?? 0} MB`}
            </Col>
            <Col md={6}>
              <strong>Total files</strong> {audioStorage.totalFiles ?? 0}
            </Col>
            <Col xs={12}>
              <small className="text-muted mt-1 d-block">{isMultiUser() ? 'Each audio upload can be up to 2 GiB including subtitles and form data. Your host may limit total storage.' : 'You can upload up to 5 GB of audio per book.'}</small>
            </Col>
          </Row>
        )}
      </div>

      {!isMultiUser() && <div className="settings-control-group">
        <h3 className="settings-subheading mb-2">Backup</h3>
        <p className="text-muted small mb-2">
          This backup contains the database. Save uploaded audio, EPUB assets, cover images,
          server configuration, and the Data Protection key ring separately. The keys are needed
          to recover saved provider credentials.
        </p>
        {backupMessage.text && <Alert variant={backupMessage.type} className="mt-2">{backupMessage.text}</Alert>}
        <Button variant="secondary" size="sm" onClick={onBackupClick} disabled={isBackingUp}>
          {isBackingUp ? (
            <>
              <Spinner animation="border" size="sm" className="me-2" />
              Backing up...
            </>
          ) : 'Download backup'}
        </Button>
      </div>}

      <div className="settings-data-actions" role="group" aria-labelledby="settings-irreversible-actions">
        <h3 className="settings-subheading mb-3" id="settings-irreversible-actions">Irreversible actions</h3>
        {!isMultiUser() && <div className="settings-control-group">
          <h4 className="settings-subheading mb-2">Restore from backup</h4>
          <p id="settings-restore-warning" className="small mb-2">
            Restoring replaces all current database data. Keep a current backup and restore matching
            uploaded media and encryption keys separately.
          </p>
          <Form.Group controlId="restoreFile" className="mb-3">
            <Form.Label className="small">Select backup file (.backup)</Form.Label>
            <Form.Control
              type="file"
              accept=".backup"
              onChange={onRestoreFileChange}
              ref={fileInputRef}
              disabled={isRestoring}
              size="sm"
            />
          </Form.Group>
          {restoreMessage.text && <Alert variant={restoreMessage.type} className="mt-2">{restoreMessage.text}</Alert>}
          <Button variant="danger" size="sm" onClick={onRestoreClick} disabled={isRestoring || !restoreFile}
            aria-describedby="settings-restore-warning">
            {isRestoring ? (
              <>
                <Spinner animation="border" size="sm" className="me-2" />
                Restoring...
              </>
            ) : 'Restore from backup'}
          </Button>
        </div>}

        <div className="settings-control-group">
          <h4 className="settings-subheading mb-2">Reset statistics</h4>
          <p id="settings-reset-statistics-warning" className="small mb-2">
            Reset clears visible reading and listening history and aggregate counts. Your learned
            words, books, and texts stay in your library. Study pass records are kept to prevent
            duplicate credit and are excluded from statistics.
          </p>
          {resetStatsMessage.text && <Alert variant={resetStatsMessage.type} className="mt-2">{resetStatsMessage.text}</Alert>}
          <Button variant="danger" size="sm" onClick={onResetStatistics} disabled={isResettingStats}
            aria-describedby="settings-reset-statistics-warning">
            {isResettingStats ? (
              <>
                <Spinner animation="border" size="sm" className="me-2" />
                Resetting...
              </>
            ) : 'Reset all statistics'}
          </Button>
        </div>
      </div>
    </>
  );
};

export default DataManagementSettings;
