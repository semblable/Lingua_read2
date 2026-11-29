import { useCallback, useEffect, useRef, useState } from 'react';
import { getSrsDetailedStats, type SrsDetailedStats } from '../utils/api';

export type UseSrsStatisticsDataArgs = {
  languageId: number | string;
  range: string;
  heatmapYear: number | null;
};

export type UseSrsStatisticsDataResult = {
  data: SrsDetailedStats | null;
  loading: boolean;
  error: string;
  refetch: () => Promise<void>;
};

const buildRequestKey = (
  languageId: number | string,
  range: string,
  heatmapYear: number | null
): string => `${String(languageId)}|${range}|${heatmapYear ?? 'rolling'}`;

/**
 * Fetches detailed SRS statistics for the active language, range, and heatmap year
 * with stale-response protection and automatic refresh when returning to the tab.
 */
export const useSrsStatisticsData = ({
  languageId,
  range,
  heatmapYear,
}: UseSrsStatisticsDataArgs): UseSrsStatisticsDataResult => {
  const requestKey = buildRequestKey(languageId, range, heatmapYear);
  const [data, setData] = useState<SrsDetailedStats | null>(null);
  const [dataLanguageId, setDataLanguageId] = useState<string>('');
  const [loadedKey, setLoadedKey] = useState<string>('');
  const [error, setError] = useState<string>('');
  const [isRefetching, setIsRefetching] = useState<boolean>(false);
  const requestIdRef = useRef(0);

  const runFetch = useCallback(
    async () => {
      const requestId = requestIdRef.current + 1;
      requestIdRef.current = requestId;
      const langKey = String(languageId);
      const key = buildRequestKey(languageId, range, heatmapYear);

      try {
        const result = await getSrsDetailedStats({ languageId, range, heatmapYear });
        if (requestIdRef.current !== requestId) return;
        setData(result);
        setDataLanguageId(langKey);
        setError('');
        setLoadedKey(key);
      } catch (err) {
        if (requestIdRef.current !== requestId) return;
        const message = err instanceof Error ? err.message : String(err);
        setError(message || 'Failed to load SRS statistics.');
        setLoadedKey(key);
      } finally {
        if (requestIdRef.current === requestId) {
          setIsRefetching(false);
        }
      }
    },
    [languageId, range, heatmapYear]
  );

  useEffect(() => {
    const requestId = requestIdRef.current + 1;
    requestIdRef.current = requestId;
    const langKey = String(languageId);
    const key = buildRequestKey(languageId, range, heatmapYear);

    void getSrsDetailedStats({ languageId, range, heatmapYear }).then(
      (result) => {
        if (requestIdRef.current !== requestId) return;
        setData(result);
        setDataLanguageId(langKey);
        setError('');
        setLoadedKey(key);
        setIsRefetching(false);
      },
      (err) => {
        if (requestIdRef.current !== requestId) return;
        const message = err instanceof Error ? err.message : String(err);
        setError(message || 'Failed to load SRS statistics.');
        setLoadedKey(key);
        setIsRefetching(false);
      }
    );

    return () => {
      requestIdRef.current += 1;
    };
  }, [languageId, range, heatmapYear]);

  useEffect(() => {
    const handleVisibilityChange = () => {
      if (document.visibilityState === 'visible') {
        void runFetch();
      }
    };

    document.addEventListener('visibilitychange', handleVisibilityChange);
    return () => document.removeEventListener('visibilitychange', handleVisibilityChange);
  }, [runFetch]);

  const refetch = useCallback(async () => {
    setIsRefetching(true);
    await runFetch();
  }, [runFetch]);

  const loading = isRefetching || loadedKey !== requestKey;
  const scopedData = dataLanguageId === String(languageId) ? data : null;

  return {
    data: scopedData,
    loading,
    error,
    refetch,
  };
};

export default useSrsStatisticsData;
