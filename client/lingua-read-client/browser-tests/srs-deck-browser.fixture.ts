import { test as base, expect } from '@playwright/test';
import type { SrsDeckCardRow, SrsDeckSummary, SrsCardInfo } from '../src/utils/api/srs';
import type { SrsCardPreview } from '../src/utils/api/srsCardContent';
import type { SrsPracticeRequest, SrsSavedDeckSearch } from '../src/utils/api/srsDeckTools';
import { foldForSearch } from '../src/utils/searchText';
import { audioLesson, dashboard, goalSuggestion, languages, recommendations } from './data';

type MockCardState = {
  row: SrsDeckCardRow;
  languageId: number;
  languageName: string;
  languageCode: string;
  primaryExampleSentence: string | null;
  clozeSentence: string | null;
};

function createInitialCards(): MockCardState[] {
  return [
    {
      languageId: 21,
      languageName: 'Français',
      languageCode: 'fr',
      primaryExampleSentence: 'Ce paysage est époustouflant.',
      clozeSentence: 'Ce paysage est ___.',
      row: {
        srsCardReviewId: 501,
        wordId: 901,
        term: 'époustouflant',
        translation: 'breathtaking',
        wordStatus: 2,
        stage: 'review',
        isDue: true,
        isBuried: false,
        isSuspended: false,
        suspendReason: null,
        buriedUntil: null,
        nextReviewAt: '2026-11-12T10:00:00Z',
        createdAt: '2026-09-01T08:00:00Z',
        tags: 'leech,literary',
        flag: 1,
        isLeech: true,
        exampleSentenceDisabled: false,
        savedExampleCount: 1,
      },
    },
    {
      languageId: 21,
      languageName: 'Français',
      languageCode: 'fr',
      primaryExampleSentence: 'Elle suit la rivière.',
      clozeSentence: 'Elle suit la ___.',
      row: {
        srsCardReviewId: 502,
        wordId: 902,
        term: 'rivière',
        translation: 'river',
        wordStatus: 2,
        stage: 'learning',
        isDue: false,
        isBuried: true,
        isSuspended: false,
        suspendReason: null,
        buriedUntil: '2026-11-13T04:00:00Z',
        nextReviewAt: '2026-11-12T09:00:00Z',
        createdAt: '2026-09-05T08:00:00Z',
        tags: 'nature',
        flag: 0,
        isLeech: false,
        exampleSentenceDisabled: false,
        savedExampleCount: 1,
      },
    },
    {
      languageId: 21,
      languageName: 'Français',
      languageCode: 'fr',
      primaryExampleSentence: null,
      clozeSentence: null,
      row: {
        srsCardReviewId: 503,
        wordId: 903,
        term: 'silence',
        translation: '',
        wordStatus: 1,
        stage: 'new',
        isDue: true,
        isBuried: false,
        isSuspended: false,
        suspendReason: null,
        buriedUntil: null,
        nextReviewAt: '2026-11-12T11:00:00Z',
        createdAt: '2026-09-10T08:00:00Z',
        tags: null,
        flag: 0,
        isLeech: false,
        exampleSentenceDisabled: false,
        savedExampleCount: 0,
      },
    },
    {
      languageId: 22,
      languageName: 'Español',
      languageCode: 'es',
      primaryExampleSentence: 'El libro está sobre la mesa.',
      clozeSentence: 'El ___ está sobre la mesa.',
      row: {
        srsCardReviewId: 601,
        wordId: 951,
        term: 'libro',
        translation: 'book',
        wordStatus: 3,
        stage: 'review',
        isDue: false,
        isBuried: false,
        isSuspended: false,
        suspendReason: null,
        buriedUntil: null,
        nextReviewAt: '2026-11-20T08:00:00Z',
        createdAt: '2026-09-12T08:00:00Z',
        tags: 'noun',
        flag: 0,
        isLeech: false,
        exampleSentenceDisabled: false,
        savedExampleCount: 1,
      },
    },
  ];
}

export type DeckBrowserHarness = {
  openHome: () => Promise<void>;
  setFailNextSave: (fail: boolean) => void;
  setConflictOnNextUndo: (conflictCardId: number | null) => void;
  getWriteCount: () => number;
  resetWriteCount: () => void;
};

type SavedTermRecord = {
  wordId: number;
  languageId: number;
  term: string;
  translation: string;
  wordStatus: number;
};

type BulkOpSnapshotItem = {
  cardId: number;
  term: string;
  beforeTags: string | null;
  afterTags: string | null;
  beforeIsSuspended: boolean;
  afterIsSuspended: boolean;
  beforeSuspendReason: string | null;
  afterSuspendReason: string | null;
  beforeIsDue: boolean;
};

type BulkOpRecord = {
  operationId: string;
  languageId: number;
  action: string;
  items: BulkOpSnapshotItem[];
  undone: boolean;
};

export const test = base.extend<{ harness: DeckBrowserHarness }>({
  harness: async ({ page, context, baseURL }, runFixture) => {
    const cards = createInitialCards();
    const savedTerms: SavedTermRecord[] = [
      { wordId: 901, languageId: 21, term: 'époustouflant', translation: 'breathtaking', wordStatus: 2 },
      { wordId: 902, languageId: 21, term: 'rivière', translation: 'river', wordStatus: 2 },
      { wordId: 903, languageId: 21, term: 'silence', translation: '', wordStatus: 1 },
      { wordId: 904, languageId: 21, term: 'château', translation: 'castle', wordStatus: 2 },
      { wordId: 905, languageId: 21, term: 'bruit', translation: 'noise', wordStatus: 6 },
      { wordId: 951, languageId: 22, term: 'libro', translation: 'book', wordStatus: 3 },
    ];
    const bulkOps = new Map<string, BulkOpRecord>();
    const savedSearches = new Map<number, SrsSavedDeckSearch[]>();
    let nextSearchId = 1;
    let nextCardId = 700;
    let nextWordId = 1000;
    const unexpectedRequests: string[] = [];
    const pageErrors: string[] = [];
    let failNextSave = false;
    let conflictOnNextUndoCardId: number | null = null;
    let writeCount = 0;

    page.on('pageerror', error => pageErrors.push(error.message));

    await page.addInitScript(() => {
      sessionStorage.setItem('browser-test-srs-browser', '1');
    });

    const fixtureLanguages = languages.map(lang => ({ ...lang, dictionaries: [] }));

    const deckSummaries = (): SrsDeckSummary[] =>
      fixtureLanguages.map(lang => {
        const langCards = cards.filter(c => c.languageId === lang.languageId && !c.row.isRemoved);
        const due = langCards.filter(c => c.row.isDue && !c.row.isSuspended && !c.row.isBuried).length;
        return {
          languageId: lang.languageId,
          languageName: lang.name,
          languageCode: lang.code,
          totalCards: langCards.length,
          dueCount: due,
          availableTodayCount: due,
        };
      });

    const toCardInfo = (c: MockCardState): SrsCardInfo => ({
      srsCardReviewId: c.row.srsCardReviewId,
      wordId: c.row.wordId,
      term: c.row.term,
      translation: c.row.translation,
      languageId: c.languageId,
      languageName: c.languageName,
      wordStatus: c.row.wordStatus,
      state: c.row.stage,
      createdAt: c.row.createdAt,
      firstReviewedAt: '2026-09-02T08:00:00Z',
      lastReviewedAt: '2026-11-10T08:00:00Z',
      nextReviewAt: c.row.nextReviewAt,
      interval: 4,
      repetitions: 3,
      lapses: c.row.isLeech ? 4 : 0,
      stability: 6.5,
      difficulty: 5.2,
      retrievability: 0.9,
      isRemoved: c.row.isRemoved,
      isSuspended: c.row.isSuspended,
      suspendReason: c.row.suspendReason,
      buriedUntil: c.row.buriedUntil,
      flag: c.row.flag,
      tags: c.row.tags,
      phraseCount: c.row.savedExampleCount,
      totalLogCount: 0,
      history: [],
    });

    const toPreview = (c: MockCardState, translationOverride?: string): SrsCardPreview => {
      const cardId = c.row.srsCardReviewId ?? 0;
      const phrase = c.primaryExampleSentence
        ? { srsPhraseId: cardId * 10, sentence: c.primaryExampleSentence, textTitle: 'Lecture' }
        : undefined;
      return {
        srsCardReviewId: cardId,
        wordId: c.row.wordId,
        term: c.row.term,
        translation: translationOverride ?? c.row.translation,
        languageId: c.languageId,
        languageCode: c.languageCode,
        characterSubstitutions: null,
        cardType: 'mixed',
        exampleSentenceDisplay: 'front',
        exampleSentenceDisabled: c.row.exampleSentenceDisabled,
        selectedExamplePhraseId: phrase ? phrase.srsPhraseId : null,
        primaryExamplePhraseId: phrase ? phrase.srsPhraseId : null,
        primaryExample: phrase,
        phrases: phrase ? [phrase] : [],
        clozeSentence: c.row.exampleSentenceDisabled ? null : c.clozeSentence,
        fallsBackToTranslation: !c.row.exampleSentenceDisabled && !c.clozeSentence,
      };
    };

    await context.route('**/*', async route => {
      const request = route.request();
      const url = new URL(request.url());
      if (url.origin !== baseURL) {
        unexpectedRequests.push(`${request.method()} ${url.href}`);
        await route.abort('blockedbyclient');
        return;
      }

      if (!url.pathname.startsWith('/api')) {
        await route.continue();
        return;
      }

      const method = request.method();

      if (method === 'GET' && url.pathname === '/api/languages') {
        await route.fulfill({ json: fixtureLanguages });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/users/dashboard') {
        await route.fulfill({ json: dashboard });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/texts/recent') {
        await route.fulfill({ json: [audioLesson] });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/texts') {
        await route.fulfill({ json: recommendations });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/goals') {
        await route.fulfill({ json: [] });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/goals/suggestions') {
        await route.fulfill({ json: goalSuggestion });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/usersettings') {
        await route.fulfill({ json: { srsCardType: 'mixed', srsExampleSentenceDisplay: 'front', theme: 'light' } });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/srs/forecast') {
        await route.fulfill({ json: [] });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/srs/heatmap') {
        await route.fulfill({ json: [] });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/srs/analytics') {
        await route.fulfill({
          json: {
            retentionByStatus: [],
            gradeDistribution: [],
            totalReviewsLast30Days: 0,
            avgReviewsPerDay: 0,
            cardsMaturedThisWeek: 0,
            leechCards: [],
          },
        });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/srs/decks') {
        await route.fulfill({ json: deckSummaries() });
        return;
      }

      const namedDecksMatch = url.pathname.match(/^\/api\/srs\/decks\/(\d+)\/named$/);
      if (method === 'GET' && namedDecksMatch) {
        const langId = Number(namedDecksMatch[1]);
        await route.fulfill({ json: [{ deckId: 0, name: 'Default',
          totalCards: cards.filter(card => card.languageId === langId && !card.row.isRemoved).length }] });
        return;
      }

      const searchesMatch = url.pathname.match(/^\/api\/srs\/decks\/(\d+)\/searches$/);
      if (searchesMatch && (method === 'GET' || method === 'POST')) {
        const langId = Number(searchesMatch[1]);
        const searches = savedSearches.get(langId) ?? [];
        if (method === 'POST') {
          const search: SrsSavedDeckSearch = { ...request.postDataJSON(), searchId: nextSearchId++ };
          searches.push(search);
          savedSearches.set(langId, searches);
          writeCount++;
          await route.fulfill({ json: search });
        } else await route.fulfill({ json: searches });
        return;
      }

      const practiceMatch = url.pathname.match(/^\/api\/srs\/decks\/(\d+)\/practice$/);
      if (method === 'POST' && practiceMatch) {
        const body = request.postDataJSON() as SrsPracticeRequest;
        const search = foldForSearch(body.filters.search ?? '');
        const matches = cards.filter(card => card.languageId === Number(practiceMatch[1]) &&
          body.filters.availability !== 'removed' && !card.row.isRemoved &&
          !card.row.isSuspended && !card.row.isBuried && foldForSearch(card.row.term).includes(search));
        await route.fulfill({ json: { cardType: 'translation', cards: matches.map(card => card.row) } });
        return;
      }

      const deckCardsMatch = url.pathname.match(/^\/api\/srs\/decks\/(\d+)\/cards$/);
      if (method === 'GET' && deckCardsMatch) {
        const langId = Number(deckCardsMatch[1]);
        const lang = fixtureLanguages.find(l => l.languageId === langId);
        if (!lang) {
          await route.fulfill({ status: 404 });
          return;
        }
        const deckCards = cards.filter(c => c.languageId === langId);
        const search = foldForSearch((url.searchParams.get('search') ?? '').trim());
        const stages = url.searchParams
          .getAll('stage')
          .flatMap(s => s.split(','))
          .map(s => s.trim().toLowerCase())
          .filter(Boolean);
        const tags = url.searchParams
          .getAll('tags')
          .flatMap(t => t.split(','))
          .map(t => t.trim().toLowerCase())
          .filter(Boolean);
        const availability = url.searchParams.get('availability') ?? '';
        const flag = url.searchParams.get('flag') ?? '';
        const leech = url.searchParams.get('leech') === 'true';
        const missingTranslation = url.searchParams.get('missingTranslation') === 'true';
        const exampleState = url.searchParams.get('exampleState') ?? '';
        const sortBy = url.searchParams.get('sortBy') ?? 'next_review_asc';
        const requestedPage = Math.max(1, Number.parseInt(url.searchParams.get('page') ?? '1', 10) || 1);
        const pageSize = Math.min(100, Math.max(1, Number.parseInt(url.searchParams.get('pageSize') ?? '50', 10) || 50));

        const activeCards = deckCards.filter(card => !card.row.isRemoved);
        let filtered = (availability === 'removed' ? deckCards.filter(card => card.row.isRemoved) : activeCards).map(c => c.row);
        if (search) {
          filtered = filtered.filter(
            r => foldForSearch(r.term).includes(search) || foldForSearch(r.translation ?? '').includes(search)
          );
        }
        if (stages.length > 0) {
          filtered = filtered.filter(r => stages.includes((r.stage ?? '').toLowerCase()));
        }
        if (tags.length > 0) {
          filtered = filtered.filter(r => {
            const rowTags = (r.tags ?? '').split(',').map(t => t.trim().toLowerCase()).filter(Boolean);
            return tags.every(t => rowTags.includes(t));
          });
        }
        if (availability === 'due') {
          filtered = filtered.filter(r => r.isDue);
        } else if (availability === 'buried') {
          filtered = filtered.filter(r => r.isBuried);
        } else if (availability === 'suspended') {
          filtered = filtered.filter(r => r.isSuspended);
        }
        if (flag === 'any') {
          filtered = filtered.filter(r => (r.flag ?? 0) > 0);
        } else if (flag === 'none') {
          filtered = filtered.filter(r => (r.flag ?? 0) === 0);
        } else if (/^[1-4]$/.test(flag)) {
          filtered = filtered.filter(r => String(r.flag ?? 0) === flag);
        }
        if (leech) {
          filtered = filtered.filter(r => r.isLeech);
        }
        if (missingTranslation) {
          filtered = filtered.filter(r => !(r.translation ?? '').trim());
        }
        if (exampleState === 'none') {
          filtered = filtered.filter(r => !r.exampleSentenceDisabled && (r.savedExampleCount ?? 0) === 0);
        } else if (exampleState === 'disabled') {
          filtered = filtered.filter(r => r.exampleSentenceDisabled);
        } else if (exampleState === 'has_saved') {
          filtered = filtered.filter(r => !r.exampleSentenceDisabled && (r.savedExampleCount ?? 0) > 0);
        } else if (exampleState === 'no_usable_cloze') {
          filtered = filtered.filter(r => !r.exampleSentenceDisabled && !deckCards.find(c => c.row === r)?.clozeSentence);
        }

        filtered = [...filtered].sort((a, b) => {
          switch (sortBy) {
            case 'term_asc':
              return (a.term ?? '').localeCompare(b.term ?? '') || (a.srsCardReviewId ?? 0) - (b.srsCardReviewId ?? 0);
            case 'term_desc':
              return (b.term ?? '').localeCompare(a.term ?? '') || (a.srsCardReviewId ?? 0) - (b.srsCardReviewId ?? 0);
            case 'created_desc':
              return Date.parse(b.createdAt ?? '') - Date.parse(a.createdAt ?? '') || (a.srsCardReviewId ?? 0) - (b.srsCardReviewId ?? 0);
            case 'created_asc':
              return Date.parse(a.createdAt ?? '') - Date.parse(b.createdAt ?? '') || (a.srsCardReviewId ?? 0) - (b.srsCardReviewId ?? 0);
            case 'next_review_desc':
              return Date.parse(b.nextReviewAt ?? '') - Date.parse(a.nextReviewAt ?? '') || (a.srsCardReviewId ?? 0) - (b.srsCardReviewId ?? 0);
            default:
              return Date.parse(a.nextReviewAt ?? '') - Date.parse(b.nextReviewAt ?? '') || (a.srsCardReviewId ?? 0) - (b.srsCardReviewId ?? 0);
          }
        });

        const totalCount = filtered.length;
        const totalPages = totalCount > 0 ? Math.ceil(totalCount / pageSize) : 0;
        const pageItems = filtered.slice((requestedPage - 1) * pageSize, requestedPage * pageSize);

        const dueCount = activeCards.filter(c => c.row.isDue && !c.row.isSuspended && !c.row.isBuried).length;
        await route.fulfill({
          json: {
            languageId: lang.languageId,
            languageName: lang.name,
            languageCode: lang.code,
            deckTotalCards: activeCards.length,
            dueCount,
            availableTodayCount: dueCount,
            totalCount,
            page: requestedPage,
            pageSize,
            totalPages,
            availableTags: ['leech', 'literary', 'nature', 'noun'],
            items: pageItems.map(row => row.isRemoved ? { ...row, isDue: false } : row),
          },
        });
        return;
      }

      const cardInfoMatch = url.pathname.match(/^\/api\/srs\/cards\/(\d+)\/info$/);
      if (method === 'GET' && cardInfoMatch) {
        const id = Number(cardInfoMatch[1]);
        const card = cards.find(c => c.row.srsCardReviewId === id);
        if (!card) {
          await route.fulfill({ status: 404 });
          return;
        }
        await route.fulfill({ json: toCardInfo(card) });
        return;
      }

      const previewMatch = url.pathname.match(/^\/api\/srs\/cards\/(\d+)\/preview$/);
      if (method === 'POST' && previewMatch) {
        const id = Number(previewMatch[1]);
        const card = cards.find(c => c.row.srsCardReviewId === id);
        if (!card) {
          await route.fulfill({ status: 404 });
          return;
        }
        const body = request.postDataJSON() as { translation?: string } | null;
        await route.fulfill({ json: toPreview(card, body?.translation) });
        return;
      }

      const examplesMatch = url.pathname.match(/^\/api\/srs\/cards\/(\d+)\/examples$/);
      if (method === 'GET' && examplesMatch) {
        const id = Number(examplesMatch[1]);
        const card = cards.find(c => c.row.srsCardReviewId === id);
        if (!card) {
          await route.fulfill({ status: 404 });
          return;
        }
        await route.fulfill({
          json: {
            translation: card.row.translation ?? '',
            selectedExamplePhraseId: card.primaryExampleSentence ? id * 10 : null,
            exampleSentenceDisabled: card.row.exampleSentenceDisabled,
            saved: card.primaryExampleSentence
              ? [{ srsPhraseId: id * 10, sentence: card.primaryExampleSentence, textTitle: 'Lecture' }]
              : [],
            sources: [],
          },
        });
        return;
      }

      const contentMatch = url.pathname.match(/^\/api\/srs\/cards\/(\d+)\/content$/);
      if (method === 'PUT' && contentMatch) {
        writeCount++;
        if (failNextSave) {
          failNextSave = false;
          await route.fulfill({ status: 503, json: { message: 'Temporary save outage.' } });
          return;
        }
        const id = Number(contentMatch[1]);
        const card = cards.find(c => c.row.srsCardReviewId === id);
        if (!card) {
          await route.fulfill({ status: 404 });
          return;
        }
        const body = request.postDataJSON() as { translation?: string };
        if (body.translation !== undefined) {
          card.row.translation = body.translation;
        }
        await route.fulfill({
          json: {
            translation: card.row.translation ?? '',
            selectedExamplePhraseId: card.primaryExampleSentence ? id * 10 : null,
            primaryExamplePhraseId: card.primaryExampleSentence ? id * 10 : null,
            phrases: card.primaryExampleSentence
              ? [{ srsPhraseId: id * 10, sentence: card.primaryExampleSentence, textTitle: 'Lecture' }]
              : [],
            unknownWordsInPhrase: 0,
            clozeSentence: card.clozeSentence,
          },
        });
        return;
      }

      if (method === 'GET' && /^\/api\/srs\/decks\/\d+\/settings$/.test(url.pathname)) {
        await route.fulfill({ json: {} });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/srs/stats') {
        const langId = Number(url.searchParams.get('languageId') ?? '21');
        const langCards = cards.filter(c => c.languageId === langId && !c.row.isRemoved);
        const dueCount = langCards.filter(c => c.row.isDue).length;
        await route.fulfill({
          json: {
            dueCount,
            reviewableCount: dueCount,
            newCards: 1,
            learningCards: 1,
            youngCards: 1,
            matureCards: 1,
            reviewedToday: 0,
            currentStreak: 2,
            longestStreak: 5,
            retentionRate: 90,
            studiedNewCardsToday: 0,
            maxNewCards: 20,
            studiedReviewsToday: 0,
            maxReviews: 100,
          },
        });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/srs/due') {
        await route.fulfill({ json: [] });
        return;
      }

      if (method === 'GET' && url.pathname === '/api/srs/suspended') {
        await route.fulfill({ json: [] });
        return;
      }

      const termsMatch = url.pathname.match(/^\/api\/srs\/decks\/(\d+)\/terms$/);
      if (method === 'GET' && termsMatch) {
        const langId = Number(termsMatch[1]);
        const search = foldForSearch((url.searchParams.get('search') ?? '').trim());
        const onlyWithoutCard = url.searchParams.get('onlyWithoutCard') === 'true';
        const requestedPage = Math.max(1, Number.parseInt(url.searchParams.get('page') ?? '1', 10) || 1);
        const pageSize = Math.min(50, Math.max(1, Number.parseInt(url.searchParams.get('pageSize') ?? '20', 10) || 20));

        let filtered = savedTerms.filter(t => t.languageId === langId);
        if (search) {
          filtered = filtered.filter(
            t => foldForSearch(t.term).includes(search) || foldForSearch(t.translation).includes(search)
          );
        }
        const items = filtered
          .map(t => {
            const existing = cards.find(c => c.languageId === langId && c.row.wordId === t.wordId);
            return {
              wordId: t.wordId,
              term: t.term,
              translation: t.translation,
              wordStatus: t.wordStatus,
              srsCardReviewId: existing?.row.srsCardReviewId ?? null,
              cardIsRemoved: Boolean(existing?.row.isRemoved),
              isIgnored: t.wordStatus === 6,
            };
          })
          .filter(t => !onlyWithoutCard || t.srsCardReviewId == null);

        const totalCount = items.length;
        const totalPages = totalCount > 0 ? Math.ceil(totalCount / pageSize) : 0;
        const pageItems = items.slice((requestedPage - 1) * pageSize, requestedPage * pageSize);
        await route.fulfill({
          json: {
            languageId: langId,
            totalCount,
            page: requestedPage,
            pageSize,
            totalPages,
            items: pageItems,
          },
        });
        return;
      }

      const createCardMatch = url.pathname.match(/^\/api\/srs\/decks\/(\d+)\/cards$/);
      if (method === 'POST' && createCardMatch) {
        writeCount++;
        const langId = Number(createCardMatch[1]);
        const lang = fixtureLanguages.find(l => l.languageId === langId);
        if (!lang) {
          await route.fulfill({ status: 404 });
          return;
        }
        const body = request.postDataJSON() as {
          wordId?: number | null;
          term?: string | null;
          translation?: string | null;
          wordStatus?: number | null;
          exampleSentence?: string | null;
          tags?: string[] | null;
        };

        if (body.wordId != null) {
          const termRec = savedTerms.find(t => t.languageId === langId && t.wordId === body.wordId);
          if (!termRec) {
            await route.fulfill({ status: 404, json: { message: 'Saved term not found.' } });
            return;
          }
          const existing = cards.find(c => c.languageId === langId && c.row.wordId === termRec.wordId);
          if (existing) {
            await route.fulfill({
              status: 200,
              json: { created: false, alreadyExisted: true, wordCreated: false, card: existing.row },
            });
            return;
          }
          const newId = nextCardId++;
          const newCard: MockCardState = {
            languageId: langId,
            languageName: lang.name,
            languageCode: lang.code,
            primaryExampleSentence: null,
            clozeSentence: null,
            row: {
              srsCardReviewId: newId,
              wordId: termRec.wordId,
              term: termRec.term,
              translation: termRec.translation,
              wordStatus: termRec.wordStatus,
              stage: 'new',
              isDue: true,
              isBuried: false,
              isSuspended: false,
              suspendReason: null,
              buriedUntil: null,
              nextReviewAt: '2026-11-12T11:00:00Z',
              createdAt: '2026-11-12T11:00:00Z',
              tags: body.tags?.length ? body.tags.join(',') : null,
              flag: 0,
              isLeech: false,
              exampleSentenceDisabled: false,
              savedExampleCount: 0,
            },
          };
          cards.push(newCard);
          await route.fulfill({
            status: 201,
            json: { created: true, alreadyExisted: false, wordCreated: false, card: newCard.row },
          });
          return;
        }

        const normalizedTerm = (body.term ?? '').trim().toLowerCase();
        const existingTerm = savedTerms.find(t => t.languageId === langId && t.term.toLowerCase() === normalizedTerm);
        if (existingTerm) {
          const existingCard = cards.find(c => c.languageId === langId && c.row.wordId === existingTerm.wordId);
          if (existingCard) {
            await route.fulfill({
              status: 200,
              json: { created: false, alreadyExisted: true, wordCreated: false, card: existingCard.row },
            });
            return;
          }
        }

        const wordId = existingTerm ? existingTerm.wordId : nextWordId++;
        const wordCreated = !existingTerm;
        if (!existingTerm) {
          savedTerms.push({
            wordId,
            languageId: langId,
            term: normalizedTerm,
            translation: (body.translation ?? '').trim(),
            wordStatus: body.wordStatus ?? 1,
          });
        }
        const sentence = body.exampleSentence?.trim() || null;
        const newId = nextCardId++;
        const newCard: MockCardState = {
          languageId: langId,
          languageName: lang.name,
          languageCode: lang.code,
          primaryExampleSentence: sentence,
          clozeSentence: sentence ? sentence.replace(normalizedTerm, '___') : null,
          row: {
            srsCardReviewId: newId,
            wordId,
            term: normalizedTerm,
            translation: (body.translation ?? existingTerm?.translation ?? '').trim(),
            wordStatus: existingTerm?.wordStatus ?? body.wordStatus ?? 1,
            stage: 'new',
            isDue: true,
            isBuried: false,
            isSuspended: false,
            suspendReason: null,
            buriedUntil: null,
            nextReviewAt: '2026-11-12T11:00:00Z',
            createdAt: '2026-11-12T11:00:00Z',
            tags: body.tags?.length ? body.tags.join(',') : null,
            flag: 0,
            isLeech: false,
            exampleSentenceDisabled: false,
            savedExampleCount: sentence ? 1 : 0,
          },
        };
        cards.push(newCard);
        await route.fulfill({
          status: 201,
          json: { created: true, alreadyExisted: false, wordCreated, card: newCard.row },
        });
        return;
      }

      const bulkMatch = url.pathname.match(/^\/api\/srs\/decks\/(\d+)\/cards\/bulk$/);
      if (method === 'POST' && bulkMatch) {
        writeCount++;
        const langId = Number(bulkMatch[1]);
        const body = request.postDataJSON() as {
          operationId: string;
          action: string;
          cardIds: number[];
          tags?: string[];
        };
        const items: BulkOpSnapshotItem[] = [];
        const skipped: Array<{ srsCardReviewId: number; term: string; reason: string }> = [];

        for (const cardId of body.cardIds) {
          const card = cards.find(c => c.languageId === langId && c.row.srsCardReviewId === cardId);
          if (!card) {
            skipped.push({ srsCardReviewId: cardId, term: `Card #${cardId}`, reason: 'not_found' });
            continue;
          }
          if (body.action === 'remove' || body.action === 'restore') {
            const remove = body.action === 'remove';
            const term = card.row.term ?? '';
            if (Boolean(card.row.isRemoved) === remove) {
              skipped.push({ srsCardReviewId: cardId, term, reason: remove ? 'already_removed' : 'already_restored' });
              continue;
            }
            card.row.isRemoved = remove;
            items.push({
              cardId, term, beforeTags: null, afterTags: null, beforeIsSuspended: false, afterIsSuspended: false,
              beforeSuspendReason: null, afterSuspendReason: null, beforeIsDue: false,
            });
          } else if (body.action === 'add_tags' || body.action === 'remove_tags') {
            const beforeTags = card.row.tags ?? null;
            const current = (beforeTags ?? '').split(',').map(t => t.trim()).filter(Boolean);
            const delta = (body.tags ?? []).map(t => t.trim()).filter(Boolean);
            let nextList: string[];
            if (body.action === 'add_tags') {
              const seen = new Set(current.map(t => t.toLowerCase()));
              nextList = [...current];
              for (const tag of delta) {
                if (!seen.has(tag.toLowerCase())) {
                  seen.add(tag.toLowerCase());
                  nextList.push(tag);
                }
              }
            } else {
              const rem = new Set(delta.map(t => t.toLowerCase()));
              nextList = current.filter(t => !rem.has(t.toLowerCase()));
            }
            const nextTags = nextList.length > 0 ? nextList.join(',') : null;
            if (nextTags === beforeTags) {
              skipped.push({ srsCardReviewId: cardId, term: card.row.term ?? '', reason: 'already_unchanged' });
              continue;
            }
            card.row.tags = nextTags;
            card.row.isLeech = (nextList.some(t => t.toLowerCase() === 'leech')) || (card.row.isSuspended && card.row.suspendReason === 'leech');
            items.push({
              cardId,
              term: card.row.term ?? '',
              beforeTags,
              afterTags: nextTags,
              beforeIsSuspended: Boolean(card.row.isSuspended),
              afterIsSuspended: Boolean(card.row.isSuspended),
              beforeSuspendReason: card.row.suspendReason ?? null,
              afterSuspendReason: card.row.suspendReason ?? null,
              beforeIsDue: Boolean(card.row.isDue),
            });
          } else if (body.action === 'suspend') {
            if (card.row.isSuspended) {
              skipped.push({ srsCardReviewId: cardId, term: card.row.term ?? '', reason: 'already_suspended' });
              continue;
            }
            const beforeSus = Boolean(card.row.isSuspended);
            const beforeReason = card.row.suspendReason ?? null;
            const beforeDue = Boolean(card.row.isDue);
            card.row.isSuspended = true;
            card.row.suspendReason = 'manual';
            card.row.isDue = false;
            items.push({
              cardId,
              term: card.row.term ?? '',
              beforeTags: card.row.tags ?? null,
              afterTags: card.row.tags ?? null,
              beforeIsSuspended: beforeSus,
              afterIsSuspended: true,
              beforeSuspendReason: beforeReason,
              afterSuspendReason: 'manual',
              beforeIsDue: beforeDue,
            });
          } else if (body.action === 'resume') {
            if (!card.row.isSuspended) {
              skipped.push({ srsCardReviewId: cardId, term: card.row.term ?? '', reason: 'already_active' });
              continue;
            }
            const beforeSus = Boolean(card.row.isSuspended);
            const beforeReason = card.row.suspendReason ?? null;
            const beforeDue = Boolean(card.row.isDue);
            card.row.isSuspended = false;
            card.row.suspendReason = null;
            if (!card.row.isBuried && card.row.nextReviewAt && Date.parse(card.row.nextReviewAt) <= Date.parse('2026-11-12T12:00:00Z')) {
              card.row.isDue = true;
            }
            items.push({
              cardId,
              term: card.row.term ?? '',
              beforeTags: card.row.tags ?? null,
              afterTags: card.row.tags ?? null,
              beforeIsSuspended: beforeSus,
              afterIsSuspended: false,
              beforeSuspendReason: beforeReason,
              afterSuspendReason: null,
              beforeIsDue: beforeDue,
            });
          }
        }

        bulkOps.set(body.operationId, {
          operationId: body.operationId,
          languageId: langId,
          action: body.action,
          items,
          undone: false,
        });

        await route.fulfill({
          json: {
            operationId: body.operationId,
            action: body.action,
            requestedCount: body.cardIds.length,
            affectedCount: items.length,
            skippedCount: skipped.length,
            affectedCardIds: items.map(i => i.cardId),
            skipped,
            canUndo: items.length > 0,
            replayed: false,
          },
        });
        return;
      }

      const undoMatch = url.pathname.match(/^\/api\/srs\/decks\/(\d+)\/cards\/bulk\/([^/]+)\/undo$/);
      if (method === 'POST' && undoMatch) {
        writeCount++;
        const langId = Number(undoMatch[1]);
        const opId = decodeURIComponent(undoMatch[2]);
        const op = bulkOps.get(opId);
        if (!op || op.languageId !== langId) {
          await route.fulfill({ status: 404, json: { message: 'Bulk operation not found.' } });
          return;
        }
        const undoneCardIds: number[] = [];
        const conflicts: Array<{ srsCardReviewId: number; term: string; reason: string; message: string }> = [];
        const conflictId = conflictOnNextUndoCardId;
        conflictOnNextUndoCardId = null;

        for (const item of op.items) {
          const card = cards.find(c => c.languageId === langId && c.row.srsCardReviewId === item.cardId);
          if (!card || item.cardId === conflictId) {
            conflicts.push({
              srsCardReviewId: item.cardId,
              term: item.term,
              reason: 'card_modified',
              message: 'This card was modified after the bulk action.',
            });
            continue;
          }
          if (op.action === 'remove' || op.action === 'restore') {
            card.row.isRemoved = op.action === 'restore';
          } else if (op.action === 'add_tags' || op.action === 'remove_tags') {
            card.row.tags = item.beforeTags;
          } else {
            card.row.isSuspended = item.beforeIsSuspended;
            card.row.suspendReason = item.beforeSuspendReason;
            card.row.isDue = item.beforeIsDue;
          }
          undoneCardIds.push(item.cardId);
        }
        op.undone = true;
        await route.fulfill({
          json: {
            operationId: op.operationId,
            action: op.action,
            undoneCount: undoneCardIds.length,
            conflictCount: conflicts.length,
            undoneCardIds,
            conflicts,
            alreadyUndone: false,
          },
        });
        return;
      }

      unexpectedRequests.push(`${method} ${url.href}`);
      await route.abort('blockedbyclient');
    });

    await page.clock.setFixedTime(new Date('2026-11-12T11:00:00Z'));

    await runFixture({
      openHome: async () => {
        await page.goto('/');
        await page.evaluate(() => document.fonts.ready);
      },
      setFailNextSave: fail => {
        failNextSave = fail;
      },
      setConflictOnNextUndo: conflictCardId => {
        conflictOnNextUndoCardId = conflictCardId;
      },
      getWriteCount: () => writeCount,
      resetWriteCount: () => {
        writeCount = 0;
      },
    });

    expect(unexpectedRequests, 'Deck browser fixture must reject unexpected requests').toEqual([]);
    expect(pageErrors, 'Deck browser pages must render without browser errors').toEqual([]);
  },
});

export { expect };
