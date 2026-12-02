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

  const parts = cleanedExisting.toLowerCase().split(/\s*[,;]\s*/);
  const candidateParts = trimmedCandidate.toLowerCase().split(/\s*[,;]\s*/);
  if (parts.some((_, index) => candidateParts.every((part, offset) => parts[index + offset] === part))) return null;

  return `${cleanedExisting}, ${trimmedCandidate}`;
}

/**
 * Extracts the lowercase leading gloss from a Wiktionary sense or translation
 * string after stripping parenthetical qualifiers, for grouping duplicate meanings.
 */
export function leadingGloss(text: string): string {
  const trimmed = text.trim();
  if (!trimmed) return '';
  let stripped = trimmed;
  for (let pass = 0; pass < 5; pass++) {
    const next = stripped.replace(/\([^()]*\)/g, ' ');
    if (next === stripped) break;
    stripped = next;
  }
  const head = stripped.replace(/\s+/g, ' ').trim().split(/[;,]/)[0]?.trim() ?? '';
  return (head || trimmed).toLowerCase();
}

/**
 * Picks up to `limit` Wiktionary senses while preserving full explanation text,
 * prioritizing meanings whose leading gloss is not already shown or repeated.
 */
export function selectWiktionaryCandidates(
  entries: Array<{ senses?: string[] }> | undefined,
  existingFullTexts: string[],
  deprioritizedTexts: string[] = [],
  limit = MAX_WIKTIONARY_SENSES
): RetranslateCandidate[] {
  const seenFull = new Set(existingFullTexts.map(text => text.trim().toLowerCase()).filter(Boolean));
  const uniqueSenses: RetranslateCandidate[] = [];

  for (const entry of entries ?? []) {
    for (const raw of entry.senses ?? []) {
      const text = raw.trim();
      if (!text) continue;
      const key = text.toLowerCase();
      if (seenFull.has(key)) continue;
      seenFull.add(key);
      uniqueSenses.push({ text, source: 'Wiktionary' });
    }
  }

  const deprioritizedHeads = new Set<string>();
  for (const text of deprioritizedTexts) {
    for (const part of text.split(/[;,]/)) {
      const head = leadingGloss(part);
      if (head) deprioritizedHeads.add(head);
    }
  }

  const picked: RetranslateCandidate[] = [];
  const pickedSet = new Set<RetranslateCandidate>();
  const usedHeads = new Set<string>();

  for (const item of uniqueSenses) {
    if (picked.length >= limit) break;
    const head = leadingGloss(item.text);
    if (usedHeads.has(head) || deprioritizedHeads.has(head)) continue;
    picked.push(item);
    pickedSet.add(item);
    usedHeads.add(head);
  }

  for (const item of uniqueSenses) {
    if (picked.length >= limit) break;
    if (pickedSet.has(item)) continue;
    const head = leadingGloss(item.text);
    if (usedHeads.has(head)) continue;
    picked.push(item);
    pickedSet.add(item);
    usedHeads.add(head);
  }

  for (const item of uniqueSenses) {
    if (picked.length >= limit) break;
    if (pickedSet.has(item)) continue;
    picked.push(item);
    pickedSet.add(item);
  }

  return picked;
}

function mergeCandidates(existing: RetranslateCandidate[], additions: RetranslateCandidate[]): RetranslateCandidate[] {
  const seen = new Set(existing.map(item => item.text.trim().toLowerCase()));
  const next = [...existing];
  for (const item of additions) {
    const raw = item.text.trim();
    if (!raw) continue;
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
  const currentTranslationRef = useRef(currentTranslation);

  useEffect(() => {
    currentTranslationRef.current = currentTranslation;
  }, [currentTranslation]);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    let active = true;

    const normalizedProvider = (wordTranslationProvider ?? '').trim().toLowerCase();
    const isWiktionary = normalizedProvider === 'wiktionary';
    const isEnglishTarget = isEnglishCode(targetLanguageCode);
    const trimmedContext = sentenceContext?.trim() || undefined;
    const label = providerLabel(wordTranslationProvider);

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
            list = selectWiktionaryCandidates(def?.entries, [], [currentTranslationRef.current]);
          } catch (err) {
            if (!active || signal.aborted) return;
            firstError = err;
          }

          setCandidates(list);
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

        const [translateRes, defineRes] = await Promise.allSettled([translatePromise, definePromise]);
        if (!active || signal.aborted) return;

        let next: RetranslateCandidate[] = [];
        if (translateRes.status === 'fulfilled') {
          const text = translateRes.value?.translatedText?.trim();
          if (text) {
            next.push({ text, source: label });
          }
        }
        if (defineRes.status === 'fulfilled') {
          const wiktCandidates = selectWiktionaryCandidates(
            defineRes.value?.entries,
            next.map(c => c.text),
            [...next.map(c => c.text), currentTranslationRef.current]
          );
          next = mergeCandidates(next, wiktCandidates);
        }

        setCandidates(next);
        if (next.length === 0) {
          const failure = translateRes.status === 'rejected'
            ? translateRes.reason
            : defineRes.status === 'rejected'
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
      setCandidates(prev => mergeCandidates(prev, aiCandidates));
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
                const displayText = truncateCandidate(candidate.text, candidate.source === 'Wiktionary'
                  ? MAX_CANDIDATE_LENGTH : MAX_PRIMARY_CANDIDATE_LENGTH);
                const isCurrent = trimmedCurrent.length > 0
                  && candidate.text.toLowerCase() === trimmedCurrent.toLowerCase();
                const combined = trimmedCurrent.length > 0
                  ? appendTranslation(trimmedCurrent, candidate.text)
                  : null;
                return (
                  <div key={candidate.text.toLowerCase()} className="srs-retranslate-row">
                    <div className="srs-retranslate-text">
                      <span dir="auto" title={displayText === candidate.text ? undefined : candidate.text}>{displayText}</span>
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
