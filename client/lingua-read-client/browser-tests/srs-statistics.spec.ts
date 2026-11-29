import AxeBuilder from '@axe-core/playwright';
import type { Page } from '@playwright/test';
import { test, expect } from './layout.fixture';
import { expectPageFits, unmaskRootOverflow } from './bounds';

const themes = ['light', 'dark', 'classic-dark', 'high-contrast-light', 'high-contrast-dark'] as const;
const WCAG_TAGS = ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'];

const SIMULATION_RESPONSE = {
  averageDailyReviews: 29.4,
  minutesPerDayEstimate: 3.8,
  peakDailyReviews: 44,
  endMemorizedCards: 368.5,
  wasSampled: false,
  usedEmpiricalGrades: true,
  dailyProjection: [
    { dayIndex: 0, date: '2026-11-12', reviews: 28, newCards: 10, memorizedCards: 318.2 },
    { dayIndex: 1, date: '2026-11-13', reviews: 31, newCards: 10, memorizedCards: 325.9 },
    { dayIndex: 2, date: '2026-11-14', reviews: 29, newCards: 10, memorizedCards: 334.4 },
    { dayIndex: 3, date: '2026-11-15', reviews: 34, newCards: 10, memorizedCards: 342.1 },
  ],
  tradeoffCurve: [
    { desiredRetention: 0.75, avgDailyReviews: 14.2, endMemorizedCards: 312.0, minutesPerDayEstimate: 1.8 },
    { desiredRetention: 0.8, avgDailyReviews: 18.6, endMemorizedCards: 332.4, minutesPerDayEstimate: 2.4 },
    { desiredRetention: 0.85, avgDailyReviews: 23.1, endMemorizedCards: 350.8, minutesPerDayEstimate: 3.0 },
    { desiredRetention: 0.9, avgDailyReviews: 29.4, endMemorizedCards: 368.5, minutesPerDayEstimate: 3.8 },
    { desiredRetention: 0.95, avgDailyReviews: 46.8, endMemorizedCards: 389.2, minutesPerDayEstimate: 6.0 },
  ],
};

const CARD_INFO_RESPONSE = {
  srsCardReviewId: 501,
  wordId: 901,
  term: 'époustouflant',
  translation: 'breathtaking',
  languageId: 21,
  languageName: 'Français',
  wordStatus: 2,
  state: 'review',
  createdAt: '2026-08-10T09:00:00Z',
  firstReviewedAt: '2026-08-11T10:15:00Z',
  lastReviewedAt: '2026-11-11T18:30:00Z',
  nextReviewAt: '2026-11-15T18:30:00Z',
  interval: 4,
  repetitions: 14,
  lapses: 11,
  stability: 6.8,
  difficulty: 8.9,
  retrievability: 0.84,
  isSuspended: false,
  suspendReason: null,
  buriedUntil: null,
  flag: 1,
  tags: 'leech,literary',
  phraseCount: 2,
  totalReviewDurationMs: 112_000,
  timedReviewCount: 14,
  avgReviewDurationMs: 8_000,
  totalLogCount: 2,
  history: [
    {
      srsReviewLogId: 702,
      reviewedAt: '2026-11-11T18:30:00Z',
      kind: 1,
      grade: 2,
      oldInterval: 2,
      newInterval: 4,
      oldStability: 4.3,
      wordStatusBefore: 2,
      wordStatusAfter: 2,
      durationMs: 7_800,
    },
    {
      srsReviewLogId: 701,
      reviewedAt: '2026-11-09T14:10:00Z',
      kind: 2,
      grade: 0,
      oldInterval: 6,
      newInterval: 2,
      oldStability: 9.1,
      wordStatusBefore: 3,
      wordStatusAfter: 2,
      durationMs: 9_400,
    },
  ],
};

async function mockSrsInteractiveRoutes(page: Page) {
  await page.route('**/api/srs/stats/simulate*', async route => {
    await route.fulfill({ json: SIMULATION_RESPONSE });
  });
  await page.route('**/api/srs/cards/*/info*', async route => {
    await route.fulfill({ json: CARD_INFO_RESPONSE });
  });
}

function formatViolations(scan: Awaited<ReturnType<AxeBuilder['analyze']>>) {
  return scan.violations.map(({ id, nodes }) => ({
    id,
    nodes: nodes.map(node => ({ target: node.target, failure: node.failureSummary })),
  }));
}

for (const theme of themes) {
  test(`${theme}: SRS statistics fit viewport and pass WCAG accessibility checks`, async ({ page, openLayout }) => {
    test.setTimeout(60_000);
    await mockSrsInteractiveRoutes(page);
    await openLayout('srs-statistics');
    await page.evaluate(value => { document.body.className = `${value}-theme`; }, theme);
    await expect(page.locator('main')).toBeVisible();

    const chartContainers = await page.locator('main .recharts-responsive-container').count();
    expect(chartContainers).toBeGreaterThan(0);
    await expect.poll(() => page.locator('main .recharts-surface').count()).toBeGreaterThanOrEqual(chartContainers);
    await expect(page.locator('main .recharts-surface').first()).toBeVisible();

    await unmaskRootOverflow(page);
    await expectPageFits(page);

    const mainScan = await new AxeBuilder({ page })
      .include('main')
      .withTags(WCAG_TAGS)
      .analyze();
    expect(formatViolations(mainScan)).toEqual([]);

    // Expand simulator, run projection + tradeoff curve, and scan expanded simulator
    await page.getByRole('button', { name: 'Open Simulator' }).click();
    await page.getByRole('button', { name: 'Compare Retention Targets (75%–95%)' }).click();
    const simulatorPanel = page.locator('#srs-fsrs-simulator-collapse');
    await expect(simulatorPanel.getByText(/Avg 29\.4\/day/)).toBeVisible();
    await expect.poll(() => simulatorPanel.locator('.recharts-surface').count()).toBeGreaterThanOrEqual(2);
    await expectPageFits(page);

    const simulatorScan = await new AxeBuilder({ page })
      .include('#srs-fsrs-simulator-collapse')
      .withTags(WCAG_TAGS)
      .analyze();
    expect(formatViolations(simulatorScan)).toEqual([]);

    // Open SrsCardInfoModal from a leech card and scan the dialog + 7-column table
    await page.getByRole('button', { name: /époustouflant/i }).click();
    const dialog = page.getByRole('dialog');
    await expect(dialog).toBeVisible();
    await expect(dialog.locator('table.srs-card-info-table')).toBeVisible();

    const modalBounds = await page.evaluate(() => {
      const rect = document.querySelector('[role="dialog"] .modal-content')?.getBoundingClientRect();
      return {
        viewport: document.documentElement.clientWidth,
        docWidth: Math.max(document.documentElement.scrollWidth, document.body.scrollWidth),
        left: rect?.left ?? -1,
        right: rect?.right ?? Infinity,
      };
    });
    expect(modalBounds.docWidth).toBeLessThanOrEqual(modalBounds.viewport + 1);
    expect(modalBounds.left).toBeGreaterThanOrEqual(-1);
    expect(modalBounds.right).toBeLessThanOrEqual(modalBounds.viewport + 1);
    if (modalBounds.viewport >= 768) {
      await expectPageFits(page);
    }

    const modalScan = await new AxeBuilder({ page })
      .include('[role="dialog"]')
      .withTags(WCAG_TAGS)
      .analyze();
    expect(formatViolations(modalScan)).toEqual([]);

    await dialog.getByRole('button', { name: 'Close' }).click();
    await expect(page.locator('[role="dialog"].show')).toHaveCount(0);
  });
}

test('SRS heatmap date inspector and chart data tables work accessibly', async ({ page, openLayout }) => {
  await openLayout('srs-statistics');
  await expect(page.locator('main')).toBeVisible();

  const inspector = page.getByLabel(/inspect/i);
  await inspector.fill('2026-11-11');
  await expect(page.getByRole('status')).toContainText('2026-11-11');
  await expect(page.getByRole('status')).toContainText('38 reviews');

  await page.getByText('View data table: Daily SRS review activity').click();
  await expect(page.getByRole('table', { name: 'Daily SRS review activity' })).toBeVisible();

  await page.getByText('View data table: Future due cards forecast').click();
  await expect(page.getByRole('table', { name: 'Future due cards forecast' })).toBeVisible();
});

test('SRS tablist keyboard navigation, Time mode, Simulator IDs, and Card Info modal work interactively', async ({ page, openLayout }) => {
  await mockSrsInteractiveRoutes(page);
  await openLayout('srs-statistics');
  await expect(page.locator('main')).toBeVisible();

  // Tablist keyboard navigation
  const readingTab = page.locator('#stats-tab-reading');
  const srsTab = page.locator('#stats-tab-srs');
  await expect(srsTab).toHaveAttribute('aria-selected', 'true');
  await expect(srsTab).toHaveAttribute('tabindex', '0');
  await expect(readingTab).toHaveAttribute('aria-selected', 'false');
  await expect(readingTab).toHaveAttribute('tabindex', '-1');

  await srsTab.focus();
  await page.keyboard.press('ArrowLeft');
  await expect(readingTab).toBeFocused();
  await expect(readingTab).toHaveAttribute('aria-selected', 'true');
  await expect(page.locator('#stats-tabpanel-reading')).toBeVisible();

  await page.keyboard.press('ArrowRight');
  await expect(srsTab).toBeFocused();
  await expect(srsTab).toHaveAttribute('aria-selected', 'true');
  await expect(page.locator('#stats-tabpanel-srs')).toBeVisible();

  // Reviews History Time mode
  const timeBtn = page.getByRole('button', { name: 'Time', exact: true });
  await timeBtn.click();
  await expect(timeBtn).toHaveAttribute('aria-pressed', 'true');
  await expect(page.getByRole('checkbox', { name: 'Cumulative' })).toBeDisabled();
  await expect(page.getByRole('checkbox', { name: 'Reading credits' })).toBeDisabled();

  // Expanded simulator: verify distinct IDs and simulated projection + tradeoff curve
  await page.getByRole('button', { name: 'Open Simulator' }).click();
  const simulatorPanel = page.locator('#srs-fsrs-simulator-collapse');
  const duplicateIds = await simulatorPanel.evaluate(panel => {
    const ids = Array.from(panel.querySelectorAll('[id]')).map(el => el.id).filter(Boolean);
    const seen = new Set<string>();
    const dupes: string[] = [];
    for (const id of ids) {
      if (seen.has(id)) dupes.push(id);
      seen.add(id);
    }
    return dupes;
  });
  expect(duplicateIds).toEqual([]);

  await page.getByRole('button', { name: 'Compare Retention Targets (75%–95%)' }).click();
  await expect(simulatorPanel.getByText(/Avg 29\.4\/day/)).toBeVisible();
  await expect(simulatorPanel.getByText('(~3.8 min/day)')).toBeVisible();
  await expect(simulatorPanel.getByText('View data table: Simulated daily SRS workload')).toBeVisible();
  await expect(simulatorPanel.getByText('View data table: Retention vs workload tradeoff')).toBeVisible();

  // Card Info modal 7-column review history table
  await page.getByRole('button', { name: /époustouflant/i }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog).toBeVisible();
  const headers = dialog.locator('table.srs-card-info-table thead th');
  await expect(headers).toHaveText(['Date', 'Type', 'Grade', 'Interval', 'Stability', 'Status', 'Duration']);
  await expect(dialog.locator('table.srs-card-info-table tbody tr')).toHaveCount(2);
  await dialog.getByRole('button', { name: 'Close' }).click();
  await expect(page.locator('[role="dialog"].show')).toHaveCount(0);
});
