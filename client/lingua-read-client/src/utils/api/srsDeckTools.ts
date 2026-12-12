import { fetchApi } from './client';
import type { RequestBodyOf, ResponseOf } from '../fetchApi';
import { srsTimeQuery } from '../timezone';
import { invalidateLanguageVocabularyCache } from '../readerLanguageVocabularyCache';

export type SrsNamedDeck = ResponseOf<'/api/Srs/decks/{languageId}/named', 'get'>[number];
export type SrsSavedDeckSearch = ResponseOf<'/api/Srs/decks/{languageId}/searches', 'get'>[number];
type SavedSearchRequest = RequestBodyOf<'/api/Srs/decks/{languageId}/searches', 'post'>;
export type SrsDeckSearchFilters = NonNullable<SavedSearchRequest['filters']>;
export type SrsPracticeRequest = RequestBodyOf<'/api/Srs/decks/{languageId}/practice', 'post'>;
export type SrsPractice = ResponseOf<'/api/Srs/decks/{languageId}/practice', 'post'>;
export type SrsPortableDeck = ResponseOf<'/api/Srs/decks/{languageId}/export', 'get'>;
export type SrsPortableImportRequest = RequestBodyOf<'/api/Srs/decks/{languageId}/import', 'post'>;
export type SrsPortableImport = ResponseOf<'/api/Srs/decks/{languageId}/import', 'post'>;

const deckPath = (languageId: number, path: string) => `/srs/decks/${languageId}/${path}`;

export const getSrsNamedDecks = (languageId: number, signal?: AbortSignal): Promise<SrsNamedDeck[]> =>
  fetchApi(deckPath(languageId, 'named'), { signal });

export const saveSrsNamedDeck = (languageId: number, name: string, deckId?: number): Promise<SrsNamedDeck> =>
  fetchApi(deckPath(languageId, deckId == null ? 'named' : `named/${deckId}`), {
    method: deckId == null ? 'POST' : 'PUT', body: JSON.stringify({ name }),
  });

export const deleteSrsNamedDeck = (languageId: number, deckId: number): Promise<unknown> =>
  fetchApi(deckPath(languageId, `named/${deckId}`), { method: 'DELETE' });

export const getSrsSavedSearches = (languageId: number, signal?: AbortSignal): Promise<SrsSavedDeckSearch[]> =>
  fetchApi(deckPath(languageId, 'searches'), { signal });

export const saveSrsSavedSearch = (languageId: number, body: SavedSearchRequest, searchId?: number): Promise<SrsSavedDeckSearch> =>
  fetchApi(deckPath(languageId, searchId == null ? 'searches' : `searches/${searchId}`), {
    method: searchId == null ? 'POST' : 'PUT', body: JSON.stringify(body),
  });

export const deleteSrsSavedSearch = (languageId: number, searchId: number): Promise<unknown> =>
  fetchApi(deckPath(languageId, `searches/${searchId}`), { method: 'DELETE' });

export const getSrsPracticeCards = (languageId: number, body: SrsPracticeRequest, signal?: AbortSignal): Promise<SrsPractice> =>
  fetchApi(deckPath(languageId, `practice?${srsTimeQuery()}`), {
    method: 'POST', body: JSON.stringify(body), signal,
  });

export function exportSrsDeck(languageId: number, deckId: number | null, includeProgress: boolean): Promise<SrsPortableDeck> {
  const params = new URLSearchParams({ includeProgress: String(includeProgress) });
  if (deckId !== null) params.set('deckId', String(deckId));
  return fetchApi(deckPath(languageId, `export?${includeProgress ? srsTimeQuery(params) : params}`));
}

export function previewSrsDeckImport(languageId: number, body: SrsPortableImportRequest): Promise<SrsPortableImport> {
  return fetchApi(deckPath(languageId, 'import/preview'), { method: 'POST', body: JSON.stringify(body) });
}

export async function importSrsDeck(languageId: number, body: SrsPortableImportRequest): Promise<SrsPortableImport> {
  const result = await fetchApi<SrsPortableImport>(deckPath(languageId, 'import'), { method: 'POST', body: JSON.stringify(body) });
  if ((result.additions ?? 0) > 0) invalidateLanguageVocabularyCache(languageId);
  return result;
}
