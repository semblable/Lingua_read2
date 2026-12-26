import React, { useEffect, useMemo, useRef, useState } from 'react';
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom';
import { Alert, Button, Container, Spinner } from 'react-bootstrap';
import { can, isMultiUser } from '../utils/accountSession';
import ManualEntryModal from '../components/ManualEntryModal';
import ActivityCharts from '../components/statistics/ActivityCharts';
import ActivityHeatmap from '../components/statistics/ActivityHeatmap';
import ActivityTables from '../components/statistics/ActivityTables';
import LanguageStatsSection from '../components/statistics/LanguageStatsSection';
import MilestoneCards from '../components/statistics/MilestoneCards';
import StatsFilters from '../components/statistics/StatsFilters';
import StatsSummaryCards from '../components/statistics/StatsSummaryCards';
import SrsStatsTab from '../components/statistics/srs/SrsStatsTab';
import {
  buildLanguageStats,
  getDisplayStats,
  supportsPreviousPeriod
} from '../utils/statistics';
import type { SrsRangeValue } from '../utils/srsStatistics';
import useStatisticsData from '../hooks/useStatisticsData';
import '../components/statistics/Statistics.css';

const parseSrsRange = (value: string): SrsRangeValue => {
  if (value === '3m' || value === '1y' || value === 'all') return value;
  return '1m';
};

const Statistics = () => {
  const location = useLocation();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const activeTab: 'reading' | 'srs' = searchParams.get('tab') === 'srs' ? 'srs' : 'reading';
  const selectedLanguage = searchParams.get('languageId') || 'all';
  const [activityPeriod, setActivityPeriod] = useState('all');
  const [srsRange, setSrsRange] = useState<SrsRangeValue>('1m');
  const [showManualEntryModal, setShowManualEntryModal] = useState(false);
  const readingTabRef = useRef<HTMLButtonElement | null>(null);
  const srsTabRef = useRef<HTMLButtonElement | null>(null);
  const {
    stats,
    readingActivity,
    listeningActivity,
    knownWordsActivity,
    previousReadingActivity,
    previousListeningActivity,
    previousKnownWordsActivity,
    loading,
    loadingActivity,
    error,
    networkStatus,
    refetchAll,
    refetchActivity
  } = useStatisticsData({ period: activityPeriod, languageId: selectedLanguage });

  useEffect(() => {
    if (location.state?.refreshStats) {
      refetchAll();
      navigate(location.pathname + location.search, { replace: true, state: null });
    }
  }, [location.pathname, location.search, location.state, navigate, refetchAll]);

  const handleLanguageChange = (languageId: string) => {
    const next = new URLSearchParams(searchParams);
    if (!languageId || languageId === 'all') {
      next.delete('languageId');
    } else {
      next.set('languageId', languageId);
    }
    setSearchParams(next, { replace: true });
  };

  const handleTabSelect = (tab: 'reading' | 'srs') => {
    const next = new URLSearchParams(searchParams);
    if (tab === 'srs') {
      next.set('tab', 'srs');
    } else {
      next.delete('tab');
    }
    setSearchParams(next, { replace: true });
  };

  const handleTabKeyDown = (event: React.KeyboardEvent<HTMLButtonElement>) => {
    const tabs: ReadonlyArray<'reading' | 'srs'> = ['reading', 'srs'];
    const currentIndex = tabs.indexOf(activeTab);
    let nextTab: 'reading' | 'srs' | null = null;
    if (event.key === 'ArrowRight') {
      nextTab = tabs[(currentIndex + 1) % tabs.length];
    } else if (event.key === 'ArrowLeft') {
      nextTab = tabs[(currentIndex - 1 + tabs.length) % tabs.length];
    } else if (event.key === 'Home') {
      nextTab = tabs[0];
    } else if (event.key === 'End') {
      nextTab = tabs[tabs.length - 1];
    }
    if (!nextTab) return;
    event.preventDefault();
    handleTabSelect(nextTab);
    const targetRef = nextTab === 'reading' ? readingTabRef : srsTabRef;
    targetRef.current?.focus();
  };

  const languages = useMemo(
    () => buildLanguageStats({
      stats,
      readingActivity,
      listeningActivity,
      period: activityPeriod
    }),
    [activityPeriod, listeningActivity, readingActivity, stats]
  );

  const displayStats = useMemo(
    () => getDisplayStats({ stats, languages, selectedLanguage }),
    [languages, selectedLanguage, stats]
  );

  const selectedLanguageName = selectedLanguage === 'all'
    ? 'All Languages'
    : languages.find((language) => String(language.languageId) === String(selectedLanguage))?.languageName || 'Selected Language';

  const showComparison = supportsPreviousPeriod(activityPeriod);

  const renderNetworkBanner = () => {
    if (networkStatus === 'connected') return null;

    if (networkStatus === 'error') {
      return (
        <Alert variant="danger" className="mb-4">
          <strong>Error:</strong> Unable to connect to server. Some features may be limited.
        </Alert>
      );
    }

    return (
      <Alert variant="info" className="mb-4">
        <strong>Connecting:</strong> Establishing connection to the server...
      </Alert>
    );
  };

  return (
    <Container className="mt-4 pb-5">
      {renderNetworkBanner()}

      <div className="d-flex justify-content-between align-items-center mb-4 flex-wrap gap-3">
        <div>
          <h2 className="fw-bold mb-1">Statistics</h2>
          <div className="text-muted d-flex align-items-center gap-2">
            <span>{selectedLanguageName}</span>
            {selectedLanguage !== 'all' && (
              <Button
                variant="link"
                size="sm"
                className="p-0 text-decoration-none"
                onClick={() => handleLanguageChange('all')}
              >
                Clear filter
              </Button>
            )}
          </div>
        </div>
        <StatsFilters
          activityPeriod={activityPeriod}
          selectedLanguage={selectedLanguage}
          selectedLanguageLabel={selectedLanguageName}
          languages={languages}
          onPeriodChange={setActivityPeriod}
          onLanguageChange={handleLanguageChange}
          onLogActivity={() => setShowManualEntryModal(true)}
          mode={activeTab}
          srsRange={srsRange}
          onSrsRangeChange={(value) => setSrsRange(parseSrsRange(value))}
        />
      </div>

      <div
        className="nav nav-tabs stats-tabs mb-4"
        role="tablist"
        aria-label="Statistics sections"
      >
        <button
          ref={readingTabRef}
          type="button"
          id="stats-tab-reading"
          role="tab"
          className={`nav-link${activeTab === 'reading' ? ' active' : ''}`}
          aria-selected={activeTab === 'reading'}
          aria-controls="stats-tabpanel-reading"
          tabIndex={activeTab === 'reading' ? 0 : -1}
          onClick={() => handleTabSelect('reading')}
          onKeyDown={handleTabKeyDown}
        >
          Reading &amp; Vocabulary
        </button>
        <button
          ref={srsTabRef}
          type="button"
          id="stats-tab-srs"
          role="tab"
          className={`nav-link${activeTab === 'srs' ? ' active' : ''}`}
          aria-selected={activeTab === 'srs'}
          aria-controls="stats-tabpanel-srs"
          tabIndex={activeTab === 'srs' ? 0 : -1}
          onClick={() => handleTabSelect('srs')}
          onKeyDown={handleTabKeyDown}
        >
          SRS / Flashcards
        </button>
      </div>

      <div
        role="tabpanel"
        id={`stats-tabpanel-${activeTab}`}
        aria-labelledby={`stats-tab-${activeTab}`}
      >
        {activeTab === 'srs' ? (
          <SrsStatsTab
            languageId={selectedLanguage}
            range={srsRange}
            selectedLanguageName={selectedLanguageName}
          />
        ) : loading ? (
          <div className="text-center py-5" role="status">
            <Spinner animation="border" aria-hidden="true" />
            <p className="mt-3">Loading your statistics...</p>
          </div>
        ) : (
          <>
            {error && (
              <Alert variant="danger" className="mb-4">
                <Alert.Heading>Error Loading Statistics</Alert.Heading>
                <p>{error}</p>
                <div className="d-flex justify-content-end">
                  <Button variant="outline-danger" onClick={refetchAll}>
                    Retry
                  </Button>
                </div>
              </Alert>
            )}

            {languages.length === 0 && (
              <Alert variant="info" className="mb-4">
                <Alert.Heading>No Statistics Available</Alert.Heading>
                <p>Add a text or book in any language to start tracking your progress.</p>
                {(!isMultiUser() || can('manage-presets')) && (
                  <Link to="/settings/languages" className="btn btn-outline-secondary btn-sm">
                    Manage languages
                  </Link>
                )}
              </Alert>
            )}

            <StatsSummaryCards
              displayStats={displayStats}
              readingActivity={readingActivity}
              listeningActivity={listeningActivity}
              previousReadingActivity={previousReadingActivity}
              previousListeningActivity={previousListeningActivity}
              activityPeriod={activityPeriod}
              totalLanguages={languages.length}
            />

            <MilestoneCards languages={languages} selectedLanguage={selectedLanguage} />

            <ActivityCharts
              displayStats={displayStats}
              readingActivity={readingActivity}
              listeningActivity={listeningActivity}
              knownWordsActivity={knownWordsActivity}
              previousReadingActivity={previousReadingActivity}
              previousListeningActivity={previousListeningActivity}
              previousKnownWordsActivity={previousKnownWordsActivity}
              languages={languages}
              loadingActivity={loadingActivity}
              showComparison={showComparison}
            />

            <ActivityHeatmap
              readingActivity={readingActivity}
              listeningActivity={listeningActivity}
              period={activityPeriod}
            />

            <LanguageStatsSection
              languages={languages}
              loadingActivity={loadingActivity}
              selectedLanguageId={selectedLanguage}
              onSelectLanguage={handleLanguageChange}
            />

            <ActivityTables
              readingActivity={readingActivity}
              listeningActivity={listeningActivity}
            />
          </>
        )}

        {activeTab === 'reading' && (
          <ManualEntryModal
            show={showManualEntryModal}
            onHide={() => setShowManualEntryModal(false)}
            onSubmitSuccess={refetchActivity}
          />
        )}
      </div>
    </Container>
  );
};

export default Statistics;
