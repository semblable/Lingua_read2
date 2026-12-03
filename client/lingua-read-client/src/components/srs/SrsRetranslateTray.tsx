import { Fragment, useEffect, useRef, useState } from 'react';
import { Spinner } from 'react-bootstrap';
import { getWordDefinition, translateText } from '../../utils/api/translation';
import { generateSrsCardTranslations } from '../../utils/api/srsCardContent';

export type RetranslateCandidate = {
  text: string;
  source: string;
  partOfSpeech?: string;
  sentenceContext?: string;
};

export type SrsRetranslateTrayProps = {
  cardId: number;
  term: string;
  currentTranslation: string;
  sourceLanguageCode: string;
  targetLanguageCode: string;
  wordTranslationProvider?: string;
  sentenceContext?: string;
  savesImmediately?: boolean;
  busy?: boolean;
  error?: string | null;
  onReplace: (nextTranslation: string) => void;
  onAppend: (combinedTranslation: string) => void;
  onClose: () => void;
};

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

function splitTranslationParts(text: string, stripQualifiers = false): string[] {
  const parts: string[] = [];
  let part = '';
  let segmentStart = 0;
  let qualifierStart = 0;
  let depth = 0;

  for (let index = 0; index < text.length; index++) {
    const character = text[index];
    if (character === '(') {
      if (depth === 0) qualifierStart = index;
      depth++;
    } else if (character === ')' && depth > 0) {
      depth--;
      if (stripQualifiers && depth === 0) {
        part += `${text.slice(segmentStart, qualifierStart)} `;
        segmentStart = index + 1;
      }
    } else if (depth === 0 && (character === ',' || character === ';')) {
      parts.push((part + text.slice(segmentStart, index)).trim());
      part = '';
      segmentStart = index + 1;
    }
  }

  parts.push((part + text.slice(segmentStart)).trim());
  return parts;
}

/**
 * Appends `candidate` unless it already appears in the translation list.
 * Separators inside parentheticals belong to the same sense.
 */
export function appendTranslation(existing: string, candidate: string): string | null {
  const cleanedExisting = existing.trim().replace(/[,;\s]+$/g, '');
  const trimmedCandidate = candidate.trim();
  if (!trimmedCandidate) return null;
  if (!cleanedExisting) return trimmedCandidate;

  const parts = splitTranslationParts(cleanedExisting.toLowerCase());
  const candidateParts = splitTranslationParts(trimmedCandidate.toLowerCase());
  if (parts.some((_, index) => candidateParts.every((part, offset) => parts[index + offset] === part))) return null;

  return `${cleanedExisting}, ${trimmedCandidate}`;
}

function comparisonGlosses(text: string): string[] {
  return splitTranslationParts(text.toLowerCase(), true)
    .map(gloss => gloss.replace(/\s+/g, ' '))
    .filter(Boolean);
}

/** Returns the first gloss used to group senses, keeping the display text intact. */
export function leadingGloss(text: string): string {
  return comparisonGlosses(text)[0] ?? text.trim().toLowerCase();
}

/**
 * Picks up to `limit` Wiktionary senses while preserving full explanation text,
 * prioritizing meanings whose leading gloss is not already shown or repeated.
 */
export function selectWiktionaryCandidates(
  entries: Array<{ senses?: string[]; partOfSpeech?: string | null }> | undefined,
  existingFullTexts: string[],
  deprioritizedTexts: string[] = [],
  limit = MAX_WIKTIONARY_SENSES
): RetranslateCandidate[] {
  const seenFull = new Set(existingFullTexts.map(text => text.trim().toLowerCase()).filter(Boolean));
  const knownGlosses = new Set(deprioritizedTexts.flatMap(comparisonGlosses));
  const seenGlosses = new Set<string>();
  const distinct: RetranslateCandidate[] = [];
  const familiar: RetranslateCandidate[] = [];
  const repeated: RetranslateCandidate[] = [];

  for (const entry of entries ?? []) {
    const partOfSpeech = entry.partOfSpeech?.trim();
    for (const raw of entry.senses ?? []) {
      const text = raw.trim();
      if (!text) continue;
      const key = text.toLowerCase();
      if (seenFull.has(key)) continue;
      seenFull.add(key);
      const gloss = leadingGloss(text);
      const candidate = { text, source: 'Wiktionary', ...(partOfSpeech ? { partOfSpeech } : {}) };
      if (seenGlosses.has(gloss)) {
        repeated.push(candidate);
      } else if (knownGlosses.has(gloss)) {
        familiar.push(candidate);
      } else {
        distinct.push(candidate);
      }
      seenGlosses.add(gloss);
    }
  }

  return [...distinct, ...familiar, ...repeated].slice(0, Math.max(0, limit));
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
    next.push({ ...item, text: raw });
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
  savesImmediately = false,
  busy = false,
  error = null,
  onReplace,
  onAppend,
  onClose,
}: SrsRetranslateTrayProps) {
  const [candidates, setCandidates] = useState<RetranslateCandidate[]>([]);
  const [loadingInitial, setLoadingInitial] = useState(true);
  const [lookupError, setLookupError] = useState<string | null>(null);
  const [aiStatus, setAiStatus] = useState<'idle' | 'loading' | 'loaded' | 'no-match'>('idle');
  const [aiError, setAiError] = useState<string | null>(null);
  const aiAbortRef = useRef<AbortController | null>(null);
  const currentTranslationRef = useRef(currentTranslation);
  const normalizedProvider = (wordTranslationProvider ?? '').trim().toLowerCase();
  const isWiktionary = normalizedProvider === 'wiktionary';
  const isEnglishTarget = isEnglishCode(targetLanguageCode);
  const trimmedContext = sentenceContext?.trim();
  const lookupContext = trimmedContext && trimmedContext.toLowerCase() !== term.trim().toLowerCase()
    ? trimmedContext
    : undefined;

  useEffect(() => {
    currentTranslationRef.current = currentTranslation;
  }, [currentTranslation]);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    let active = true;

    const label = isWiktionary && !isEnglishTarget ? 'Wiktionary (English)' : providerLabel(normalizedProvider);

    const run = async () => {
      aiAbortRef.current?.abort();
      aiAbortRef.current = null;
      setLoadingInitial(true);
      setLookupError(null);
      setCandidates([]);
      setAiStatus('idle');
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
          lookupContext ? { signal, sentenceContext: lookupContext } : { signal }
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
            next.push({ text, source: label, sentenceContext: normalizedProvider === 'deepl' ? lookupContext : undefined });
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
  }, [cardId, term, sourceLanguageCode, targetLanguageCode, normalizedProvider, isWiktionary, isEnglishTarget,
    lookupContext]);

  const handleAskAi = async () => {
    if (loadingInitial || aiStatus !== 'idle') return;
    aiAbortRef.current?.abort();
    const controller = new AbortController();
    aiAbortRef.current = controller;

    setAiStatus('loading');
    setAiError(null);
    try {
      const dictionarySenses = isWiktionary && isEnglishTarget && lookupContext
        ? candidates.map(({ text, partOfSpeech }) => ({ text, partOfSpeech }))
        : [];
      const suggestions = await generateSrsCardTranslations(
        cardId,
        {
          ...(lookupContext ? { sentenceContext: lookupContext } : {}),
          ...(dictionarySenses.length > 0 ? { dictionarySenses } : {})
        },
        controller.signal
      );
      if (controller.signal.aborted) return;
      if (dictionarySenses.length > 0) {
        const selected = suggestions?.length === 1
          ? candidates.find(candidate => candidate.text === suggestions[0])
          : undefined;
        if (selected) {
          setCandidates([{ ...selected, sentenceContext: lookupContext }, ...candidates.filter(candidate => candidate !== selected)]);
        }
        setAiStatus(selected ? 'loaded' : 'no-match');
        return;
      }

      const aiCandidates = (suggestions ?? []).map(text => ({ text, source: 'AI' }));
      setCandidates(prev => mergeCandidates(prev, aiCandidates));
      setAiStatus('loaded');
    } catch (err) {
      if (controller.signal.aborted || (err instanceof Error && err.name === 'AbortError')) return;
      setAiError(messageFrom(err, 'Could not generate AI translations.'));
    } finally {
      if (aiAbortRef.current === controller) {
        aiAbortRef.current = null;
        setAiStatus(status => status === 'loading' ? 'idle' : status);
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
              {savesImmediately && (
                <p className="small text-muted mb-1">Choosing a suggestion here immediately updates the term’s saved translation.</p>
              )}
              {candidates.map((candidate, index) => {
                const isCurrent = trimmedCurrent.length > 0
                  && candidate.text.toLowerCase() === trimmedCurrent.toLowerCase();
                const combined = trimmedCurrent.length > 0
                  ? appendTranslation(trimmedCurrent, candidate.text)
                  : null;
                return (
                  <Fragment key={candidate.text.toLowerCase()}>
                    {candidate.sentenceContext && (
                      <div className="small">
                        <div className="fw-semibold">Suggested for this sentence</div>
                        <div className="text-muted text-break" dir="auto">{candidate.sentenceContext}</div>
                      </div>
                    )}
                    {index === 1 && candidates[0].sentenceContext && (
                      <div className="small fw-semibold mt-1 pt-2 border-top">Other meanings</div>
                    )}
                    <div className="srs-retranslate-row">
                      <div className="srs-retranslate-text">
                        <span dir="auto">{candidate.text}</span>
                        <span className="srs-retranslate-source ms-2">
                          {candidate.partOfSpeech ? `${candidate.partOfSpeech} · ${candidate.source}` : candidate.source}
                        </span>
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
                              {trimmedCurrent ? 'Replace' : 'Use'}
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
                  </Fragment>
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
      {aiStatus === 'no-match' && (
        <div className="small text-muted mt-1" role="status">AI found no clear match for this sentence.</div>
      )}

      <div className="d-flex align-items-center justify-content-between gap-2 mt-2 pt-1 border-top">
        <button
          type="button"
          className="btn btn-link btn-sm p-0 srs-answer-tool-link"
          disabled={loadingInitial || aiStatus !== 'idle' || busy}
          onClick={handleAskAi}
        >
          {aiStatus === 'loading' ? 'Asking AI…' : aiStatus === 'loaded' ? 'AI options loaded' : 'Ask AI'}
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
