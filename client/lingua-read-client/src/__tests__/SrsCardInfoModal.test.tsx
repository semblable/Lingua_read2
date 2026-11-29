import { cleanup, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import SrsCardInfoModal from '../components/srs/SrsCardInfoModal';
import { ApiError } from '../utils/api/client';
import { getSrsCardInfo, getSrsCardInfoByWord, type SrsCardInfo } from '../utils/api/srs';

vi.mock('../utils/api/srs', () => ({
  getSrsCardInfo: vi.fn(),
  getSrsCardInfoByWord: vi.fn(),
}));

const mockedGetSrsCardInfo = vi.mocked(getSrsCardInfo);
const mockedGetSrsCardInfoByWord = vi.mocked(getSrsCardInfoByWord);

const sampleCardInfo: SrsCardInfo = {
  srsCardReviewId: 101,
  wordId: 55,
  term: 'xylophoneTerm',
  translation: 'secretTranslationValue',
  languageId: 1,
  languageName: 'Spanish',
  wordStatus: 3,
  state: 'review',
  createdAt: '2026-09-01T10:00:00Z',
  firstReviewedAt: '2026-09-02T11:00:00Z',
  lastReviewedAt: '2026-11-27T15:30:00Z',
  nextReviewAt: '2026-12-11T15:30:00Z',
  interval: 14,
  repetitions: 5,
  lapses: 1,
  stability: 18.4,
  difficulty: 4.2,
  retrievability: 0.92,
  isSuspended: false,
  suspendReason: null,
  buriedUntil: null,
  flag: 1,
  tags: 'verb,core',
  phraseCount: 2,
  totalReviewDurationMs: 45_000,
  timedReviewCount: 4,
  avgReviewDurationMs: 7_400,
  totalLogCount: 3,
  history: [
    {
      srsReviewLogId: 303,
      reviewedAt: '2026-11-27T15:30:00Z',
      kind: 3,
      grade: 2,
      oldInterval: 10,
      newInterval: 14,
      oldStability: 13.5,
      wordStatusBefore: 2,
      wordStatusAfter: 3,
      durationMs: null,
    },
    {
      srsReviewLogId: 302,
      reviewedAt: '2026-11-17T09:00:00Z',
      kind: 1,
      grade: 2,
      oldInterval: 4,
      newInterval: 10,
      oldStability: 6.1,
      wordStatusBefore: 2,
      wordStatusAfter: 2,
      durationMs: 6200,
    },
  ],
};

describe('SrsCardInfoModal', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  afterEach(() => {
    cleanup();
  });

  test('hides both term and translation everywhere in the modal DOM when hideAnswer is true', async () => {
    mockedGetSrsCardInfo.mockResolvedValue(sampleCardInfo);

    render(
      <SrsCardInfoModal
        cardId={101}
        hideAnswer={true}
        show={true}
        onHide={vi.fn()}
      />
    );

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Card Info (answer hidden until reveal)')).toBeInTheDocument();
    expect(await within(dialog).findByText('[Hidden until reveal]')).toBeInTheDocument();
    expect(
      within(dialog).getByText('Term and translation are hidden until you reveal the card.')
    ).toBeInTheDocument();

    // Verify FSRS scheduling metadata is still accessible while answer stays hidden
    expect(within(dialog).getByText('18.4 days')).toBeInTheDocument();

    // Ensure neither term nor translation leaks in text, title, aria-label, or any attribute
    const serializedDom = dialog.outerHTML.toLowerCase();
    expect(serializedDom).not.toContain('xylophoneterm');
    expect(serializedDom).not.toContain('secrettranslationvalue');
  });

  test('renders term, translation, FSRS metadata, timing summary, and reverse-chronological history when hideAnswer is false', async () => {
    mockedGetSrsCardInfo.mockResolvedValue(sampleCardInfo);

    render(
      <SrsCardInfoModal
        cardId={101}
        hideAnswer={false}
        show={true}
        onHide={vi.fn()}
      />
    );

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Card Info')).toBeInTheDocument();
    expect(await within(dialog).findByRole('heading', { name: 'xylophoneTerm' })).toBeInTheDocument();
    expect(within(dialog).getByText('secretTranslationValue')).toBeInTheDocument();

    // FSRS metadata
    expect(within(dialog).getByText('14d')).toBeInTheDocument();
    expect(within(dialog).getByText('5')).toBeInTheDocument();
    expect(within(dialog).getByText('18.4 days')).toBeInTheDocument();
    expect(within(dialog).getByText('4.2 / 10')).toBeInTheDocument();
    expect(within(dialog).getByText('92%')).toBeInTheDocument();
    expect(within(dialog).getByText(/verb,core/)).toBeInTheDocument();

    // Timing summary
    expect(within(dialog).getByText('45s')).toBeInTheDocument();
    expect(within(dialog).getByText('4')).toBeInTheDocument();
    expect(within(dialog).getByText('7.4s/card')).toBeInTheDocument();

    // Reverse-chronological history including Reading credit row
    const table = within(dialog).getByRole('table');
    const bodyRows = within(table).getAllByRole('row').slice(1);
    expect(bodyRows).toHaveLength(2);
    expect(within(bodyRows[0]).getByText('Reading credit')).toBeInTheDocument();
    expect(within(bodyRows[0]).getByText('Credit')).toBeInTheDocument();
    expect(within(bodyRows[0]).getByText('10d → 14d')).toBeInTheDocument();
    expect(within(bodyRows[0]).getByText('Learning → Familiar')).toBeInTheDocument();

    expect(within(bodyRows[1]).getByText('Review')).toBeInTheDocument();
    expect(within(bodyRows[1]).getByText('Good')).toBeInTheDocument();
    expect(within(bodyRows[1]).getByText('4d → 10d')).toBeInTheDocument();
    expect(within(bodyRows[1]).getByText('6.2s')).toBeInTheDocument();
  });

  test('handles ApiError 404 from getSrsCardInfoByWord gracefully', async () => {
    mockedGetSrsCardInfoByWord.mockRejectedValue(new ApiError('Not found', 404));

    render(
      <SrsCardInfoModal
        wordId={55}
        show={true}
        onHide={vi.fn()}
      />
    );

    expect(mockedGetSrsCardInfoByWord).toHaveBeenCalledWith(55);
    expect(await screen.findByText('No SRS card for this word yet.')).toBeInTheDocument();
  });

  test('displays "No" when buriedUntil is in the past', async () => {
    const expiredBuriedUntil = new Date(Date.now() - 3_600_000).toISOString();
    mockedGetSrsCardInfo.mockResolvedValue({
      ...sampleCardInfo,
      buriedUntil: expiredBuriedUntil,
    });

    render(
      <SrsCardInfoModal
        cardId={101}
        show={true}
        onHide={vi.fn()}
      />
    );

    const dialog = await screen.findByRole('dialog');
    const buriedLabel = await within(dialog).findByText('Buried until:');
    expect(buriedLabel.closest('div')).toHaveTextContent('Buried until: No');
  });

  test('displays "—" for Total time when timedReviewCount is 0', async () => {
    mockedGetSrsCardInfo.mockResolvedValue({
      ...sampleCardInfo,
      totalReviewDurationMs: 0,
      timedReviewCount: 0,
      avgReviewDurationMs: null,
    });

    render(
      <SrsCardInfoModal
        cardId={101}
        show={true}
        onHide={vi.fn()}
      />
    );

    const dialog = await screen.findByRole('dialog');
    const totalTimeLabel = await within(dialog).findByText('Total time');
    expect(totalTimeLabel.parentElement).toHaveTextContent('—');
    const avgPaceLabel = within(dialog).getByText('Avg pace');
    expect(avgPaceLabel.parentElement).toHaveTextContent('—');
  });

  test('displays real error alert instead of not-found message for non-404 ApiError containing "not found"', async () => {
    mockedGetSrsCardInfoByWord.mockRejectedValue(new ApiError('Settings not found', 500));

    render(
      <SrsCardInfoModal
        wordId={55}
        show={true}
        onHide={vi.fn()}
      />
    );

    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText('Settings not found')).toBeInTheDocument();
    expect(within(dialog).queryByText('No SRS card for this word yet.')).not.toBeInTheDocument();
  });
});
