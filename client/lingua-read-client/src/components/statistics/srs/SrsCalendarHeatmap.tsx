import { useId, useMemo, useState } from 'react';
import { Card, Form } from 'react-bootstrap';
import type { SrsDetailedStats } from '../../../utils/api/srs';
import {
  bucketHeatmapIntensity,
  buildSrsHeatmapMonthLabels,
  buildSrsHeatmapWeeks,
  formatDurationMs,
  formatPct,
} from '../../../utils/srsStatistics';
import { EmptyChart } from '../ChartCard';
import ChartDataTable from '../ChartDataTable';

export interface SrsCalendarHeatmapProps {
  heatmap: SrsDetailedStats['calendarHeatmap'];
  todayDate: string;
  selectedYear: number | null;
  onYearChange: (year: number | null) => void;
}

const CELL_SIZE = 14;
const CELL_GAP = 3;
const CELL_STEP = CELL_SIZE + CELL_GAP;

const DAY_ROWS = [
  { dow: 0, label: '' },
  { dow: 1, label: 'Mon' },
  { dow: 2, label: '' },
  { dow: 3, label: 'Wed' },
  { dow: 4, label: '' },
  { dow: 5, label: 'Fri' },
  { dow: 6, label: '' },
] as const;

export function SrsCalendarHeatmap({
  heatmap,
  todayDate,
  selectedYear,
  onYearChange,
}: SrsCalendarHeatmapProps) {
  const [selectedDate, setSelectedDate] = useState<string>(todayDate);
  const dateInputId = useId();

  const weeks = useMemo(
    () =>
      buildSrsHeatmapWeeks({
        todayDate,
        selectedYear,
        days: heatmap?.days,
      }),
    [todayDate, selectedYear, heatmap]
  );

  const activeDays = useMemo(
    () => weeks.flat().filter((day) => day.inRange && !day.isFuture),
    [weeks]
  );

  const monthLabels = useMemo(() => buildSrsHeatmapMonthLabels(weeks), [weeks]);

  const maxReviews = useMemo(() => {
    let max = 0;
    for (const day of activeDays) {
      if (day.reviewCount > max) max = day.reviewCount;
    }
    return max;
  }, [activeDays]);

  const dayLookup = useMemo(() => {
    const map = new Map<string, { reviewCount: number; durationMs: number }>();
    for (const day of activeDays) {
      map.set(day.dateKey, { reviewCount: day.reviewCount, durationMs: day.durationMs });
    }
    return map;
  }, [activeDays]);

  const fallbackDate = activeDays.some((day) => day.dateKey === todayDate)
    ? todayDate
    : activeDays[activeDays.length - 1]?.dateKey ?? '';

  const inspectedDate = activeDays.some((day) => day.dateKey === selectedDate)
    ? selectedDate
    : fallbackDate;

  const inspectedStats = inspectedDate ? dayLookup.get(inspectedDate) : undefined;
  const inspectedCount = inspectedStats?.reviewCount ?? 0;
  const inspectedDurationMs = inspectedStats?.durationMs ?? 0;

  const availableYears = heatmap?.availableYears ?? [];
  const currentStreak = heatmap?.currentStreak ?? 0;
  const longestStreak = heatmap?.longestStreak ?? 0;
  const dailyAverage = heatmap?.dailyAverage ?? 0;

  const tableRows = useMemo(
    () =>
      activeDays.map((day) => ({
        date: day.dateKey,
        reviews: day.reviewCount,
        duration: day.durationMs > 0 ? formatDurationMs(day.durationMs) : null,
      })),
    [activeDays]
  );

  return (
    <Card className="stats-card shadow-sm" role="region" aria-label="SRS review calendar heatmap">
      <Card.Body>
        <div className="d-flex justify-content-between align-items-start flex-wrap gap-2 mb-3">
          <Card.Title className="stats-eyebrow mb-0">Review Calendar</Card.Title>
          <Form.Select
            size="sm"
            aria-label="Select heatmap year"
            className="stats-filter-select"
            value={selectedYear !== null && selectedYear !== undefined ? String(selectedYear) : ''}
            onChange={(event) => {
              const raw = event.target.value;
              onYearChange(raw === '' ? null : Number(raw));
            }}
          >
            <option value="">Past 12 months</option>
            {availableYears.map((year) => (
              <option key={year} value={String(year)}>
                {year}
              </option>
            ))}
          </Form.Select>
        </div>

        <div className="srs-heatmap-summary mb-3">
          <div className="p-2 rounded border">
            <div className="stats-eyebrow">Current Streak</div>
            <div className="fs-5 fw-bold">{currentStreak.toLocaleString()}d</div>
          </div>
          <div className="p-2 rounded border">
            <div className="stats-eyebrow">Longest Streak</div>
            <div className="fs-5 fw-bold">{longestStreak.toLocaleString()}d</div>
          </div>
          <div className="p-2 rounded border">
            <div className="stats-eyebrow">Daily Avg</div>
            <div className="fs-5 fw-bold">{dailyAverage.toFixed(1)}</div>
          </div>
          <div className="p-2 rounded border">
            <div className="stats-eyebrow">Days Learned</div>
            <div className="fs-5 fw-bold">{formatPct(heatmap?.percentDaysLearned)}</div>
          </div>
        </div>

        {weeks.length > 0 && activeDays.length > 0 ? (
          <>
            <div className="stats-heatmap-outer" aria-hidden="true">
              <div className="stats-heatmap-day-labels" aria-hidden="true">
                <div className="stats-heatmap-month-spacer" />
                {DAY_ROWS.map(({ dow, label }) => (
                  <div key={dow} className="stats-heatmap-day-label">
                    {label}
                  </div>
                ))}
              </div>

              <div className="stats-heatmap-right">
                <div className="stats-heatmap-month-row" aria-hidden="true">
                  {monthLabels.map(({ label, weekIdx }) => (
                    <span
                      key={`${label}-${weekIdx}`}
                      className="stats-heatmap-month-label"
                      style={{ left: weekIdx * CELL_STEP }}
                    >
                      {label}
                    </span>
                  ))}
                </div>

                <div className="stats-heatmap-weeks">
                  {weeks.map((week, weekIndex) => (
                    <div key={weekIndex} className="stats-heatmap-week">
                      {week.map((day) => {
                        const isActiveDay = day.inRange && !day.isFuture;
                        const level = isActiveDay
                          ? bucketHeatmapIntensity(day.reviewCount, maxReviews)
                          : 'empty';
                        let cellTitle: string | undefined;
                        if (day.inRange) {
                          if (day.isFuture) {
                            cellTitle = `${day.dateKey}: upcoming`;
                          } else if (day.reviewCount > 0) {
                            cellTitle =
                              day.durationMs > 0
                                ? `${day.dateKey}: ${day.reviewCount.toLocaleString()} reviews (${formatDurationMs(
                                    day.durationMs
                                  )})`
                                : `${day.dateKey}: ${day.reviewCount.toLocaleString()} reviews`;
                          } else {
                            cellTitle = `${day.dateKey}: no reviews`;
                          }
                        }
                        return (
                          <div
                            key={day.dateKey}
                            className={`stats-heatmap-cell stats-heatmap-level-${level}`}
                            title={cellTitle}
                          />
                        );
                      })}
                    </div>
                  ))}
                </div>
              </div>
            </div>

            <div
              className="d-flex align-items-center gap-2 mt-3 small text-muted"
              aria-hidden="true"
            >
              <span>Less</span>
              <div className="stats-heatmap-cell stats-heatmap-level-0" />
              <div className="stats-heatmap-cell stats-heatmap-level-1" />
              <div className="stats-heatmap-cell stats-heatmap-level-2" />
              <div className="stats-heatmap-cell stats-heatmap-level-3" />
              <div className="stats-heatmap-cell stats-heatmap-level-4" />
              <span>More</span>
            </div>

            <div className="stats-heatmap-inspector mt-3">
              <label htmlFor={dateInputId}>Inspect daily SRS review activity</label>
              <input
                id={dateInputId}
                type="date"
                className="form-control"
                value={inspectedDate}
                min={activeDays[0].dateKey}
                max={
                  selectedYear !== null &&
                  selectedYear !== undefined &&
                  todayDate &&
                  todayDate.startsWith(`${selectedYear}-`) &&
                  todayDate < activeDays[activeDays.length - 1].dateKey
                    ? todayDate
                    : activeDays[activeDays.length - 1].dateKey
                }
                onChange={(event) => {
                  if (activeDays.some((day) => day.dateKey === event.target.value)) {
                    setSelectedDate(event.target.value);
                  }
                }}
              />
              <output htmlFor={dateInputId}>
                {inspectedDate}:{' '}
                {inspectedCount > 0
                  ? inspectedDurationMs > 0
                    ? `${inspectedCount.toLocaleString()} reviews (${formatDurationMs(
                        inspectedDurationMs
                      )})`
                    : `${inspectedCount.toLocaleString()} reviews`
                  : 'no reviews'}
              </output>
            </div>

            <ChartDataTable
              caption="Daily SRS review activity"
              rows={tableRows}
              columns={[
                { key: 'date', label: 'Date' },
                { key: 'reviews', label: 'Reviews' },
                { key: 'duration', label: 'Duration' },
              ]}
            />
          </>
        ) : (
          <EmptyChart>No calendar heatmap data available.</EmptyChart>
        )}
      </Card.Body>
    </Card>
  );
}

export default SrsCalendarHeatmap;
