import type { NameType, ValueType } from 'recharts/types/component/DefaultTooltipContent';

export const SRS_RANGE_OPTIONS = [
  { value: '1m', label: 'Last 30 Days' },
  { value: '3m', label: 'Last 3 Months' },
  { value: '1y', label: 'Last Year' },
  { value: 'all', label: 'All Time' },
] as const;

export type SrsRangeValue = (typeof SRS_RANGE_OPTIONS)[number]['value'];

export type RetentionStatus = 'above' | 'near' | 'below' | 'none';

export type SrsHeatmapDayInput = {
  date?: string | null;
  reviewCount?: number;
  durationMs?: number;
};

export type SrsHeatmapDayCell = {
  dateKey: string;
  inRange: boolean;
  isFuture: boolean;
  month: number;
  year: number;
  dayOfMonth: number;
  reviewCount: number;
  durationMs: number;
};

export type SrsHeatmapMonthLabel = {
  label: string;
  weekIdx: number;
};

const MS_PER_DAY = 86_400_000;
const ROLLING_HEATMAP_DAYS = 365;
const MONTH_SHORT = [
  'Jan',
  'Feb',
  'Mar',
  'Apr',
  'May',
  'Jun',
  'Jul',
  'Aug',
  'Sep',
  'Oct',
  'Nov',
  'Dec',
] as const;

/**
 * Formats a review duration in milliseconds as a concise human-readable string
 * (e.g. "0m", "42s", "12m", "1h 25m").
 */
export const formatDurationMs = (ms?: number | null): string => {
  if (ms === null || ms === undefined || !Number.isFinite(ms) || ms <= 0) {
    return '0m';
  }
  const totalSeconds = Math.round(ms / 1000);
  if (totalSeconds <= 0) {
    return '1s';
  }
  const hours = Math.floor(totalSeconds / 3600);
  const minutes = Math.floor((totalSeconds % 3600) / 60);
  const seconds = totalSeconds % 60;

  if (hours > 0) {
    return minutes > 0 ? `${hours}h ${minutes}m` : `${hours}h`;
  }
  if (minutes > 0) {
    return `${minutes}m`;
  }
  return `${seconds}s`;
};

/**
 * Formats average review duration per card in seconds (e.g. "7.4s/card"),
 * or "—" when unavailable.
 */
export const formatSecondsPerCard = (ms?: number | null): string => {
  if (ms === null || ms === undefined || !Number.isFinite(ms) || ms < 0) {
    return '—';
  }
  return `${(ms / 1000).toFixed(1)}s/card`;
};

/**
 * Formats a percentage value with fixed decimal places, or "—" when null/undefined.
 */
export const formatPct = (value?: number | null, digits: number = 1): string => {
  if (value === null || value === undefined || !Number.isFinite(value)) {
    return '—';
  }
  return `${value.toFixed(digits)}%`;
};

/**
 * Compares an observed retention rate against the deck target retention percentage.
 */
export const getRetentionStatus = (
  rate: number | null | undefined,
  targetRetentionPct: number | null | undefined,
  tolerancePct: number = 3
): RetentionStatus => {
  if (
    rate === null ||
    rate === undefined ||
    !Number.isFinite(rate) ||
    targetRetentionPct === null ||
    targetRetentionPct === undefined ||
    !Number.isFinite(targetRetentionPct)
  ) {
    return 'none';
  }
  if (rate >= targetRetentionPct) return 'above';
  if (rate >= targetRetentionPct - tolerancePct) return 'near';
  return 'below';
};

const parseIsoDateUtc = (iso?: string | null): number | null => {
  if (!iso || typeof iso !== 'string') return null;
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(iso.trim());
  if (!match) return null;
  const year = Number(match[1]);
  const month = Number(match[2]) - 1;
  const day = Number(match[3]);
  const utcMs = Date.UTC(year, month, day);
  const check = new Date(utcMs);
  if (
    check.getUTCFullYear() !== year ||
    check.getUTCMonth() !== month ||
    check.getUTCDate() !== day
  ) {
    return null;
  }
  return utcMs;
};

const formatIsoDateUtc = (utcMs: number): string => {
  const d = new Date(utcMs);
  const yyyy = d.getUTCFullYear();
  const mm = String(d.getUTCMonth() + 1).padStart(2, '0');
  const dd = String(d.getUTCDate()).padStart(2, '0');
  return `${yyyy}-${mm}-${dd}`;
};

export type BuildSrsHeatmapWeeksArgs = {
  todayDate?: string | null;
  selectedYear?: number | null;
  days?: SrsHeatmapDayInput[] | null;
  rollingDays?: number;
};

/**
 * Builds Sunday-aligned calendar weeks of ISO "YYYY-MM-DD" cells using UTC integer math.
 * Never calls `new Date()` without arguments so it stays pure during render.
 */
export const buildSrsHeatmapWeeks = ({
  todayDate,
  selectedYear,
  days,
  rollingDays = ROLLING_HEATMAP_DAYS,
}: BuildSrsHeatmapWeeksArgs): SrsHeatmapDayCell[][] => {
  const byDate = new Map<string, { reviewCount: number; durationMs: number }>();
  let latestDayMs: number | null = null;

  for (const entry of days ?? []) {
    if (!entry?.date) continue;
    const parsed = parseIsoDateUtc(entry.date);
    if (parsed === null) continue;
    if (latestDayMs === null || parsed > latestDayMs) {
      latestDayMs = parsed;
    }
    byDate.set(entry.date, {
      reviewCount: entry.reviewCount ?? 0,
      durationMs: entry.durationMs ?? 0,
    });
  }

  const parsedTodayMs = parseIsoDateUtc(todayDate) ?? latestDayMs;

  let rangeStartMs: number;
  let rangeEndMs: number;

  if (selectedYear !== null && selectedYear !== undefined && Number.isFinite(selectedYear)) {
    rangeStartMs = Date.UTC(selectedYear, 0, 1);
    rangeEndMs = Date.UTC(selectedYear, 11, 31);
  } else {
    if (parsedTodayMs === null) {
      return [];
    }
    const span = Math.max(1, Math.floor(rollingDays));
    rangeEndMs = parsedTodayMs;
    rangeStartMs = rangeEndMs - (span - 1) * MS_PER_DAY;
  }

  const startDow = new Date(rangeStartMs).getUTCDay();
  const gridStartMs = rangeStartMs - startDow * MS_PER_DAY;
  const endDow = new Date(rangeEndMs).getUTCDay();
  const gridEndMs = rangeEndMs + (6 - endDow) * MS_PER_DAY;

  const weeks: SrsHeatmapDayCell[][] = [];
  for (let weekStartMs = gridStartMs; weekStartMs <= gridEndMs; weekStartMs += 7 * MS_PER_DAY) {
    const week: SrsHeatmapDayCell[] = [];
    for (let d = 0; d < 7; d += 1) {
      const dayMs = weekStartMs + d * MS_PER_DAY;
      const dateObj = new Date(dayMs);
      const dateKey = formatIsoDateUtc(dayMs);
      const inRange = dayMs >= rangeStartMs && dayMs <= rangeEndMs;
      const isFuture = parsedTodayMs !== null ? dayMs > parsedTodayMs : false;
      const stats = inRange ? byDate.get(dateKey) : undefined;
      week.push({
        dateKey,
        inRange,
        isFuture,
        month: dateObj.getUTCMonth(),
        year: dateObj.getUTCFullYear(),
        dayOfMonth: dateObj.getUTCDate(),
        reviewCount: stats?.reviewCount ?? 0,
        durationMs: stats?.durationMs ?? 0,
      });
    }
    weeks.push(week);
  }

  return weeks;
};

/**
 * Computes month label positions across a heatmap week grid.
 */
export const buildSrsHeatmapMonthLabels = (
  weeks: SrsHeatmapDayCell[][]
): SrsHeatmapMonthLabel[] => {
  const labels: SrsHeatmapMonthLabel[] = [];
  weeks.forEach((week, wi) => {
    if (wi === 0) {
      const pivot = week.find((d) => d.inRange) || week[0];
      if (pivot) {
        labels.push({ label: MONTH_SHORT[pivot.month], weekIdx: 0 });
      }
      return;
    }
    const firstOfMonth = week.find((d) => d.inRange && d.dayOfMonth === 1);
    if (firstOfMonth) {
      labels.push({ label: MONTH_SHORT[firstOfMonth.month], weekIdx: wi });
    }
  });
  return labels;
};

/**
 * Maps a daily review count into a 0..4 heatmap color intensity bucket.
 */
export const bucketHeatmapIntensity = (value: number, max: number): number => {
  if (!value || value <= 0 || max <= 0) return 0;
  const ratio = value / max;
  if (ratio >= 0.75) return 4;
  if (ratio >= 0.5) return 3;
  if (ratio >= 0.25) return 2;
  return 1;
};

/**
 * Recharts 3 tooltip value formatter for numeric SRS chart series.
 */
export const formatSrsTooltipValue = (
  value: ValueType | undefined,
  name: NameType | undefined,
  unit?: string
): [string, string] => {
  const label = name !== undefined && name !== null ? String(name) : '';
  if (value === undefined || value === null) {
    return ['—', label];
  }
  if (Array.isArray(value)) {
    return [value.join(' – '), label];
  }
  const numeric = typeof value === 'number' ? value : Number(value);
  const formatted = Number.isFinite(numeric) ? numeric.toLocaleString() : String(value);
  return [unit ? `${formatted} ${unit}` : formatted, label];
};

/**
 * Creates a typed Recharts 3 Tooltip formatter using a custom numeric formatter.
 */
export const createSrsTooltipFormatter =
  (formatValue: (numeric: number) => string) =>
  (value: ValueType | undefined, name: NameType | undefined): [string, string] => {
    const label = name !== undefined && name !== null ? String(name) : '';
    if (value === undefined || value === null) {
      return ['—', label];
    }
    if (Array.isArray(value)) {
      return [value.join(' – '), label];
    }
    const numeric = typeof value === 'number' ? value : Number(value);
    if (!Number.isFinite(numeric)) {
      return [String(value), label];
    }
    return [formatValue(numeric), label];
  };
