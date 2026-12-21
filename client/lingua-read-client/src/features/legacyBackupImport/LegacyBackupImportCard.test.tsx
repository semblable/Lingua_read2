import React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi, beforeEach } from 'vitest';
import { LegacyBackupImportCard } from './LegacyBackupImportCard';
import * as api from './legacyBackupImportApi';

vi.mock('./legacyBackupImportApi', async () => {
  const actual = await vi.importActual<typeof import('./legacyBackupImportApi')>('./legacyBackupImportApi');
  return {
    ...actual,
    previewLegacyBackup: vi.fn(),
    commitLegacyBackup: vi.fn(),
    getLegacyBackupJob: vi.fn()
  };
});

const samplePreview: api.LegacyBackupPreviewResponse = {
  previewId: '11111111-1111-1111-1111-111111111111',
  sha256: 'ABCDEF',
  expiresAt: new Date(Date.now() + 600_000).toISOString(),
  canImport: true,
  backupLatestMigration: '20260509132042_AddTextWordOccurrenceCount',
  blockers: [],
  warnings: ['3 older SM-2 flashcard(s) will be upgraded to FSRS scheduling during import.'],
  counts: {
    books: 2,
    texts: 5,
    words: 120,
    wordTranslations: 90,
    srsCards: 3,
    srsReviewLogs: 12,
    srsPhrases: 4,
    srsNamedDecks: 0,
    srsSavedSearches: 0,
    srsDeckSettings: 1,
    srsDeckStudyEntries: 0,
    folders: 1,
    tags: 2,
    goals: 1,
    goalPeriods: 0,
    activities: 10,
    lessonStudyEvents: 5,
    bookmarks: 2,
    sentenceProgresses: 2,
    languageStatistics: 1
  },
  mappedLanguages: [
    {
      sourceLanguageId: 1,
      sourceCode: 'es',
      sourceName: 'Spanish',
      targetLanguageId: 2,
      targetCode: 'es',
      targetName: 'Spanish',
      wordCount: 120,
      textCount: 5,
      bookCount: 2
    }
  ],
  missingLanguages: [],
  fixes: {
    duplicateTranslationsFixed: 0,
    collidingTagsMerged: 0,
    blankTagsRemoved: 0,
    legacyTermsRekeyed: 0,
    sm2CardsToUpgrade: 3,
    textsToRelink: 5,
    droppedAudioLessons: 0,
    droppedBookCovers: 0,
    droppedImageBlocks: 0,
    droppedNewsPhotos: 0,
    droppedEncryptedSecrets: false
  }
};

describe('LegacyBackupImportCard', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('previews a backup, commits it, polls to completion, and calls onImported', async () => {
    vi.mocked(api.previewLegacyBackup).mockResolvedValue(samplePreview);
    vi.mocked(api.commitLegacyBackup).mockResolvedValue({
      jobId: '22222222-2222-2222-2222-222222222222',
      status: 'queued',
      stage: 'Queued for import',
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
      error: null,
      summary: null
    });
    vi.mocked(api.getLegacyBackupJob).mockResolvedValue({
      jobId: '22222222-2222-2222-2222-222222222222',
      status: 'completed',
      stage: 'Import completed',
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
      error: null,
      summary: {
        counts: samplePreview.counts,
        fixes: samplePreview.fixes,
        sm2CardsUpgraded: 3,
        textsQueuedForRelink: 5
      }
    });

    const onImported = vi.fn();
    render(<LegacyBackupImportCard onImported={onImported} />);

    const input = screen.getByLabelText(/legacy backup file/i);
    const file = new File(['PGDMP-test'], 'old.backup', { type: 'application/octet-stream' });
    fireEvent.change(input, { target: { files: [file] } });
    fireEvent.click(screen.getByRole('button', { name: /preview backup/i }));

    await screen.findByText(/20260509132042_AddTextWordOccurrenceCount/);
    expect(screen.getByText(/Spanish \(es\) → Spanish/)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /import into this account/i }));

    await waitFor(
      () => {
        expect(screen.getByText(/Backup imported into your account/i)).toBeInTheDocument();
      },
      { timeout: 4000 }
    );
    expect(onImported).toHaveBeenCalledTimes(1);
  });

  it('disables commit button when preview reports blockers', async () => {
    vi.mocked(api.previewLegacyBackup).mockResolvedValue({
      ...samplePreview,
      canImport: false,
      blockers: ['Missing language presets on this server: Japanese (ja).']
    });

    render(<LegacyBackupImportCard />);

    const input = screen.getByLabelText(/legacy backup file/i);
    const file = new File(['PGDMP-test'], 'old.backup', { type: 'application/octet-stream' });
    fireEvent.change(input, { target: { files: [file] } });
    fireEvent.click(screen.getByRole('button', { name: /preview backup/i }));

    await screen.findByText(/Missing language presets on this server/i);
    expect(screen.getByRole('button', { name: /import into this account/i })).toBeDisabled();
  });

  it('clears preview on commit so a failed job does not expose a stale commit button', async () => {
    vi.mocked(api.previewLegacyBackup).mockResolvedValue(samplePreview);
    vi.mocked(api.commitLegacyBackup).mockResolvedValue({
      jobId: '33333333-3333-3333-3333-333333333333',
      status: 'queued',
      stage: 'Queued for import',
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
      error: null,
      summary: null
    });
    vi.mocked(api.getLegacyBackupJob).mockResolvedValue({
      jobId: '33333333-3333-3333-3333-333333333333',
      status: 'failed',
      stage: 'Import failed',
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
      error: 'Simulated import failure.',
      summary: null
    });

    render(<LegacyBackupImportCard />);

    const input = screen.getByLabelText(/legacy backup file/i);
    const file = new File(['PGDMP-test'], 'old.backup', { type: 'application/octet-stream' });
    fireEvent.change(input, { target: { files: [file] } });
    fireEvent.click(screen.getByRole('button', { name: /preview backup/i }));

    await screen.findByRole('button', { name: /import into this account/i });
    fireEvent.click(screen.getByRole('button', { name: /import into this account/i }));

    await waitFor(
      () => {
        expect(screen.getByText(/Simulated import failure/i)).toBeInTheDocument();
      },
      { timeout: 4000 }
    );
    expect(screen.queryByRole('button', { name: /import into this account/i })).not.toBeInTheDocument();
  });

  it('recovers automatically after a transient poll error', async () => {
    vi.mocked(api.previewLegacyBackup).mockResolvedValue(samplePreview);
    vi.mocked(api.commitLegacyBackup).mockResolvedValue({
      jobId: '44444444-4444-4444-4444-444444444444',
      status: 'running',
      stage: 'Importing study data',
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
      error: null,
      summary: null
    });
    vi.mocked(api.getLegacyBackupJob)
      .mockRejectedValueOnce(new Error('Temporary network error'))
      .mockResolvedValueOnce({
        jobId: '44444444-4444-4444-4444-444444444444',
        status: 'completed',
        stage: 'Import completed',
        createdAt: new Date().toISOString(),
        updatedAt: new Date().toISOString(),
        error: null,
        summary: {
          counts: samplePreview.counts,
          fixes: samplePreview.fixes,
          sm2CardsUpgraded: 3,
          textsQueuedForRelink: 5
        }
      });

    render(<LegacyBackupImportCard />);

    const input = screen.getByLabelText(/legacy backup file/i);
    const file = new File(['PGDMP-test'], 'old.backup', { type: 'application/octet-stream' });
    fireEvent.change(input, { target: { files: [file] } });
    fireEvent.click(screen.getByRole('button', { name: /preview backup/i }));

    await screen.findByRole('button', { name: /import into this account/i });
    fireEvent.click(screen.getByRole('button', { name: /import into this account/i }));

    await waitFor(
      () => {
        expect(screen.getByText(/Backup imported into your account/i)).toBeInTheDocument();
      },
      { timeout: 7000 }
    );
    expect(api.getLegacyBackupJob).toHaveBeenCalledTimes(2);
  });

  it('stops polling immediately on 404 job_not_found, surfaces an actionable error, and restores the file input', async () => {
    vi.mocked(api.previewLegacyBackup).mockResolvedValue(samplePreview);
    vi.mocked(api.commitLegacyBackup).mockResolvedValue({
      jobId: '55555555-5555-5555-5555-555555555555',
      status: 'running',
      stage: 'Staging backup',
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
      error: null,
      summary: null
    });
    vi.mocked(api.getLegacyBackupJob).mockRejectedValue(
      new api.LegacyBackupApiError('Import job not found.', 404, 'job_not_found')
    );

    render(<LegacyBackupImportCard />);

    const input = screen.getByLabelText(/legacy backup file/i);
    const file = new File(['PGDMP-test'], 'old.backup', { type: 'application/octet-stream' });
    fireEvent.change(input, { target: { files: [file] } });
    fireEvent.click(screen.getByRole('button', { name: /preview backup/i }));

    await screen.findByRole('button', { name: /import into this account/i });
    fireEvent.click(screen.getByRole('button', { name: /import into this account/i }));

    await waitFor(
      () => {
        expect(screen.getByText(/server restarted or the import status expired/i)).toBeInTheDocument();
      },
      { timeout: 4000 }
    );
    expect(screen.getByLabelText(/legacy backup file/i)).toBeInTheDocument();
    expect(api.getLegacyBackupJob).toHaveBeenCalledTimes(1);
  });

  it('isolates onImported rejections without triggering poll failures or retries', async () => {
    vi.mocked(api.previewLegacyBackup).mockResolvedValue(samplePreview);
    vi.mocked(api.commitLegacyBackup).mockResolvedValue({
      jobId: '66666666-6666-6666-6666-666666666666',
      status: 'queued',
      stage: 'Queued for import',
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
      error: null,
      summary: null
    });
    vi.mocked(api.getLegacyBackupJob).mockResolvedValue({
      jobId: '66666666-6666-6666-6666-666666666666',
      status: 'completed',
      stage: 'Import completed',
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
      error: null,
      summary: {
        counts: samplePreview.counts,
        fixes: samplePreview.fixes,
        sm2CardsUpgraded: 3,
        textsQueuedForRelink: 5
      }
    });

    const onImported = vi.fn().mockRejectedValue(new Error('Refresh failed'));
    render(<LegacyBackupImportCard onImported={onImported} />);

    const input = screen.getByLabelText(/legacy backup file/i);
    const file = new File(['PGDMP-test'], 'old.backup', { type: 'application/octet-stream' });
    fireEvent.change(input, { target: { files: [file] } });
    fireEvent.click(screen.getByRole('button', { name: /preview backup/i }));

    await screen.findByRole('button', { name: /import into this account/i });
    fireEvent.click(screen.getByRole('button', { name: /import into this account/i }));

    await waitFor(
      () => {
        expect(screen.getByText(/Backup imported into your account/i)).toBeInTheDocument();
      },
      { timeout: 4000 }
    );
    expect(onImported).toHaveBeenCalledTimes(1);
    expect(api.getLegacyBackupJob).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('clears a previous failed job banner when selecting a new file', async () => {
    vi.mocked(api.previewLegacyBackup).mockResolvedValue(samplePreview);
    vi.mocked(api.commitLegacyBackup).mockResolvedValue({
      jobId: '77777777-7777-7777-7777-777777777777',
      status: 'queued',
      stage: 'Queued for import',
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
      error: null,
      summary: null
    });
    vi.mocked(api.getLegacyBackupJob).mockResolvedValue({
      jobId: '77777777-7777-7777-7777-777777777777',
      status: 'failed',
      stage: 'Import failed',
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
      error: 'Previous attempt failed.',
      summary: null
    });

    render(<LegacyBackupImportCard />);

    const input = screen.getByLabelText(/legacy backup file/i);
    const file1 = new File(['PGDMP-1'], 'old1.backup', { type: 'application/octet-stream' });
    fireEvent.change(input, { target: { files: [file1] } });
    fireEvent.click(screen.getByRole('button', { name: /preview backup/i }));

    await screen.findByRole('button', { name: /import into this account/i });
    fireEvent.click(screen.getByRole('button', { name: /import into this account/i }));

    await waitFor(
      () => {
        expect(screen.getByText(/Previous attempt failed/i)).toBeInTheDocument();
      },
      { timeout: 4000 }
    );

    const file2 = new File(['PGDMP-2'], 'old2.backup', { type: 'application/octet-stream' });
    fireEvent.change(screen.getByLabelText(/legacy backup file/i), { target: { files: [file2] } });
    expect(screen.queryByText(/Previous attempt failed/i)).not.toBeInTheDocument();
  });
});
