import React, { useState } from 'react';
import { Alert, Button, Col, Row, Spinner } from 'react-bootstrap';
import { Link } from 'react-router-dom';
import useSrsStatisticsData from '../../../hooks/useSrsStatisticsData';
import SrsCardInfoModal from '../../srs/SrsCardInfoModal';
import SrsAddedCardsChart from './SrsAddedCardsChart';
import SrsAnswerButtonsChart from './SrsAnswerButtonsChart';
import SrsCalendarHeatmap from './SrsCalendarHeatmap';
import SrsCardCountsChart from './SrsCardCountsChart';
import SrsFsrsSection from './SrsFsrsSection';
import SrsFsrsSimulatorCard from './SrsFsrsSimulatorCard';
import SrsFutureDueChart from './SrsFutureDueChart';
import SrsHourlyBreakdownChart from './SrsHourlyBreakdownChart';
import SrsIntervalsChart from './SrsIntervalsChart';
import SrsLeechesPanel from './SrsLeechesPanel';
import SrsReviewsHistoryChart from './SrsReviewsHistoryChart';
import SrsTodaySummaryCard from './SrsTodaySummaryCard';
import SrsTrueRetentionSection from './SrsTrueRetentionSection';

interface SrsStatsTabProps {
  languageId: string | number;
  range: string;
  selectedLanguageName: string;
}

/**
 * Renders the SRS / Flashcards analytics tab, coordinating data fetching,
 * calendar heatmap year selection, leech card inspection, and all SRS charts.
 */
const SrsStatsTab: React.FC<SrsStatsTabProps> = ({
  languageId,
  range,
  selectedLanguageName,
}) => {
  const [heatmapYear, setHeatmapYear] = useState<number | null>(null);
  const [prevLanguageId, setPrevLanguageId] = useState<string | number>(languageId);
  const [inspectedCardId, setInspectedCardId] = useState<number | null>(null);

  if (prevLanguageId !== languageId) {
    setPrevLanguageId(languageId);
    setHeatmapYear(null);
  }

  const { data, loading, error, refetch } = useSrsStatisticsData({
    languageId,
    range,
    heatmapYear,
  });

  if (loading && !data) {
    return (
      <div className="text-center py-5">
        <Spinner animation="border" role="status" />
        <p className="mt-3 text-muted mb-0">Loading SRS statistics...</p>
      </div>
    );
  }

  if (error && !data) {
    return (
      <Alert variant="danger" className="mb-4">
        <Alert.Heading>Error Loading SRS Statistics</Alert.Heading>
        <p className="mb-3">{error}</p>
        <div className="d-flex justify-content-end">
          <Button variant="outline-danger" onClick={() => void refetch()}>
            Retry
          </Button>
        </div>
      </Alert>
    );
  }

  if (!data || (data.cardCounts?.totalAll ?? 0) === 0) {
    return (
      <Alert variant="info" className="mb-4">
        <Alert.Heading>No SRS cards yet</Alert.Heading>
        <p className="mb-3">
          No SRS flashcards were found for {selectedLanguageName}. Start reviewing cards or add
          terms while reading to track your flashcard progress.
        </p>
        <Link to="/srs" className="btn btn-outline-primary btn-sm">
          Go to SRS Review
        </Link>
      </Alert>
    );
  }

  const leeches = data.leeches ?? [];

  return (
    <div aria-busy={loading}>
      {loading && (
        <div
          className="d-flex align-items-center gap-2 small text-muted mb-3"
          role="status"
          aria-live="polite"
        >
          <Spinner animation="border" size="sm" aria-hidden="true" />
          <span>Refreshing SRS statistics...</span>
        </div>
      )}

      {error && (
        <Alert
          variant="warning"
          className="d-flex flex-wrap justify-content-between align-items-center gap-2 mb-4"
        >
          <span>Could not refresh SRS statistics ({error}). Showing last loaded data.</span>
          <Button variant="dark" size="sm" onClick={() => void refetch()}>
            Retry
          </Button>
        </Alert>
      )}

      <div className="mb-4">
        <SrsTodaySummaryCard today={data.today} desiredRetention={data.desiredRetention} />
      </div>

      <div className="mb-4">
        <SrsCalendarHeatmap
          heatmap={data.calendarHeatmap}
          todayDate={data.todayDate ?? ''}
          selectedYear={heatmapYear}
          onYearChange={setHeatmapYear}
        />
      </div>

      <Row className="g-4 mb-4">
        <Col xs={12} lg={6}>
          <SrsFutureDueChart futureDue={data.futureDue} />
        </Col>
        <Col xs={12} lg={6}>
          <SrsReviewsHistoryChart history={data.reviewsHistory} />
        </Col>
      </Row>

      <Row className="g-4 mb-4">
        <Col xs={12} lg={5}>
          <SrsCardCountsChart counts={data.cardCounts} />
        </Col>
        <Col xs={12} lg={7}>
          <SrsAddedCardsChart addedCards={data.addedCards} />
        </Col>
      </Row>

      <div className="mb-4">
        <SrsTrueRetentionSection
          trueRetention={data.trueRetention}
          bucketType={data.reviewsHistory?.bucketType}
        />
      </div>

      <div className="mb-4">
        <SrsAnswerButtonsChart answerButtons={data.answerButtons} />
      </div>

      <Row className="g-4 mb-4">
        <Col xs={12} lg={6}>
          <SrsIntervalsChart intervals={data.reviewIntervals} />
        </Col>
        <Col xs={12} lg={6}>
          <SrsHourlyBreakdownChart hourly={data.hourlyBreakdown} />
        </Col>
      </Row>

      <div className="mb-4">
        <SrsFsrsSection fsrs={data.fsrs} />
      </div>

      {leeches.length > 0 && (
        <div className="mb-4">
          <SrsLeechesPanel
            leeches={leeches}
            leechThreshold={data.leechThreshold}
            onInspectCard={setInspectedCardId}
            onChanged={refetch}
          />
        </div>
      )}

      <div className="mb-4">
        <SrsFsrsSimulatorCard
          key={`${languageId}-${data.desiredRetention ?? 0.9}`}
          languageId={languageId}
          defaultRetention={data.desiredRetention}
          avgReviewDurationMs={data.reviewsHistory?.avgMsPerTimedReview ?? null}
        />
      </div>

      <SrsCardInfoModal
        cardId={inspectedCardId}
        show={inspectedCardId != null}
        onHide={() => setInspectedCardId(null)}
      />
    </div>
  );
};

export default SrsStatsTab;
