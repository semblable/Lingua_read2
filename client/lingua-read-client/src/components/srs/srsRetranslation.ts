export type RetranslateCandidate = {
  text: string;
  source: string;
  partOfSpeech?: string;
  sentenceContext?: string;
};

const MAX_WIKTIONARY_SENSES = 4;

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
