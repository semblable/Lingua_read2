import { test as base, expect } from '@playwright/test';
import type { SrsDeckCardRow, SrsDeckSummary, SrsCardInfo } from '../src/utils/api/srs';
import type { SrsCardPreview } from '../src/utils/api/srsCardContent';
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
  getWriteCount: () => number;
  resetWriteCount: () => void;
};

export const test = base.extend<{ harness: DeckBrowserHarness }>({
  harness: async ({ page, context, baseURL }, runFixture) => {
    const cards = createInitialCards();
    const unexpectedRequests: string[] = [];
    const pageErrors: string[] = [];
    let failNextSave = false;
    let writeCount = 0;

    page.on('pageerror', error => pageErrors.push(error.message));

    await page.addInitScript(() => {
      sessionStorage.setItem('browser-test-srs-browser', '1');
    });

    const fixtureLanguages = languages.map(lang => ({ ...lang, dictionaries: [] }));

    const deckSummaries = (): SrsDeckSummary[] =>
      fixtureLanguages.map(lang => {
        const langCards = cards.filter(c => c.languageId === lang.languageId);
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

        let filtered = deckCards.map(c => c.row);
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

        const dueCount = deckCards.filter(c => c.row.isDue && !c.row.isSuspended && !c.row.isBuried).length;
        await route.fulfill({
          json: {
            languageId: lang.languageId,
            languageName: lang.name,
            languageCode: lang.code,
            deckTotalCards: deckCards.length,
            dueCount,
            availableTodayCount: dueCount,
            totalCount,
            page: requestedPage,
            pageSize,
            totalPages,
            availableTags: ['leech', 'literary', 'nature', 'noun'],
            items: pageItems,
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
        const langCards = cards.filter(c => c.languageId === langId);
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
