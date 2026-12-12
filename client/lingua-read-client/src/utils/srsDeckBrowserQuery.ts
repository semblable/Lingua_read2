import { foldForSearch } from './searchText';
import type { SrsDeckSearchFilters, SrsSavedDeckSearch } from './api/srsDeckTools';

const LEARN_AHEAD_MS = 20 * 60 * 1000;
const MIN_TZ_OFFSET_MINUTES = -14 * 60;
const MAX_TZ_OFFSET_MINUTES = 14 * 60;

export function parseUtcMs(value: string | null | undefined): number {
  if (!value) return NaN;
  const trimmed = value.trim();
  const hasZone = /([Zz]|[+-]\d{2}:?\d{2})$/.test(trimmed);
  return Date.parse(hasZone ? trimmed : `${trimmed}Z`);
}

export function computeCardIsDue(
  stage: string,
  nextReviewAt: string | null | undefined,
  isSuspended: boolean,
  isBuried: boolean,
  nowMs: number,
  dayStartHour: number = 4,
  timezoneOffsetMinutes?: number
): boolean {
  if (isSuspended || isBuried) return false;
  const nextReviewMs = parseUtcMs(nextReviewAt);
  if (!Number.isFinite(nextReviewMs)) return false;

  const normalizedStage = stage.toLowerCase();
  if (normalizedStage === 'learning' || normalizedStage === 'relearning') {
    return nextReviewMs <= nowMs + LEARN_AHEAD_MS;
  }

  const startHour = Number.isInteger(dayStartHour) && dayStartHour >= 0 && dayStartHour <= 23 ? dayStartHour : 4;
  if (timezoneOffsetMinutes === undefined) {
    const now = new Date(nowMs);
    const year = now.getFullYear();
    const month = now.getMonth();
    const date = now.getDate();
    const todayRollover = new Date(year, month, date, startHour).getTime();
    const nextRollover = nowMs < todayRollover ? todayRollover : new Date(year, month, date + 1, startHour).getTime();
    return nextReviewMs < nextRollover;
  }

  const rawTz = Number.isFinite(timezoneOffsetMinutes) ? Math.trunc(timezoneOffsetMinutes) : 0;
  const clampedTz = Math.max(MIN_TZ_OFFSET_MINUTES, Math.min(MAX_TZ_OFFSET_MINUTES, rawTz));
  const tzMs = clampedTz * 60_000;
  const shifted = new Date(nowMs + tzMs - startHour * 3_600_000);
  const userDayStartMs = Date.UTC(shifted.getUTCFullYear(), shifted.getUTCMonth(), shifted.getUTCDate());
  const tomorrowStartUtcMs = userDayStartMs + 86_400_000 + startHour * 3_600_000 - tzMs;
  return nextReviewMs < tomorrowStartUtcMs;
}

export const DECK_STAGES = ['new', 'learning', 'relearning', 'review'] as const;
export type DeckStage = (typeof DECK_STAGES)[number];

export type DeckAvailability = '' | 'due' | 'buried' | 'suspended' | 'removed';
export type DeckExampleState = '' | 'none' | 'disabled' | 'has_saved' | 'no_usable_cloze';
export type DeckSortBy =
  | 'next_review_asc'
  | 'next_review_desc'
  | 'term_asc'
  | 'term_desc'
  | 'created_desc'
  | 'created_asc';

export type DeckBrowserState = {
  deckId: number | null;
  search: string;
  stage: DeckStage[];
  availability: DeckAvailability;
  tags: string[];
  flag: string;
  leech: boolean;
  missingTranslation: boolean;
  exampleState: DeckExampleState;
  sortBy: DeckSortBy;
  page: number;
  cardId: number | null;
};

const VALID_STAGES = new Set<string>(DECK_STAGES);
const VALID_AVAILABILITY = new Set<string>(['due', 'buried', 'suspended', 'removed']);
const VALID_EXAMPLE_STATES = new Set<string>(['none', 'disabled', 'has_saved', 'no_usable_cloze']);
const VALID_FLAGS = new Set<string>(['any', 'none', '1', '2', '3', '4']);
const VALID_SORTS = new Set<string>([
  'next_review_asc',
  'next_review_desc',
  'term_asc',
  'term_desc',
  'created_desc',
  'created_asc',
]);

export const DEFAULT_DECK_SORT: DeckSortBy = 'next_review_asc';

export function parseDeckId(raw: string | null): number | null {
  if (raw == null || !/^\d+$/.test(raw)) return null;
  const id = Number(raw);
  return id <= 2147483647 ? id : null;
}

export function splitCardTags(tags: string | null | undefined): string[] {
  if (!tags) return [];
  const seen = new Set<string>();
  const result: string[] = [];
  for (const part of tags.split(',')) {
    const trimmed = part.trim();
    if (!trimmed) continue;
    const key = trimmed.toLowerCase();
    if (!seen.has(key)) {
      seen.add(key);
      result.push(trimmed);
    }
  }
  return result;
}

export function parseDeckBrowserParams(searchParams: URLSearchParams): DeckBrowserState {
  const search = searchParams.get('q') ?? '';
  const rawStages = (searchParams.get('stage') ?? '')
    .split(',')
    .map(s => s.trim().toLowerCase())
    .filter((s): s is DeckStage => VALID_STAGES.has(s));
  const stage = Array.from(new Set(rawStages));

  const rawAvailability = (searchParams.get('availability') ?? '').trim().toLowerCase();
  const availability: DeckAvailability = VALID_AVAILABILITY.has(rawAvailability)
    ? (rawAvailability as DeckAvailability)
    : '';

  const tags = splitCardTags(searchParams.get('tags'));

  const rawFlag = (searchParams.get('flag') ?? '').trim().toLowerCase();
  const normalizedFlag = rawFlag === '0' ? 'none' : rawFlag;
  const flag = VALID_FLAGS.has(normalizedFlag) ? normalizedFlag : '';

  const leechParam = (searchParams.get('leech') ?? '').trim().toLowerCase();
  const leech = leechParam === 'true' || leechParam === '1';

  const missingParam = (searchParams.get('missingTranslation') ?? '').trim().toLowerCase();
  const missingTranslation = missingParam === 'true' || missingParam === '1';

  const rawExample = (searchParams.get('example') ?? '').trim().toLowerCase();
  const exampleState: DeckExampleState = VALID_EXAMPLE_STATES.has(rawExample)
    ? (rawExample as DeckExampleState)
    : '';

  const rawSort = (searchParams.get('sort') ?? '').trim().toLowerCase();
  const sortBy: DeckSortBy = VALID_SORTS.has(rawSort) ? (rawSort as DeckSortBy) : DEFAULT_DECK_SORT;

  const rawPage = (searchParams.get('page') ?? '').trim();
  const parsedPage = /^\d+$/.test(rawPage) ? Number.parseInt(rawPage, 10) : 1;
  const page = Number.isSafeInteger(parsedPage) && parsedPage >= 1 ? parsedPage : 1;

  const rawCardId = (searchParams.get('cardId') ?? '').trim();
  const parsedCardId = /^\d+$/.test(rawCardId) ? Number.parseInt(rawCardId, 10) : NaN;
  const cardId = Number.isSafeInteger(parsedCardId) && parsedCardId > 0 ? parsedCardId : null;

  return {
    deckId: parseDeckId(searchParams.get('deckId')),
    search,
    stage,
    availability,
    tags,
    flag,
    leech,
    missingTranslation,
    exampleState,
    sortBy,
    page,
    cardId,
  };
}

export function buildDeckBrowserParams(state: DeckBrowserState): URLSearchParams {
  const params = new URLSearchParams();
  if (state.deckId != null) params.set('deckId', String(state.deckId));
  const trimmedSearch = state.search.trim();
  if (trimmedSearch) params.set('q', trimmedSearch);
  if (state.stage.length > 0) params.set('stage', state.stage.join(','));
  if (state.availability) params.set('availability', state.availability);
  if (state.tags.length > 0) params.set('tags', state.tags.join(','));
  if (state.flag) params.set('flag', state.flag);
  if (state.leech) params.set('leech', 'true');
  if (state.missingTranslation) params.set('missingTranslation', 'true');
  if (state.exampleState) params.set('example', state.exampleState);
  if (state.sortBy !== DEFAULT_DECK_SORT) params.set('sort', state.sortBy);
  if (state.page > 1) params.set('page', String(state.page));
  if (state.cardId != null) params.set('cardId', String(state.cardId));
  return params;
}

export function savedDeckFilters(state: DeckBrowserState): SrsDeckSearchFilters {
  return {
    search: state.search.trim(), stage: state.stage.join(','), availability: state.availability,
    tags: state.tags.join(','), flag: state.flag, leech: state.leech, missingTranslation: state.missingTranslation,
    exampleState: state.exampleState, sortBy: state.sortBy,
  };
}

export function restoreSavedDeckSearch(search: SrsSavedDeckSearch): DeckBrowserState {
  const filters = search.filters;
  const params = new URLSearchParams({
    q: filters?.search ?? '', stage: filters?.stage ?? '', availability: filters?.availability ?? '',
    tags: filters?.tags ?? '', flag: filters?.flag ?? '', example: filters?.exampleState ?? '', sort: filters?.sortBy ?? '',
  });
  if (filters?.leech) params.set('leech', 'true');
  if (filters?.missingTranslation) params.set('missingTranslation', 'true');
  if (search.deckId != null) params.set('deckId', String(search.deckId));
  return parseDeckBrowserParams(params);
}

export function hasActiveDeckFilters(state: DeckBrowserState): boolean {
  return (
    state.search.trim().length > 0 ||
    state.stage.length > 0 ||
    state.availability !== '' ||
    state.tags.length > 0 ||
    state.flag !== '' ||
    state.leech ||
    state.missingTranslation ||
    state.exampleState !== ''
  );
}

export type CardFilterSnapshot = {
  term: string;
  translation: string;
  stage: string;
  isDue: boolean;
  isBuried: boolean;
  isSuspended: boolean;
  isRemoved?: boolean;
  tags: string | null | undefined;
  flag: number;
  isLeech: boolean;
  exampleSentenceDisabled: boolean;
  savedExampleCount: number;
};

export function explainCardFilterExclusion(
  card: CardFilterSnapshot,
  state: DeckBrowserState,
  mode: 'updated' | 'created' = 'updated'
): string[] {
  const created = mode === 'created';
  const reasons: string[] = [];
  const query = foldForSearch(state.search.trim());
  if (query) {
    const matchesTerm = foldForSearch(card.term).includes(query);
    const matchesTranslation = foldForSearch(card.translation).includes(query);
    if (!matchesTerm && !matchesTranslation) {
      reasons.push(
        created
          ? `it does not match "${state.search.trim()}"`
          : `it no longer matches "${state.search.trim()}"`
      );
    }
  }

  if (state.stage.length > 0 && !state.stage.includes(card.stage as DeckStage)) {
    reasons.push(`its stage is ${card.stage}`);
  }

  if (state.availability === 'removed' && !card.isRemoved) {
    reasons.push('it is active');
  } else if (state.availability !== 'removed' && card.isRemoved) {
    reasons.push('it was removed from flashcards');
  } else if (state.availability === 'due' && !card.isDue) {
    reasons.push('it is not currently due');
  } else if (state.availability === 'buried' && !card.isBuried) {
    reasons.push('it is not buried');
  } else if (state.availability === 'suspended' && !card.isSuspended) {
    reasons.push(created ? 'it is not suspended' : 'it is no longer suspended');
  }

  if (state.tags.length > 0) {
    const cardTags = new Set(splitCardTags(card.tags).map(t => t.toLowerCase()));
    const missingTags = state.tags.filter(t => !cardTags.has(t.toLowerCase()));
    if (missingTags.length > 0) {
      const joined = missingTags.map(t => `"${t}"`).join(', ');
      reasons.push(created ? `it does not have tag ${joined}` : `it no longer has tag ${joined}`);
    }
  }

  if (state.flag === 'any' && card.flag <= 0) {
    reasons.push(created ? 'it is unflagged' : 'its flag was cleared');
  } else if (state.flag === 'none' && card.flag !== 0) {
    reasons.push(created ? 'it has a flag' : 'it now has a flag');
  } else if (/^[1-4]$/.test(state.flag) && String(card.flag) !== state.flag) {
    reasons.push(created ? 'its flag does not match the filter' : 'its flag changed');
  }

  if (state.leech && !card.isLeech) {
    reasons.push(created ? 'it is not a leech' : 'it is no longer marked as a leech');
  }

  if (state.missingTranslation && card.translation.trim().length > 0) {
    reasons.push(created ? 'it has a translation' : 'it now has a translation');
  }

  if (state.exampleState === 'none') {
    if (card.exampleSentenceDisabled) {
      reasons.push(created ? 'examples are turned off on this card' : 'examples are now turned off on this card');
    } else if (card.savedExampleCount > 0) {
      reasons.push(created ? 'it already has a saved example' : 'it now has a saved example');
    }
  } else if (state.exampleState === 'disabled' && !card.exampleSentenceDisabled) {
    reasons.push(created ? 'examples are enabled on this card' : 'examples are now enabled on this card');
  } else if (state.exampleState === 'has_saved') {
    if (card.exampleSentenceDisabled) {
      reasons.push('examples are turned off on this card');
    } else if (card.savedExampleCount === 0) {
      reasons.push('it has no saved example');
    }
  }

  return reasons;
}
