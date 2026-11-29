import React, { useMemo } from 'react';
import { Card, Col, Row } from 'react-bootstrap';
import {
  Bar,
  BarChart,
  CartesianGrid,
  Cell,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import type { NameType, ValueType } from 'recharts/types/component/DefaultTooltipContent';
import type { SrsDetailedStats } from '../../../utils/api/srs';
import { formatPct, formatSrsTooltipValue } from '../../../utils/srsStatistics';
import { useReducedMotion } from '../../../hooks/useReducedMotion';
import { EmptyChart } from '../ChartCard';
import ChartDataTable from '../ChartDataTable';

interface SrsAnswerButtonsChartProps {
  answerButtons: SrsDetailedStats['answerButtons'];
}

type AnswerButtonGroup = NonNullable<SrsDetailedStats['answerButtons']>['learning'];

type AnswerButtonRow = {
  button: string;
  count: number;
  sharePct: number;
  color: string;
};

type PanelSpec = {
  key: 'learning' | 'relearning' | 'young' | 'mature';
  title: string;
  group: AnswerButtonGroup;
};

const formatButtonTooltip = (
  value: ValueType | undefined,
  name: NameType | undefined
): [string, string] => formatSrsTooltipValue(value, name, 'presses');

const buildButtonRows = (group: AnswerButtonGroup): AnswerButtonRow[] => {
  const again = group?.again ?? 0;
  const hard = group?.hard ?? 0;
  const good = group?.good ?? 0;
  const easy = group?.easy ?? 0;
  const total = group?.total ?? again + hard + good + easy;
  const pctOf = (count: number) => (total > 0 ? Number(((count / total) * 100).toFixed(1)) : 0);

  return [
    { button: 'Again', count: again, sharePct: pctOf(again), color: 'var(--chart-srs-again)' },
    { button: 'Hard', count: hard, sharePct: pctOf(hard), color: 'var(--chart-srs-hard)' },
    { button: 'Good', count: good, sharePct: pctOf(good), color: 'var(--chart-srs-good)' },
    { button: 'Easy', count: easy, sharePct: pctOf(easy), color: 'var(--chart-srs-easy)' },
  ];
};

/**
 * Displays grade distributions (Again / Hard / Good / Easy) split across
 * Learning, Relearning (when present), Young, and Mature review stages.
 */
export const SrsAnswerButtonsChart = ({ answerButtons }: SrsAnswerButtonsChartProps) => {
  const reducedMotion = useReducedMotion();

  const panels = useMemo<PanelSpec[]>(() => {
    const base: PanelSpec[] = [
      { key: 'learning', title: 'Learning', group: answerButtons?.learning },
    ];
    if ((answerButtons?.relearning?.total ?? 0) > 0) {
      base.push({ key: 'relearning', title: 'Relearning', group: answerButtons?.relearning });
    }
    base.push(
      { key: 'young', title: 'Young', group: answerButtons?.young },
      { key: 'mature', title: 'Mature', group: answerButtons?.mature }
    );
    return base;
  }, [answerButtons]);

  return (
    <Card className="stats-card shadow-sm">
      <Card.Body>
        <Card.Title className="stats-eyebrow mb-1">Answer Buttons</Card.Title>
        <div className="small text-muted mb-3">
          Button press distribution and pass rate by card stage
        </div>
        <Row className="g-3">
          {panels.map((panel) => {
            const total = panel.group?.total ?? 0;
            const rows = buildButtonRows(panel.group);
            const tableRows = rows.map((row) => ({
              button: row.button,
              count: row.count,
              sharePct: total > 0 ? `${row.sharePct.toFixed(1)}%` : null,
            }));

            return (
              <Col md={6} key={panel.key}>
                <Card className="stats-card h-100">
                  <Card.Body>
                    <div className="d-flex justify-content-between align-items-baseline flex-wrap gap-2 mb-2">
                      <Card.Title className="stats-eyebrow mb-0">{panel.title}</Card.Title>
                      <div className="small text-muted">
                        {total.toLocaleString()} {total === 1 ? 'press' : 'presses'} · Pass rate:{' '}
                        <strong>{formatPct(panel.group?.passRatePct)}</strong>
                      </div>
                    </div>
                    <div className="stats-chart">
                      {total > 0 ? (
                        <ResponsiveContainer width="100%" height="100%">
                          <BarChart data={rows}>
                            <CartesianGrid strokeDasharray="3 3" vertical={false} />
                            <XAxis dataKey="button" tick={{ fontSize: 11 }} />
                            <YAxis allowDecimals={false} tick={{ fontSize: 10 }} />
                            <Tooltip formatter={formatButtonTooltip} />
                            <Bar
                              dataKey="count"
                              name="Presses"
                              stroke="var(--font-color)"
                              strokeWidth={1}
                              radius={[4, 4, 0, 0]}
                              isAnimationActive={!reducedMotion}
                            >
                              {rows.map((entry) => (
                                <Cell key={entry.button} fill={entry.color} />
                              ))}
                            </Bar>
                          </BarChart>
                        </ResponsiveContainer>
                      ) : (
                        <EmptyChart>No {panel.title.toLowerCase()} button presses recorded.</EmptyChart>
                      )}
                    </div>
                    <ChartDataTable
                      caption={`${panel.title} answer buttons`}
                      columns={[
                        { key: 'button', label: 'Button' },
                        { key: 'count', label: 'Presses' },
                        { key: 'sharePct', label: 'Share' },
                      ]}
                      rows={tableRows}
                    />
                  </Card.Body>
                </Card>
              </Col>
            );
          })}
        </Row>
      </Card.Body>
    </Card>
  );
};

export default SrsAnswerButtonsChart;
