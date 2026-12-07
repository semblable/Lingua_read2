import React from 'react';
import { act, render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import '@testing-library/jest-dom';
import SrsAnswerTools from '../components/srs/SrsAnswerTools';
import SrsCardEditor from '../components/srs/SrsCardEditor';
import { appendTranslation, leadingGloss, selectWiktionaryCandidates } from '../components/srs/srsRetranslation';
import { ApiError } from '../utils/api/client';
import { buildTermDictionaryLinks } from '../utils/dictionaries';
import { getWordDefinition, translateText } from '../utils/api/translation';
import {
  generateSrsCardTranslations,
  getSrsCardExamples,
  saveSrsCardContent,
} from '../utils/api/srsCardContent';

vi.mock('../utils/api/translation', () => ({
  translateText: vi.fn(),
  getWordDefinition: vi.fn(),
}));

vi.mock('../utils/api/srsCardContent', () => ({
  getSrsCardExamples: vi.fn(),
  generateSrsCardExamples: vi.fn(),
  generateSrsCardTranslations: vi.fn(),
  saveSrsCardContent: vi.fn(),
}));

const mockedTranslateText = vi.mocked(translateText);
const mockedGetWordDefinition = vi.mocked(getWordDefinition);
const mockedGenerateSrsCardTranslations = vi.mocked(generateSrsCardTranslations);
const mockedGetSrsCardExamples = vi.mocked(getSrsCardExamples);
const mockedSaveSrsCardContent = vi.mocked(saveSrsCardContent);

describe('SrsAnswerTools, SrsCardEditor & helpers', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockedTranslateText.mockResolvedValue({ translatedText: 'candles' });
    mockedGetWordDefinition.mockResolvedValue({
      term: 'velas',
      sourceLanguageCode: 'pt',
      entries: [
        { partOfSpeech: 'Noun', senses: ['candles', 'sails', 'vigil'] }
      ]
    });
    mockedGenerateSrsCardTranslations.mockResolvedValue(['candles', 'sails', 'night watch']);
    mockedSaveSrsCardContent.mockResolvedValue({
      translation: 'candles, sails',
      selectedExamplePhraseId: null,
      primaryExamplePhraseId: null,
      phrases: [],
      unknownWordsInPhrase: 0,
      clozeSentence: null
    });
    mockedGetSrsCardExamples.mockResolvedValue({
      translation: 'candles',
      selectedExamplePhraseId: null,
      exampleSentenceDisabled: false,
      saved: [],
      sources: []
    });
  });

  it('hides dictionaries when none are configured and renders 1-2 inline with smart host labels', () => {
    const { rerender } = render(
      <SrsAnswerTools
        cardId={1}
        term="juízo final"
        currentTranslation="final judgment"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        dictionaries={[]}
        onTranslationSaved={vi.fn()}
      />
    );

    expect(screen.getByRole('button', { name: /Re-translate/i })).toBeInTheDocument();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();

    rerender(
      <SrsAnswerTools
        cardId={1}
        term="juízo final"
        currentTranslation="final judgment"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        dictionaries={[
          { dictionaryId: 1, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://dicionario.priberam.org/###', sortOrder: 1 },
          { dictionaryId: 2, isActive: true, purpose: 'terms', displayType: 'embedded', urlTemplate: 'https://www.linguee.com/search?query=###', sortOrder: 2 },
          { dictionaryId: 3, isActive: false, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://inactive.example/###', sortOrder: 3 },
        ]}
        onTranslationSaved={vi.fn()}
      />
    );

    const priberam = screen.getByRole('link', { name: /Priberam/i });
    const linguee = screen.getByRole('link', { name: /Linguee/i });
    expect(priberam).toHaveAttribute('href', 'https://dicionario.priberam.org/ju%C3%ADzo%20final');
    expect(linguee).toHaveAttribute('href', 'https://www.linguee.com/search?query=ju%C3%ADzo%20final');
    expect(screen.queryByText(/Inactive/i)).not.toBeInTheDocument();
  });

  it('collapses 3+ dictionaries into a Dictionary dropdown menu', async () => {
    render(
      <SrsAnswerTools
        cardId={1}
        term="velas"
        currentTranslation="candles"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        dictionaries={[
          { dictionaryId: 1, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://dicionario.priberam.org/###', sortOrder: 1 },
          { dictionaryId: 2, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://www.linguee.com/search?query=###', sortOrder: 2 },
          { dictionaryId: 3, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://en.wiktionary.org/wiki/###', sortOrder: 3 },
        ]}
        onTranslationSaved={vi.fn()}
      />
    );

    expect(screen.queryByRole('link')).not.toBeInTheDocument();
    const toggle = screen.getByRole('button', { name: 'Dictionary' });
    fireEvent.click(toggle);

    expect(await screen.findByRole('link', { name: /Priberam/i })).toHaveAttribute('href', 'https://dicionario.priberam.org/velas');
    expect(screen.getByRole('link', { name: /Linguee/i })).toHaveAttribute('href', 'https://www.linguee.com/search?query=velas');
    expect(screen.getByRole('link', { name: /Wiktionary/i })).toHaveAttribute('href', 'https://en.wiktionary.org/wiki/velas');
  });

  it('deduplicates word translator + Wiktionary senses, supports Replace and + Add, and loads AI options on demand', async () => {
    const onTranslationSaved = vi.fn();
    render(
      <SrsAnswerTools
        cardId={2783}
        term="velas"
        currentTranslation="candles"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        wordTranslationProvider="deepl"
        sentenceContext="Acendi as velas."
        onTranslationSaved={onTranslationSaved}
      />
    );

    const trigger = screen.getByRole('button', { name: /Re-translate/i });
    fireEvent.click(trigger);

    await waitFor(() => expect(mockedTranslateText).toHaveBeenCalledWith(
      'velas',
      'pt',
      'EN',
      expect.objectContaining({ sentenceContext: 'Acendi as velas.' })
    ));
    expect(mockedGetWordDefinition).toHaveBeenCalledWith('velas', 'pt', expect.any(Object));

    // "candles" appears once (marked current), "sails" and "vigil" have Replace and + Add
    expect(await screen.findByText('(current)')).toBeInTheDocument();
    expect(screen.getAllByText('candles')).toHaveLength(1);
    expect(screen.getByText('sails')).toBeInTheDocument();
    expect(screen.getByText('vigil')).toBeInTheDocument();

    // Ask AI appends deduplicated AI options on demand with AbortSignal
    fireEvent.click(screen.getByRole('button', { name: 'Ask AI' }));
    await waitFor(() => expect(mockedGenerateSrsCardTranslations).toHaveBeenCalledWith(
      2783,
      { sentenceContext: 'Acendi as velas.' },
      expect.any(AbortSignal)
    ));
    expect(await screen.findByText('night watch')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'AI options loaded' })).toBeDisabled();

    // Click + Add on "sails"
    const addButtons = screen.getAllByRole('button', { name: '+ Add' });
    addButtons[0].focus();
    fireEvent.click(addButtons[0]);

    await waitFor(() => expect(mockedSaveSrsCardContent).toHaveBeenCalledWith(2783, {
      translation: 'candles, sails',
      expectedTranslation: 'candles'
    }));
    expect(onTranslationSaved).toHaveBeenCalled();
    await waitFor(() => expect(trigger).toHaveFocus());
  });

  it('disables Ask AI while initial lookup is pending and handles AI errors cleanly', async () => {
    let resolveInitial!: (value: { translatedText: string }) => void;
    mockedTranslateText.mockImplementationOnce(() => new Promise(resolve => { resolveInitial = resolve; }));
    mockedGenerateSrsCardTranslations.mockRejectedValue(new Error('Configure an AI provider in Settings.'));

    render(
      <SrsAnswerTools
        cardId={2783}
        term="velas"
        currentTranslation="candles"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        onTranslationSaved={vi.fn()}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    expect(screen.getByRole('button', { name: 'Ask AI' })).toBeDisabled();

    resolveInitial({ translatedText: 'candles' });
    await screen.findByText('sails');

    const askAiBtn = screen.getByRole('button', { name: 'Ask AI' });
    expect(askAiBtn).toBeEnabled();
    fireEvent.click(askAiBtn);
    expect(await screen.findByRole('alert')).toHaveTextContent('Configure an AI provider in Settings.');
  });

  it.each([
    { term: 'velas', source: 'pt', target: 'EN', sentence: 'Acendi as velas.', meaning: 'candles' },
    { term: 'velas', source: 'pt', target: 'EN', sentence: 'O barco abriu as velas.', meaning: 'sails' },
    { term: 'Bank', source: 'de', target: 'PL', sentence: 'Wir saßen auf einer Bank.', meaning: 'ławka' },
    { term: 'Bank', source: 'de', target: 'PL', sentence: 'Ich gehe zur Bank.', meaning: 'bank' },
    { term: 'はし', source: 'ja', target: 'EN', sentence: 'はしでご飯を食べた。', meaning: 'chopsticks' },
  ])('shows the contextual provider result for $sentence', async ({ term, source, target, sentence, meaning }) => {
    mockedTranslateText.mockResolvedValueOnce({ translatedText: meaning });
    if (target === 'EN') mockedGetWordDefinition.mockResolvedValueOnce({ term, sourceLanguageCode: source, entries: [] });
    render(<SrsAnswerTools cardId={1} term={term} currentTranslation="" sourceLanguageCode={source}
      targetLanguageCode={target} wordTranslationProvider="deepl" sentenceContext={sentence} onTranslationSaved={vi.fn()} />);

    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    expect(await screen.findByText('Suggested for this sentence')).toBeInTheDocument();
    expect(screen.getByText(sentence)).toBeInTheDocument();
    expect(screen.getByText(meaning)).toBeInTheDocument();
    expect(mockedTranslateText).toHaveBeenCalledWith(term, source, target, { sentenceContext: sentence, signal: expect.any(AbortSignal) });
    expect(mockedSaveSrsCardContent).not.toHaveBeenCalled();
  });

  it.each([
    { provider: 'deepl', sentence: undefined },
    { provider: 'deepl', sentence: '  VELAS  ' },
    { provider: 'google', sentence: 'Acendi as velas.' },
    { provider: 'azure', sentence: 'O barco abriu as velas.' },
  ])('shows ordinary results for $provider without usable contextual support ($sentence)', async ({ provider, sentence }) => {
    render(<SrsAnswerTools cardId={1} term="velas" currentTranslation="" sourceLanguageCode="pt"
      targetLanguageCode="EN" wordTranslationProvider={provider} sentenceContext={sentence} onTranslationSaved={vi.fn()} />);

    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    expect(await screen.findByText('candles')).toBeInTheDocument();
    expect(screen.queryByText('Suggested for this sentence')).not.toBeInTheDocument();
    expect(screen.getAllByText('Noun · Wiktionary')).toHaveLength(2);
  });

  it.each([
    { term: 'vol', source: 'fr', sentence: 'Le vol pour Paris est annulé.', meanings: ['theft', 'flight'], parts: ['Noun', 'Noun'] },
    { term: 'vol', source: 'fr', sentence: 'Le vol du tableau a été découvert.', meanings: ['flight', 'theft'], parts: ['Noun', 'Noun'] },
    { term: 'ferme', source: 'fr', sentence: 'Sa réponse est ferme.', meanings: ['farm', 'firm'], parts: ['Noun', 'Adjective'] },
    { term: 'كَلِمَة', source: 'ar', sentence: 'ألقى كَلِمَة في الاجتماع.', meanings: ['word', 'speech'], parts: ['Noun', 'Noun'] },
  ])('moves only the selected dictionary meaning to the top for $sentence', async ({ term, source, sentence, meanings, parts }) => {
    const [alternative, selected] = meanings;
    const dictionarySenses = meanings.map((text, index) => ({ text, partOfSpeech: parts[index] }));
    mockedGetWordDefinition.mockResolvedValueOnce({
      term, sourceLanguageCode: source, entries: dictionarySenses.map(({ text, partOfSpeech }) => ({ partOfSpeech, senses: [text] }))
    });
    mockedGenerateSrsCardTranslations.mockResolvedValueOnce([selected]);
    render(<SrsAnswerTools cardId={2} term={term} currentTranslation="" sourceLanguageCode={source}
      targetLanguageCode="EN" wordTranslationProvider="wiktionary" sentenceContext={sentence} onTranslationSaved={vi.fn()} />);

    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    await screen.findByText(alternative);
    expect(screen.queryByText('Suggested for this sentence')).not.toBeInTheDocument();
    expect(mockedGenerateSrsCardTranslations).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Ask AI' }));

    expect(await screen.findByText('Suggested for this sentence')).toBeInTheDocument();
    expect(screen.getByText(sentence)).toHaveAttribute('dir', 'auto');
    expect(screen.getByText(selected).compareDocumentPosition(screen.getByText('Other meanings')))
      .toBe(Node.DOCUMENT_POSITION_FOLLOWING);
    expect(screen.getByText(alternative)).toBeInTheDocument();
    expect(within(screen.getByText(selected).parentElement!).getByText(`${parts[1]} · Wiktionary`)).toBeInTheDocument();
    expect(within(screen.getByText(alternative).parentElement!).getByText(`${parts[0]} · Wiktionary`)).toBeInTheDocument();
    expect(mockedGenerateSrsCardTranslations).toHaveBeenCalledWith(2, {
      sentenceContext: sentence,
      dictionarySenses
    }, expect.any(AbortSignal));
    expect(mockedSaveSrsCardContent).not.toHaveBeenCalled();
  });

  it.each([
    { result: [], description: 'ambiguous example' },
    { result: ['a meaning outside the dictionary'], description: 'unlisted meaning' },
  ])('keeps dictionary alternatives after an AI response for $description', async ({ result }) => {
    mockedGenerateSrsCardTranslations.mockResolvedValueOnce(result);
    render(<SrsAnswerTools cardId={3} term="velas" currentTranslation="" sourceLanguageCode="pt"
      targetLanguageCode="EN" wordTranslationProvider="wiktionary" sentenceContext="Vi as velas." onTranslationSaved={vi.fn()} />);

    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    await screen.findByText('candles');
    fireEvent.click(screen.getByRole('button', { name: 'Ask AI' }));

    expect(await screen.findByText('AI found no clear match for this sentence.')).toBeInTheDocument();
    expect(screen.queryByText('Suggested for this sentence')).not.toBeInTheDocument();
    expect(screen.getByText('sails')).toBeInTheDocument();
    expect(screen.queryByText('a meaning outside the dictionary')).not.toBeInTheDocument();
  });

  it('updates the contextual suggestion when the editor changes the example sentence', async () => {
    const firstSentence = 'Acendi as velas.';
    const secondSentence = 'O barco abriu as velas.';
    mockedGetSrsCardExamples.mockResolvedValueOnce({
      translation: 'candles', selectedExamplePhraseId: 19, exampleSentenceDisabled: false, sources: [], saved: [
        { srsPhraseId: 19, sentence: firstSentence }, { srsPhraseId: 20, sentence: secondSentence }
      ]
    });
    mockedTranslateText.mockResolvedValueOnce({ translatedText: 'candles' }).mockResolvedValueOnce({ translatedText: 'sails' });
    render(<SrsCardEditor cardId={4} term="velas" sourceLanguageCode="pt" wordTranslationProvider="deepl"
      onClose={vi.fn()} onSaved={vi.fn()} />);

    fireEvent.click(await screen.findByRole('button', { name: /Re-translate/i }));
    const tray = within(screen.getByTestId('srs-retranslate-tray'));
    expect(await tray.findByText(firstSentence)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('radio', { name: secondSentence }));

    expect(await tray.findByText(secondSentence)).toBeInTheDocument();
    expect(tray.queryByText(firstSentence)).not.toBeInTheDocument();
    fireEvent.click(tray.getAllByRole('button', { name: 'Replace' })[0]);
    expect(screen.getByLabelText('Translation')).toHaveValue('sails');
    expect(mockedSaveSrsCardContent).not.toHaveBeenCalled();
  });

  it('shows and saves the full Wiktionary sense and skips /define for non-English targets', async () => {
    const longSense = 'a'.repeat(140);
    mockedGetWordDefinition.mockResolvedValueOnce({
      term: 'velas',
      sourceLanguageCode: 'pt',
      entries: [{ partOfSpeech: 'Noun', senses: [longSense] }]
    });

    const { rerender } = render(
      <SrsAnswerTools
        cardId={2783}
        term="velas"
        currentTranslation="candles"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        wordTranslationProvider="wiktionary"
        onTranslationSaved={vi.fn()}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    expect(await screen.findByText(longSense)).toBeInTheDocument();
    expect(screen.getByText(/immediately updates the term’s saved translation/)).toBeInTheDocument();
    expect(mockedTranslateText).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Replace' }));
    await waitFor(() => expect(mockedSaveSrsCardContent).toHaveBeenCalledWith(2783, {
      translation: longSense,
      expectedTranslation: 'candles',
    }));

    // Non-English target skips /define
    mockedTranslateText.mockResolvedValue({ translatedText: 'świeczki' });
    rerender(
      <SrsAnswerTools
        key="pl"
        cardId={2784}
        term="velas"
        currentTranslation="свечи"
        sourceLanguageCode="pt"
        targetLanguageCode="PL"
        wordTranslationProvider="deepl"
        onTranslationSaved={vi.fn()}
      />
    );
    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    expect(await screen.findByText('świeczki')).toBeInTheDocument();
    expect(mockedGetWordDefinition).toHaveBeenCalledTimes(1);
  });

  it('identifies English Wiktionary output when the configured target is another language', async () => {
    mockedTranslateText.mockResolvedValueOnce({ translatedText: 'candle; sail' });
    render(
      <SrsAnswerTools
        cardId={2783}
        term="vela"
        currentTranslation="świeca"
        sourceLanguageCode="pt"
        targetLanguageCode="PL"
        wordTranslationProvider="wiktionary"
        onTranslationSaved={vi.fn()}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    expect(await screen.findByText('candle; sail')).toBeInTheDocument();
    expect(screen.getByText('Wiktionary (English)')).toBeInTheDocument();
    expect(mockedGetWordDefinition).not.toHaveBeenCalled();
  });

  it('refreshes translation on 409 Conflict instead of stranding the user', async () => {
    mockedSaveSrsCardContent.mockRejectedValueOnce(new ApiError('Conflict', 409));
    mockedGetSrsCardExamples.mockResolvedValueOnce({
      translation: 'candles, sails',
      selectedExamplePhraseId: null,
      exampleSentenceDisabled: false,
      saved: [],
      sources: []
    });
    const onRefreshTranslation = vi.fn();

    render(
      <SrsAnswerTools
        cardId={2783}
        term="velas"
        currentTranslation="candles"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        onRefreshTranslation={onRefreshTranslation}
        onTranslationSaved={vi.fn()}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    await screen.findByText('sails');
    fireEvent.click(screen.getAllByRole('button', { name: 'Replace' })[0]);

    await waitFor(() => expect(mockedGetSrsCardExamples).toHaveBeenCalledWith(2783, false, expect.any(AbortSignal)));
    expect(onRefreshTranslation).toHaveBeenCalledWith('candles, sails');
    expect(await screen.findByRole('alert')).toHaveTextContent(/refreshed to the latest value/i);
  });

  it('closes SrsRetranslateTray on Escape and restores focus to the trigger', async () => {
    render(
      <SrsAnswerTools
        cardId={2783}
        term="velas"
        currentTranslation="candles"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        onTranslationSaved={vi.fn()}
      />
    );

    const trigger = screen.getByRole('button', { name: /Re-translate/i });
    fireEvent.click(trigger);
    await screen.findByTestId('srs-retranslate-tray');

    fireEvent.keyDown(window, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByTestId('srs-retranslate-tray')).not.toBeInTheDocument());
    expect(trigger).toHaveFocus();
  });

  it('renders Re-translate (draft mode) and DictionaryLookup inside SrsCardEditor', async () => {
    render(
      <SrsCardEditor
        cardId={2783}
        term="velas"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        wordTranslationProvider="deepl"
        dictionaries={[
          { dictionaryId: 1, isActive: true, purpose: 'terms', displayType: 'embedded', urlTemplate: 'https://dicionario.priberam.org/###', sortOrder: 1 }
        ]}
        onClose={vi.fn()}
        onSaved={vi.fn()}
      />
    );

    const textarea = await screen.findByLabelText('Translation');
    expect(textarea).toHaveValue('candles');

    // Configured dictionary shows inside the Edit modal with cleaned label
    expect(screen.getByRole('button', { name: 'Priberam' })).toBeInTheDocument();

    // Re-translate updates the draft textarea without auto-saving
    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    await screen.findByText('sails');
    fireEvent.click(screen.getAllByRole('button', { name: '+ Add' })[0]);

    expect(textarea).toHaveValue('candles, sails');
    expect(mockedSaveSrsCardContent).not.toHaveBeenCalled();
  });

  it('validates appendTranslation with semicolons and trailing separators and buildTermDictionaryLinks edge cases', () => {
    expect(appendTranslation('candles; sails', 'candles')).toBeNull();
    expect(appendTranslation('candles, ', 'sails')).toBe('candles, sails');
    expect(appendTranslation('', 'sails')).toBe('sails');
    expect(appendTranslation('candles; small, thin sails', 'Small, thin sails')).toBeNull();
    const annotated = 'chain (rings (wood, metal), links, or stores); prison';
    expect(appendTranslation(annotated, 'links')).toBe(`${annotated}, links`);
    expect(appendTranslation(annotated, 'Chain (rings (wood, metal), links, or stores)')).toBeNull();

    const links = buildTermDictionaryLinks([
      { dictionaryId: 1, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'javascript:alert(1)//###', sortOrder: 1 },
      { dictionaryId: 2, isActive: true, purpose: 'sentences', displayType: 'new_tab', urlTemplate: 'https://example.com/###', sortOrder: 2 },
      { dictionaryId: 3, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://en.wiktionary.org/wiki/###?q=###', sortOrder: 4 },
      { dictionaryId: 4, isActive: true, purpose: 'terms', displayType: 'embedded', urlTemplate: 'https://dicionario.priberam.org/###', sortOrder: 3 },
    ], '  velas  ');

    expect(links.map(l => ({ label: l.label, href: l.href }))).toEqual([
      { label: 'Priberam', href: 'https://dicionario.priberam.org/velas' },
      { label: 'Wiktionary', href: 'https://en.wiktionary.org/wiki/velas?q=velas' },
    ]);

    const ccSldLinks = buildTermDictionaryLinks([
      { dictionaryId: 10, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://www.dicionario.com.br/###', sortOrder: 1 },
      { dictionaryId: 11, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://m.dict.co.uk/###', sortOrder: 2 },
      { dictionaryId: 12, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://www.dict.org.uk/###', sortOrder: 3 },
    ], '$&');

    expect(ccSldLinks.map(l => ({ label: l.label, href: l.href }))).toEqual([
      { label: 'Dicionario', href: 'https://www.dicionario.com.br/%24%26' },
      { label: 'Dict', href: 'https://m.dict.co.uk/%24%26' },
      { label: 'Dict', href: 'https://www.dict.org.uk/%24%26' },
    ]);
  });

  it('omits stale review context when the loaded card has disabled its example', async () => {
    mockedGetSrsCardExamples.mockResolvedValueOnce({ exampleSentenceDisabled: true, translation: 'candles', saved: [] });
    render(
      <SrsCardEditor
        cardId={2783}
        term="velas"
        currentExampleId={19}
        sentenceContext="Acendi as velas."
        sourceLanguageCode="pt"
        onClose={vi.fn()}
        onSaved={vi.fn()}
      />
    );

    fireEvent.click(await screen.findByRole('button', { name: /Re-translate/i }));
    expect(mockedTranslateText).toHaveBeenCalledWith('velas', 'pt', 'EN', { signal: expect.any(AbortSignal) });
  });

  it('does not call translateText when Wiktionary lookup is empty or fails with 429', async () => {
    mockedGetWordDefinition.mockResolvedValueOnce({ term: 'velas', sourceLanguageCode: 'pt', entries: [] });

    const { rerender } = render(
      <SrsAnswerTools
        cardId={2783}
        term="velas"
        currentTranslation="candles"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        wordTranslationProvider="wiktionary"
        onTranslationSaved={vi.fn()}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    expect(await screen.findByText(/No translations returned/i)).toBeInTheDocument();
    expect(mockedTranslateText).not.toHaveBeenCalled();

    mockedGetWordDefinition.mockRejectedValueOnce(new ApiError('Rate limited', 429));
    rerender(
      <SrsAnswerTools
        key="wikt-429"
        cardId={2784}
        term="casa"
        currentTranslation="house"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        wordTranslationProvider="wiktionary"
        onTranslationSaved={vi.fn()}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Rate limited');
    expect(mockedTranslateText).not.toHaveBeenCalled();
  });

  it('ignores Escape inside SrsRetranslateTray while saving so errors stay visible', async () => {
    let rejectSave!: (err: unknown) => void;
    mockedSaveSrsCardContent.mockImplementationOnce(
      () => new Promise((_, reject) => { rejectSave = reject; })
    );

    render(
      <SrsAnswerTools
        cardId={2783}
        term="velas"
        currentTranslation="candles"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        onTranslationSaved={vi.fn()}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
    await screen.findByText('sails');
    const replaceButton = screen.getAllByRole('button', { name: 'Replace' })[0];
    fireEvent.click(replaceButton);

    const tray = screen.getByTestId('srs-retranslate-tray');
    fireEvent.keyDown(tray, { key: 'Escape' });
    expect(screen.getByTestId('srs-retranslate-tray')).toBeInTheDocument();

    rejectSave(new Error('Network timeout'));
    expect(await screen.findByRole('alert')).toHaveTextContent('Network timeout');
  });

  it('closes only the Re-translate tray on Escape inside SrsCardEditor without closing the modal', async () => {
    const onClose = vi.fn();
    render(
      <SrsCardEditor
        cardId={2783}
        term="velas"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        wordTranslationProvider="deepl"
        onClose={onClose}
        onSaved={vi.fn()}
      />
    );

    const trigger = await screen.findByRole('button', { name: /Re-translate/i });
    fireEvent.click(trigger);
    await screen.findByTestId('srs-retranslate-tray');

    fireEvent.keyDown(window, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByTestId('srs-retranslate-tray')).not.toBeInTheDocument());
    expect(onClose).not.toHaveBeenCalled();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
    expect(trigger).toHaveFocus();
  });

  it('leadingGloss strips parentheticals and takes the first gloss, with fallback when parenthetical-only', () => {
    expect(leadingGloss('prison (place of confinement)')).toBe('prison');
    expect(leadingGloss('(figurative) chain (series of (nested) links); network')).toBe('chain');
    expect(leadingGloss('(archaic)')).toBe('(archaic)');
    expect(leadingGloss('   ')).toBe('');
  });

  it('prioritizes distinct Wiktionary meanings while keeping full explanations and falling back when needed', () => {
    const entries = [
      {
        senses: [
          'prison (place of long-term confinement for those convicted of serious crimes)',
          'chain (series of interconnected rings or links made of metal)',
          'chain (series of interconnected things)',
          'chain (series of stores or businesses with the same brand name)',
          'mountain range (chain of mountains)',
          'network (group of shops under one brand)',
        ],
      },
    ];

    const distinct = selectWiktionaryCandidates(entries, ['chain'], ['chain']);
    expect(distinct.map(item => item.text)).toEqual([
      'prison (place of long-term confinement for those convicted of serious crimes)',
      'mountain range (chain of mountains)',
      'network (group of shops under one brand)',
      'chain (series of interconnected rings or links made of metal)',
    ]);

    const fallbackOnly = selectWiktionaryCandidates([
      {
        senses: [
          'chain (series of interconnected rings or links made of metal)',
          'chain (series of interconnected things)',
          'chain (series of stores or businesses with the same brand name)',
        ],
      },
    ], ['chain'], ['chain']);
    expect(fallbackOnly.map(item => item.text)).toEqual([
      'chain (series of interconnected rings or links made of metal)',
      'chain (series of interconnected things)',
      'chain (series of stores or businesses with the same brand name)',
    ]);
  });

  it('ignores separators inside nested qualifiers when ranking Wiktionary senses', () => {
    const candidates = selectWiktionaryCandidates([
      { senses: ['chain (series of links)', 'network (connected group)', 'prison', 'mountain range'] },
    ], [], ['Chain (links (wood, metal), prison, stores); Network'], 2);

    expect(candidates.map(item => item.text)).toEqual(['prison', 'mountain range']);
  });

  it('distinguishes Reverso lookups and retains labels for unrelated hosts', () => {
    const links = buildTermDictionaryLinks([
      { dictionaryId: 1, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://context.reverso.net/translation/portuguese-english/###', sortOrder: 1 },
      { dictionaryId: 2, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://conjugator.reverso.net/conjugation-portuguese-verb-###.html', sortOrder: 2 },
      { dictionaryId: 3, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://translate.google.com/?text=###', sortOrder: 3 },
      { dictionaryId: 4, isActive: true, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://context.other.example/###', sortOrder: 4 },
    ], 'cadeia');

    expect(links.map(l => l.label)).toEqual(['Reverso Context', 'Reverso Conjugator', 'Google', 'Context']);
  });

  it('blocks data-router navigation when modal SrsCardEditor has unsaved changes and supports Keep editing / Discard changes', async () => {
    const router = createMemoryRouter(
      [
        {
          path: '/srs',
          element: (
            <SrsCardEditor
              cardId={2783}
              term="velas"
              sourceLanguageCode="pt"
              targetLanguageCode="EN"
              onClose={vi.fn()}
              onSaved={vi.fn()}
            />
          ),
        },
        { path: '/other', element: <div>Other route</div> },
      ],
      { initialEntries: ['/srs'] }
    );

    render(<RouterProvider router={router} />);

    const textarea = await screen.findByLabelText('Translation');
    fireEvent.change(textarea, { target: { value: 'dirty candles' } });

    await act(async () => {
      void router.navigate('/other');
    });

    const discardModal = await screen.findByTestId('unsaved-changes-modal');
    expect(within(discardModal).getByText('Unsaved changes')).toBeInTheDocument();
    fireEvent.click(within(discardModal).getByRole('button', { name: 'Keep editing' }));
    await waitFor(() => expect(screen.queryByTestId('unsaved-changes-modal')).not.toBeInTheDocument());
    expect(router.state.location.pathname).toBe('/srs');
    expect(screen.getByLabelText('Translation')).toHaveValue('dirty candles');

    await act(async () => {
      void router.navigate('/other');
    });
    const discardModal2 = await screen.findByTestId('unsaved-changes-modal');
    fireEvent.click(within(discardModal2).getByRole('button', { name: 'Discard changes' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/other'));
    expect(screen.getByText('Other route')).toBeInTheDocument();
  });

  it('treats switching away from auto-selected text-0 and back to text-0 in find-example mode as an unsaved change', async () => {
    const onClose = vi.fn();
    mockedGetSrsCardExamples.mockResolvedValueOnce({
      translation: 'candles',
      selectedExamplePhraseId: null,
      exampleSentenceDisabled: false,
      saved: [],
      sources: [
        { sentence: 'First text sentence.', textId: 1, textTitle: 'Text 1' },
        { sentence: 'Second text sentence.', textId: 2, textTitle: 'Text 2' },
      ],
    });

    render(
      <SrsCardEditor
        cardId={2783}
        term="velas"
        mode="find-example"
        sourceLanguageCode="pt"
        targetLanguageCode="EN"
        onClose={onClose}
        onSaved={vi.fn()}
      />
    );

    const firstRadio = await screen.findByRole('radio', { name: /First text sentence\./ });
    expect(firstRadio).toBeChecked();

    fireEvent.click(screen.getByText(/More matches \(1\)/));
    const secondRadio = screen.getByRole('radio', { name: /Second text sentence\./ });
    fireEvent.click(secondRadio);
    expect(secondRadio).toBeChecked();

    fireEvent.click(firstRadio);
    expect(firstRadio).toBeChecked();

    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByTestId('unsaved-changes-modal')).toBeInTheDocument();
    expect(onClose).not.toHaveBeenCalled();
  });
});
