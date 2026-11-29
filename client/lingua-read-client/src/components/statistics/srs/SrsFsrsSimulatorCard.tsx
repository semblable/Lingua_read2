import React, { useEffect, useMemo, useRef, useState } from 'react';
import { Alert, Badge, Button, Card, Col, Collapse, Form, Row, Spinner } from 'react-bootstrap';
import { Link } from 'react-router-dom';
import {
  Bar,
  CartesianGrid,
  ComposedChart,
  Legend,
  Line,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import type { NameType, ValueType } from 'recharts/types/component/DefaultTooltipContent';
import { ApiError } from '../../../utils/api/client';
import {
  simulateSrsWorkload,
  type SrsSimulationRequest,
  type SrsSimulationResult,
} from '../../../utils/api/srs';
import { createSrsTooltipFormatter, formatSrsTooltipValue } from '../../../utils/srsStatistics';
import { useReducedMotion } from '../../../hooks/useReducedMotion';
import { ChartCard, EmptyChart } from '../ChartCard';
import ChartDataTable from '../ChartDataTable';

interface SrsFsrsSimulatorCardProps {
  languageId: number | string;
  defaultRetention?: number;
  avgReviewDurationMs?: number | null;
}

type SimProjectionRow = {
  dayLabel: string;
  date: string;
  reviews: number;
  newCards: number;
  memorizedCards: number;
};

type SimTradeoffRow = {
  retentionLabel: string;
  desiredRetentionPct: number;
  avgDailyReviews: number;
  endMemorizedCards: number;
  minutesPerDayEstimate: number | null;
};

const clampNumber = (value: number, min: number, max: number): number =>
  Math.min(max, Math.max(min, value));

const resolveIntDraft = (draft: string, fallback: number, min: number, max: number): number => {
  const trimmed = draft.trim();
  if (trimmed === '') return clampNumber(Math.round(fallback), min, max);
  const parsed = Number(trimmed);
  if (!Number.isFinite(parsed)) return clampNumber(Math.round(fallback), min, max);
  return clampNumber(Math.round(parsed), min, max);
};

const resolveFloatDraft = (
  draft: string,
  fallback: number,
  min: number,
  max: number,
  decimals: number
): number => {
  const trimmed = draft.trim();
  if (trimmed === '') return Number(clampNumber(fallback, min, max).toFixed(decimals));
  const parsed = Number(trimmed);
  if (!Number.isFinite(parsed)) return Number(clampNumber(fallback, min, max).toFixed(decimals));
  return Number(clampNumber(parsed, min, max).toFixed(decimals));
};

const parseLanguageId = (languageId: number | string): number | null => {
  if (typeof languageId === 'number') {
    return Number.isFinite(languageId) && languageId > 0 ? languageId : null;
  }
  const trimmed = String(languageId).trim();
  if (!/^\d+$/.test(trimmed)) return null;
  const parsed = Number(trimmed);
  return Number.isFinite(parsed) && parsed > 0 ? parsed : null;
};

const formatProjectionTooltip = (
  value: ValueType | undefined,
  name: NameType | undefined
): [string, string] => {
  const label = String(name ?? '');
  if (label.includes('Memorized') || label.includes('New cards')) {
    return formatSrsTooltipValue(value, name, 'cards');
  }
  return formatSrsTooltipValue(value, name, 'reviews');
};

const formatTradeoffTooltip = (
  value: ValueType | undefined,
  name: NameType | undefined
): [string, string] => {
  const label = String(name ?? '');
  if (label.includes('Memorized')) {
    return formatSrsTooltipValue(value, name, 'cards');
  }
  if (label.includes('Minutes')) {
    return createSrsTooltipFormatter((v) => `${v.toFixed(1)} min/day`)(value, name);
  }
  return createSrsTooltipFormatter((v) => `${v.toFixed(1)}/day`)(value, name);
};

/**
 * Collapsible on-demand FSRS workload and retention-target tradeoff simulator.
 * Never runs automatically on mount or input changes.
 */
export const SrsFsrsSimulatorCard = ({
  languageId,
  defaultRetention = 0.9,
  avgReviewDurationMs = null,
}: SrsFsrsSimulatorCardProps) => {
  const reducedMotion = useReducedMotion();

  const initialRetention = Number(clampNumber(defaultRetention, 0.7, 0.97).toFixed(2));
  const [expanded, setExpanded] = useState(false);
  const [days, setDays] = useState<number>(90);
  const [daysDraft, setDaysDraft] = useState<string>('90');
  const [desiredRetention, setDesiredRetention] = useState<number>(initialRetention);
  const [retentionDraft, setRetentionDraft] = useState<string>(initialRetention.toFixed(2));
  const [newCardsPerDay, setNewCardsPerDay] = useState<number>(20);
  const [newCardsDraft, setNewCardsDraft] = useState<string>('20');
  const [maxReviewsPerDay, setMaxReviewsPerDay] = useState<number>(200);
  const [maxReviewsDraft, setMaxReviewsDraft] = useState<string>('200');
  const [unlimitedNewCards, setUnlimitedNewCards] = useState<boolean>(true);

  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<SrsSimulationResult | null>(null);
  const requestIdRef = useRef(0);

  useEffect(() => {
    return () => {
      requestIdRef.current += 1;
    };
  }, []);

  const handleRunSimulation = async (includeTradeoffCurve: boolean) => {
    const resolvedDays = resolveIntDraft(daysDraft, days, 1, 365);
    const resolvedRetention = resolveFloatDraft(retentionDraft, desiredRetention, 0.7, 0.97, 2);
    const resolvedNewCards = resolveIntDraft(newCardsDraft, newCardsPerDay, 0, 500);
    const resolvedMaxReviews = resolveIntDraft(maxReviewsDraft, maxReviewsPerDay, 1, 2000);

    setDays(resolvedDays);
    setDaysDraft(String(resolvedDays));
    setDesiredRetention(resolvedRetention);
    setRetentionDraft(resolvedRetention.toFixed(2));
    setNewCardsPerDay(resolvedNewCards);
    setNewCardsDraft(String(resolvedNewCards));
    setMaxReviewsPerDay(resolvedMaxReviews);
    setMaxReviewsDraft(String(resolvedMaxReviews));

    const requestId = requestIdRef.current + 1;
    requestIdRef.current = requestId;
    setLoading(true);
    setError(null);

    const payload: SrsSimulationRequest = {
      languageId: parseLanguageId(languageId),
      days: resolvedDays,
      desiredRetention: resolvedRetention,
      newCardsPerDay: resolvedNewCards,
      maxReviewsPerDay: resolvedMaxReviews,
      unlimitedNewCards,
      includeTradeoffCurve,
    };

    try {
      const response = await simulateSrsWorkload(payload);
      if (requestIdRef.current !== requestId) return;
      setResult(response);
    } catch (err) {
      if (requestIdRef.current !== requestId) return;
      if (err instanceof ApiError && err.status === 503) {
        setError('Simulation server is currently busy. Please wait a moment and try again.');
      } else {
        setError(err instanceof Error ? err.message : 'Failed to run simulation.');
      }
    } finally {
      if (requestIdRef.current === requestId) {
        setLoading(false);
      }
    }
  };

  const projectionRows = useMemo<SimProjectionRow[]>(
    () =>
      (result?.dailyProjection ?? []).map((day, idx) => ({
        dayLabel: day.date || `Day ${(day.dayIndex ?? idx) + 1}`,
        date: day.date ?? '',
        reviews: day.reviews ?? 0,
        newCards: day.newCards ?? 0,
        memorizedCards: Number((day.memorizedCards ?? 0).toFixed(1)),
      })),
    [result?.dailyProjection]
  );

  const tradeoffRows = useMemo<SimTradeoffRow[]>(
    () =>
      (result?.tradeoffCurve ?? []).map((point) => {
        const pct = Math.round((point.desiredRetention ?? 0) * 100);
        return {
          retentionLabel: `${pct}%`,
          desiredRetentionPct: pct,
          avgDailyReviews: Number((point.avgDailyReviews ?? 0).toFixed(1)),
          endMemorizedCards: Number((point.endMemorizedCards ?? 0).toFixed(1)),
          minutesPerDayEstimate:
            point.minutesPerDayEstimate !== null && point.minutesPerDayEstimate !== undefined
              ? Number(point.minutesPerDayEstimate.toFixed(1))
              : null,
        };
      }),
    [result?.tradeoffCurve]
  );

  const hasMinutesEstimate = useMemo(
    () => tradeoffRows.some((row) => row.minutesPerDayEstimate !== null),
    [tradeoffRows]
  );

  const projectionTableRows = useMemo(
    () =>
      projectionRows.map((row) => ({
        dayLabel: row.dayLabel,
        reviews: row.reviews,
        newCards: row.newCards,
        memorizedCards: row.memorizedCards,
      })),
    [projectionRows]
  );

  const tradeoffTableRows = useMemo(
    () =>
      tradeoffRows.map((row) => ({
        retentionLabel: row.retentionLabel,
        avgDailyReviews: row.avgDailyReviews,
        endMemorizedCards: row.endMemorizedCards,
        minutesPerDayEstimate: row.minutesPerDayEstimate,
      })),
    [tradeoffRows]
  );

  const estimatedMinutesPerDay =
    result &&
    avgReviewDurationMs !== null &&
    avgReviewDurationMs !== undefined &&
    Number.isFinite(avgReviewDurationMs) &&
    avgReviewDurationMs > 0
      ? ((result.averageDailyReviews ?? 0) * avgReviewDurationMs) / 60_000
      : null;

  return (
    <Card className="stats-card srs-simulator-card shadow-sm">
      <Card.Body>
        <div className="d-flex justify-content-between align-items-center flex-wrap gap-2">
          <div>
            <Card.Title className="stats-eyebrow mb-1">FSRS Workload Simulator</Card.Title>
            <div className="small text-muted">
              Simulation preview — does not change your deck or settings
            </div>
          </div>
          <Button
            variant="outline-primary"
            size="sm"
            aria-expanded={expanded}
            aria-controls="srs-fsrs-simulator-collapse"
            onClick={() => setExpanded((prev) => !prev)}
          >
            {expanded ? 'Hide Simulator' : 'Open Simulator'}
          </Button>
        </div>

        <Collapse in={expanded}>
          <div id="srs-fsrs-simulator-collapse" className="pt-3">
            <Row className="g-3 mb-3">
              <Col sm={6} md={3}>
                <Form.Group>
                  <Form.Label htmlFor="srs-sim-days" className="small fw-semibold">
                    Days ({days})
                  </Form.Label>
                  <Form.Range
                    id="srs-sim-days-range"
                    aria-label="Days slider"
                    min={1}
                    max={365}
                    step={1}
                    value={days}
                    onChange={(e) => {
                      const val = clampNumber(Math.round(Number(e.target.value)), 1, 365);
                      setDays(val);
                      setDaysDraft(String(val));
                    }}
                  />
                  <Form.Control
                    id="srs-sim-days"
                    type="number"
                    size="sm"
                    min={1}
                    max={365}
                    value={daysDraft}
                    onChange={(e) => {
                      const raw = e.target.value;
                      setDaysDraft(raw);
                      if (raw.trim() !== '') {
                        const val = Number(raw);
                        if (Number.isFinite(val) && val >= 1 && val <= 365) {
                          setDays(Math.round(val));
                        }
                      }
                    }}
                    onBlur={() => {
                      const resolved = resolveIntDraft(daysDraft, days, 1, 365);
                      setDays(resolved);
                      setDaysDraft(String(resolved));
                    }}
                  />
                </Form.Group>
              </Col>

              <Col sm={6} md={3}>
                <Form.Group>
                  <Form.Label htmlFor="srs-sim-retention" className="small fw-semibold">
                    Desired Retention ({Math.round(desiredRetention * 100)}%)
                  </Form.Label>
                  <Form.Range
                    id="srs-sim-retention-range"
                    aria-label="Desired retention slider"
                    min={0.7}
                    max={0.97}
                    step={0.01}
                    value={desiredRetention}
                    onChange={(e) => {
                      const val = Number(clampNumber(Number(e.target.value), 0.7, 0.97).toFixed(2));
                      setDesiredRetention(val);
                      setRetentionDraft(val.toFixed(2));
                    }}
                  />
                  <Form.Control
                    id="srs-sim-retention"
                    type="number"
                    size="sm"
                    min={0.7}
                    max={0.97}
                    step={0.01}
                    value={retentionDraft}
                    onChange={(e) => {
                      const raw = e.target.value;
                      setRetentionDraft(raw);
                      if (raw.trim() !== '') {
                        const val = Number(raw);
                        if (Number.isFinite(val) && val >= 0.7 && val <= 0.97) {
                          setDesiredRetention(Number(val.toFixed(2)));
                        }
                      }
                    }}
                    onBlur={() => {
                      const resolved = resolveFloatDraft(retentionDraft, desiredRetention, 0.7, 0.97, 2);
                      setDesiredRetention(resolved);
                      setRetentionDraft(resolved.toFixed(2));
                    }}
                  />
                </Form.Group>
              </Col>

              <Col sm={6} md={3}>
                <Form.Group controlId="srs-sim-new-per-day">
                  <Form.Label className="small fw-semibold">New Cards / Day</Form.Label>
                  <Form.Control
                    type="number"
                    size="sm"
                    min={0}
                    max={500}
                    value={newCardsDraft}
                    onChange={(e) => {
                      const raw = e.target.value;
                      setNewCardsDraft(raw);
                      if (raw.trim() !== '') {
                        const val = Number(raw);
                        if (Number.isFinite(val) && val >= 0 && val <= 500) {
                          setNewCardsPerDay(Math.round(val));
                        }
                      }
                    }}
                    onBlur={() => {
                      const resolved = resolveIntDraft(newCardsDraft, newCardsPerDay, 0, 500);
                      setNewCardsPerDay(resolved);
                      setNewCardsDraft(String(resolved));
                    }}
                  />
                </Form.Group>
              </Col>

              <Col sm={6} md={3}>
                <Form.Group controlId="srs-sim-max-reviews">
                  <Form.Label className="small fw-semibold">Max Reviews / Day</Form.Label>
                  <Form.Control
                    type="number"
                    size="sm"
                    min={1}
                    max={2000}
                    value={maxReviewsDraft}
                    onChange={(e) => {
                      const raw = e.target.value;
                      setMaxReviewsDraft(raw);
                      if (raw.trim() !== '') {
                        const val = Number(raw);
                        if (Number.isFinite(val) && val >= 1 && val <= 2000) {
                          setMaxReviewsPerDay(Math.round(val));
                        }
                      }
                    }}
                    onBlur={() => {
                      const resolved = resolveIntDraft(maxReviewsDraft, maxReviewsPerDay, 1, 2000);
                      setMaxReviewsPerDay(resolved);
                      setMaxReviewsDraft(String(resolved));
                    }}
                  />
                </Form.Group>
              </Col>
            </Row>

            <div className="d-flex flex-wrap align-items-center justify-content-between gap-3 mb-3">
              <div>
                <Form.Check
                  type="switch"
                  id="srs-sim-unlimited-new"
                  label="Assume continuous new-card supply from reading"
                  aria-describedby="srs-sim-unlimited-new-help"
                  checked={unlimitedNewCards}
                  onChange={(e) => setUnlimitedNewCards(e.target.checked)}
                />
                <Form.Text id="srs-sim-unlimited-new-help" className="text-muted">
                  When off, stops adding new cards once your current untouched New backlog is exhausted.
                </Form.Text>
              </div>

              <div className="d-flex flex-wrap gap-2">
                <Button
                  variant="primary"
                  size="sm"
                  disabled={loading}
                  onClick={() => void handleRunSimulation(false)}
                >
                  {loading ? (
                    <>
                      <Spinner animation="border" size="sm" className="me-1" aria-hidden="true" />
                      Simulating...
                    </>
                  ) : (
                    'Run Simulation'
                  )}
                </Button>
                <Button
                  variant="outline-primary"
                  size="sm"
                  disabled={loading}
                  onClick={() => void handleRunSimulation(true)}
                >
                  Compare Retention Targets (75%–95%)
                </Button>
                <Link to="/srs" className="btn btn-outline-secondary btn-sm">
                  Adjust in SRS Options
                </Link>
              </div>
            </div>

            {error && (
              <Alert variant="warning" className="mb-3">
                {error}
              </Alert>
            )}

            {result && (
              <div className="d-flex flex-column gap-3">
                <div className="d-flex flex-wrap align-items-center justify-content-between gap-2 border rounded p-3">
                  <div className="fw-semibold">
                    Avg {(result.averageDailyReviews ?? 0).toFixed(1)}/day · Peak{' '}
                    {(result.peakDailyReviews ?? 0).toLocaleString()}/day · End Memorized{' '}
                    {Math.round(result.endMemorizedCards ?? 0).toLocaleString()}
                    {estimatedMinutesPerDay !== null && (
                      <span className="text-muted fw-normal">
                        {' '}
                        (~{estimatedMinutesPerDay.toFixed(1)} min/day)
                      </span>
                    )}
                  </div>
                  <div className="d-flex flex-wrap gap-2">
                    {result.wasSampled && (
                      <Badge bg="secondary">Sampled deck preview</Badge>
                    )}
                    <Badge
                      bg={result.usedEmpiricalGrades ? 'info' : 'secondary'}
                      text={result.usedEmpiricalGrades ? 'dark' : undefined}
                    >
                      {result.usedEmpiricalGrades
                        ? 'Empirical review grades'
                        : 'Default grade distribution'}
                    </Badge>
                  </div>
                </div>

                <ChartCard
                  title="Projected Daily Workload & Memorized Cards"
                  summary={`Simulated over ${projectionRows.length} days without modifying your deck`}
                  data={
                    <ChartDataTable
                      caption="Simulated daily SRS workload"
                      columns={[
                        { key: 'dayLabel', label: 'Day' },
                        { key: 'reviews', label: 'Reviews' },
                        { key: 'newCards', label: 'New cards' },
                        { key: 'memorizedCards', label: 'Memorized cards' },
                      ]}
                      rows={projectionTableRows}
                    />
                  }
                >
                  {projectionRows.length > 0 ? (
                    <ResponsiveContainer width="100%" height="100%">
                      <ComposedChart data={projectionRows}>
                        <CartesianGrid strokeDasharray="3 3" vertical={false} />
                        <XAxis dataKey="dayLabel" tick={{ fontSize: 10 }} minTickGap={18} />
                        <YAxis yAxisId="reviews" allowDecimals={false} tick={{ fontSize: 10 }} />
                        <YAxis yAxisId="memorized" orientation="right" allowDecimals={false} tick={{ fontSize: 10 }} />
                        <Tooltip formatter={formatProjectionTooltip} />
                        <Legend />
                        <Bar
                          yAxisId="reviews"
                          stackId="workload"
                          dataKey="reviews"
                          name="Reviews"
                          fill="var(--chart-srs-young)"
                          stroke="var(--font-color)"
                          strokeWidth={1}
                          isAnimationActive={!reducedMotion}
                        />
                        <Bar
                          yAxisId="reviews"
                          stackId="workload"
                          dataKey="newCards"
                          name="New cards"
                          fill="var(--chart-srs-new)"
                          stroke="var(--font-color)"
                          strokeWidth={1}
                          radius={[3, 3, 0, 0]}
                          isAnimationActive={!reducedMotion}
                        />
                        <Line
                          yAxisId="memorized"
                          type="monotone"
                          dataKey="memorizedCards"
                          name="Memorized cards"
                          stroke="var(--chart-srs-mature)"
                          strokeWidth={2}
                          dot={false}
                          isAnimationActive={!reducedMotion}
                        />
                      </ComposedChart>
                    </ResponsiveContainer>
                  ) : (
                    <EmptyChart>No projection points returned.</EmptyChart>
                  )}
                </ChartCard>

                {tradeoffRows.length > 0 && (
                  <ChartCard
                    title="Retention vs. Workload Tradeoff (75%–95%)"
                    summary="Projected average daily reviews, end memorized cards, and daily study time across retention targets"
                    data={
                      <ChartDataTable
                        caption="Retention vs workload tradeoff"
                        columns={[
                          { key: 'retentionLabel', label: 'Target retention' },
                          { key: 'avgDailyReviews', label: 'Avg daily reviews' },
                          { key: 'endMemorizedCards', label: 'End memorized cards' },
                          ...(hasMinutesEstimate
                            ? [{ key: 'minutesPerDayEstimate', label: 'Minutes / day (est.)' }]
                            : []),
                        ]}
                        rows={tradeoffTableRows}
                      />
                    }
                  >
                    <ResponsiveContainer width="100%" height="100%">
                      <ComposedChart data={tradeoffRows}>
                        <CartesianGrid strokeDasharray="3 3" vertical={false} />
                        <XAxis dataKey="retentionLabel" tick={{ fontSize: 11 }} />
                        <YAxis yAxisId="reviews" allowDecimals={false} tick={{ fontSize: 10 }} />
                        <YAxis yAxisId="memorized" orientation="right" allowDecimals={false} tick={{ fontSize: 10 }} />
                        {hasMinutesEstimate && <YAxis yAxisId="minutes" hide />}
                        <Tooltip formatter={formatTradeoffTooltip} />
                        <Legend />
                        <Bar
                          yAxisId="reviews"
                          dataKey="avgDailyReviews"
                          name="Avg daily reviews"
                          fill="var(--chart-srs-learning)"
                          stroke="var(--font-color)"
                          strokeWidth={1}
                          radius={[4, 4, 0, 0]}
                          isAnimationActive={!reducedMotion}
                        />
                        <Line
                          yAxisId="memorized"
                          type="monotone"
                          dataKey="endMemorizedCards"
                          name="End memorized cards"
                          stroke="var(--chart-srs-mature)"
                          strokeWidth={2}
                          dot={{ r: 3 }}
                          isAnimationActive={!reducedMotion}
                        />
                        {hasMinutesEstimate && (
                          <Line
                            yAxisId="minutes"
                            type="monotone"
                            dataKey="minutesPerDayEstimate"
                            name="Minutes / day (est.)"
                            stroke="var(--chart-srs-cumulative)"
                            strokeWidth={2}
                            strokeDasharray="4 4"
                            dot={{ r: 2.5 }}
                            connectNulls={false}
                            isAnimationActive={!reducedMotion}
                          />
                        )}
                      </ComposedChart>
                    </ResponsiveContainer>
                  </ChartCard>
                )}
              </div>
            )}
          </div>
        </Collapse>
      </Card.Body>
    </Card>
  );
};

export default SrsFsrsSimulatorCard;
