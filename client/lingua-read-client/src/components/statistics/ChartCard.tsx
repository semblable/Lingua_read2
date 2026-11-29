import React from 'react';
import { Card } from 'react-bootstrap';

export const EmptyChart = ({ children }: { children: React.ReactNode }) => (
  <div className="stats-empty-chart text-muted">{children}</div>
);

export interface ChartCardProps {
  title: React.ReactNode;
  summary?: React.ReactNode;
  actions?: React.ReactNode;
  data?: React.ReactNode;
  children: React.ReactNode;
}

export const ChartCard = ({ title, summary, actions, data, children }: ChartCardProps) => (
  <Card className="stats-card h-100 shadow-sm">
    <Card.Body>
      {actions ? (
        <div className="d-flex justify-content-between align-items-start flex-wrap gap-2 mb-2">
          <Card.Title className="stats-eyebrow mb-0">{title}</Card.Title>
          <div className="d-flex align-items-center gap-2 flex-wrap">{actions}</div>
        </div>
      ) : (
        <Card.Title className="stats-eyebrow mb-2">{title}</Card.Title>
      )}
      {summary && <div className="small text-muted mb-3">{summary}</div>}
      <div className="stats-chart">{children}</div>
      {data}
    </Card.Body>
  </Card>
);

export default ChartCard;
