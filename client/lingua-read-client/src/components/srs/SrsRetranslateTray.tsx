import { useEffect, useRef, useState } from 'react';
import { Spinner } from 'react-bootstrap';
import { getWordDefinition, translateText } from '../../utils/api/translation';
import { generateSrsCardTranslations } from '../../utils/api/srsCardContent';

export type RetranslateCandidate = {
  text: string;
  source: string;
};

export type SrsRetranslateTrayProps = {
  cardId: number;
  term: string;
  currentTranslation: string;
  sourceLanguageCode: string;
  targetLanguageCode: string;
  wordTranslationProvider?: string;
  sentenceContext?: string;
  busy?: boolean;
  error?: string | null;
  onReplace: (nextTranslation: string) => void;
  onAppend: (combinedTranslation: string) => void;
  onClose: () => void;
};

const MAX_CANDIDATE_LENGTH = 120;
const MAX_PRIMARY_CANDIDATE_LENGTH = 200;
const MAX_WIKTIONARY_SENSES = 4;

const providerLabel = (provider?: string): string => {
  switch ((provider ?? '').trim().toLowerCase()) {
    case 'deepl': return 'DeepL';
    case 'google': return 'Google';
    case 'azure': return 'Azure';
    case 'wiktionary': return 'Wiktionary';
    default: return 'Translator';
  }
};

const isEnglishCode = (code: string): boolean =>
  code.trim().toLowerCase().split(/[-_]/)[0] === 'en';

const messageFrom = (err: unknown, fallback: string): string =>
  err instanceof Error && err.message.trim() ? err.message : fallback;

const truncateCandidate = (text: string, maxLength: number): string => {
  const trimmed = text.trim();
  if (trimmed.length <= maxLength) return trimmed;
  return `${trimmed.slice(0, maxLength - 1).trimEnd()}…`;
};

/**
 * Appends `candidate` to comma/semicolon-separated `existing` unless already
 * present (case-insensitive). Returns null when nothing would change.
 */
export function appendTranslation(existing: string, candidate: string): string | null {
  const cleanedExisting = existing.trim().replace(/[,;\s]+$/g, '');
  const trimmedCandidate = candidate.trim();
  if (!trimmedCandidate) return null;
  if (!cleanedExisting) return trimmedCandidate;

  const needle = trimmedCandidate.toLowerCase();
  if (cleanedExisting.toLowerCase() === needle) return null;
  const parts = cleanedExisting.split(/\s*[,;]\s*/).map(part => part.toLowerCase());
  if (parts.includes(needle)) return null;

  return `${cleanedExisting}, ${trimmedCandidate}`;
}

function mergeCandidates(
  existing: RetranslateCandidate[],
  additions: RetranslateCandidate[],
  maxLength: number = MAX_CANDIDATE_LENGTH
): RetranslateCandidate[] {
  const seen = new Set(existing.map(item => item.text.trim().toLowerCase()));
  const next = [...existing];
  for (const item of additions) {
    const raw = item.text.trim();
    if (!raw || raw.length > maxLength) continue;
    const key = raw.toLowerCase();
    if (seen.has(key)) continue;
    seen.add(key);
    next.push({ text: raw, source: item.source });
  }
  return next;
}

export default function SrsRetranslateTray({
  cardId,
  term,
  currentTranslation,
  sourceLanguageCode,
  targetLanguageCode,
  wordTranslationProvider,
  sentenceContext,
  busy = false,
  error = null,
  onReplace,
  onAppend,
  onClose,
}: SrsRetranslateTrayProps) {
  const [candidates, setCandidates] = useState<RetranslateCandidate[]>([]);
  const [loadingInitial, setLoadingInitial] = useState(true);
  const [lookupError, setLookupError] = useState<string | null>(null);
  const [aiLoading, setAiLoading] = useState(false);
  const [aiLoaded, setAiLoaded] = useState(false);
  const [aiError, setAiError] = useState<string | null>(null);
  const aiAbortRef = useRef<AbortController | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    let active = true;

    const normalizedProvider = (wordTranslationProvider ?? '').trim().toLowerCase();
    const isWiktionary = normalizedProvider === 'wiktionary';
    const isEnglishTarget = isEnglishCode(targetLanguageCode);
    const trimmedContext = sentenceContext?.trim() || undefined;
    const label = providerLabel(wordTranslationProvider);

    const extractWiktionary = (entries: Array<{ senses?: string[] }> | undefined): {
      candidates: RetranslateCandidate[];
      rawCount: number;
    } => {
      const rawSenses = (entries ?? [])
        .flatMap(entry => entry.senses ?? [])
        .map(sense => sense.trim())
        .filter(Boolean);
      const formatted = rawSenses.map(sense => ({
        text: truncateCandidate(sense, MAX_CANDIDATE_LENGTH),
        source: 'Wiktionary',
      }));
      return {
        candidates: mergeCandidates([], formatted).slice(0, MAX_WIKTIONARY_SENSES),
        rawCount: rawSenses.length,
      };
    };

    const run = async () => {
      aiAbortRef.current?.abort();
      aiAbortRef.current = null;
      setLoadingInitial(true);
      setLookupError(null);
      setCandidates([]);
      setAiLoading(false);
      setAiLoaded(false);
      setAiError(null);

      try {
        if (isWiktionary && isEnglishTarget) {
          // Both /translation/define and /translation hit WiktionaryTranslationService; call once.
          let list: RetranslateCandidate[] = [];
          let firstError: unknown = null;
          try {
            const def = await getWordDefinition(term, sourceLanguageCode, { signal });
            if (!active || signal.aborted) return;
            list = extractWiktionary(def?.entries).candidates;
          } catch (err) {
            if (!active || signal.aborted) return;
            firstError = err;
          }

          setCandidates(prev => mergeCandidates(list, prev, MAX_PRIMARY_CANDIDATE_LENGTH));
          if (list.length === 0 && firstError) {
            setLookupError(messageFrom(firstError, 'Could not fetch translations.'));
          }
          return;
        }

        const translatePromise = translateText(
          term,
          sourceLanguageCode,
          targetLanguageCode,
          trimmedContext ? { signal, sentenceContext: trimmedContext } : { signal }
        );
        const definePromise = isEnglishTarget
          ? getWordDefinition(term, sourceLanguageCode, { signal })
          : null;

        const [translateRes, defineRes] = await Promise.all([
          Promise.allSettled([translatePromise]).then(r => r[0]),
          definePromise ? Promise.allSettled([definePromise]).then(r => r[0]) : Promise.resolve(null),
        ]);
        if (!active || signal.aborted) return;

        let next: RetranslateCandidate[] = [];
        if (translateRes.status === 'fulfilled') {
          const text = translateRes.value?.translatedText?.trim();
          if (text) {
            next = mergeCandidates(
              next,
              [{ text: truncateCandidate(text, MAX_PRIMARY_CANDIDATE_LENGTH), source: label }],
              MAX_PRIMARY_CANDIDATE_LENGTH
            );
          }
        }
        if (defineRes && defineRes.status === 'fulfilled') {
          next = mergeCandidates(
            next,
            extractWiktionary(defineRes.value?.entries).candidates,
            MAX_PRIMARY_CANDIDATE_LENGTH
          );
        }

        setCandidates(prev => mergeCandidates(next, prev, MAX_PRIMARY_CANDIDATE_LENGTH));
        if (next.length === 0) {
          const failure = translateRes.status === 'rejected'
            ? translateRes.reason
            : defineRes?.status === 'rejected'
              ? defineRes.reason
              : null;
          if (failure) {
            setLookupError(messageFrom(failure, 'Could not fetch translations.'));
          }
        }
      } finally {
        if (active && !signal.aborted) {
          setLoadingInitial(false);
        }
      }
    };

    void run();
    return () => {
      active = false;
      controller.abort();
      aiAbortRef.current?.abort();
      aiAbortRef.current = null;
    };
  }, [cardId, term, sourceLanguageCode, targetLanguageCode, wordTranslationProvider, sentenceContext]);

  const handleAskAi = async () => {
    if (loadingInitial || aiLoading || aiLoaded) return;
    aiAbortRef.current?.abort();
    const controller = new AbortController();
    aiAbortRef.current = controller;

    setAiLoading(true);
    setAiError(null);
    try {
      const suggestions = await generateSrsCardTranslations(
        cardId,
        sentenceContext?.trim() ? { sentenceContext: sentenceContext.trim() } : {},
        controller.signal
      );
      if (controller.signal.aborted) return;
      const aiCandidates = (suggestions ?? []).map(text => ({ text, source: 'AI' }));
      setCandidates(prev => mergeCandidates(prev, aiCandidates, MAX_PRIMARY_CANDIDATE_LENGTH));
      setAiLoaded(true);
    } catch (err) {
      if (controller.signal.aborted || (err instanceof Error && err.name === 'AbortError')) return;
      setAiError(messageFrom(err, 'Could not generate AI translations.'));
    } finally {
      if (aiAbortRef.current === controller) {
        aiAbortRef.current = null;
        setAiLoading(false);
      }
    }
  };

  const trimmedCurrent = currentTranslation.trim();
  const displayError = error || lookupError;

  return (
    <div
      className="srs-retranslate-tray mt-2 text-start"
      data-testid="srs-retranslate-tray"
      onKeyDown={(e) => {
        if (e.key === 'Escape' && !busy && !e.nativeEvent.isComposing) {
          e.preventDefault();
          e.stopPropagation();
          onClose();
        }
      }}
    >
      {loadingInitial ? (
        <div className="d-flex align-items-center gap-2 py-1 small text-muted">
          <Spinner animation="border" size="sm" role="status" aria-label="Looking up translations" />
          <span>Looking up translations…</span>
        </div>
      ) : (
        <>
          {candidates.length > 0 ? (
            <div className="d-flex flex-column gap-1">
              {candidates.map(candidate => {
                const isCurrent = trimmedCurrent.length > 0
                  && candidate.text.toLowerCase() === trimmedCurrent.toLowerCase();
                const combined = trimmedCurrent.length > 0
                  ? appendTranslation(trimmedCurrent, candidate.text)
                  : null;
                return (
                  <div key={candidate.text.toLowerCase()} className="srs-retranslate-row">
                    <div className="srs-retranslate-text">
                      <span dir="auto">{candidate.text}</span>
                      <span className="srs-retranslate-source ms-2">{candidate.source}</span>
                    </div>
                    <div className="d-flex align-items-center gap-1 flex-shrink-0">
                      {isCurrent ? (
                        <span className="text-muted small">(current)</span>
                      ) : (
                        <>
                          <button
                            type="button"
                            className="btn btn-sm py-0 px-2 srs-retranslate-use-btn"
                            disabled={busy}
                            onClick={() => onReplace(candidate.text)}
                          >
                            Use
                          </button>
                          {combined && (
                            <button
                              type="button"
                              className="btn btn-sm py-0 px-2 srs-retranslate-add-btn"
                              disabled={busy}
                              onClick={() => onAppend(combined)}
                              title={`Add to "${trimmedCurrent}"`}
                            >
                              + Add
                            </button>
                          )}
                        </>
                      )}
                    </div>
                  </div>
                );
              })}
            </div>
          ) : (
            !displayError && (
              <div className="small text-muted py-1">No translations returned for this term.</div>
            )
          )}
        </>
      )}

      {displayError && (
        <div className="small text-danger mt-1" role="alert">{displayError}</div>
      )}
      {aiError && (
        <div className="small text-danger mt-1" role="alert">{aiError}</div>
      )}

      <div className="d-flex align-items-center justify-content-between gap-2 mt-2 pt-1 border-top">
        <button
          type="button"
          className="btn btn-link btn-sm p-0 srs-answer-tool-link"
          disabled={loadingInitial || aiLoading || aiLoaded || busy}
          onClick={handleAskAi}
        >
          {aiLoading ? 'Asking AI…' : aiLoaded ? 'AI options loaded' : 'Ask AI'}
        </button>
        <button
          type="button"
          className="btn btn-link btn-sm p-0 srs-answer-tool-link"
          disabled={busy}
          onClick={onClose}
        >
          Close
        </button>
      </div>
    </div>
  );
}
