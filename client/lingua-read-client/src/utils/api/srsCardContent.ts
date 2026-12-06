import { fetchApi } from './client';
import type { RequestBodyOf, ResponseOf } from '../fetchApi';
import { clearLanguageVocabularyCache } from '../readerLanguageVocabularyCache';

export type SrsCardExampleOptions = ResponseOf<'/api/Srs/cards/{cardId}/examples', 'get'>;
export type SrsExampleSuggestion = ResponseOf<'/api/Srs/cards/{cardId}/examples/generate', 'post'>[number];
export type SrsCardContent = ResponseOf<'/api/Srs/cards/{cardId}/content', 'put'>;
export type SrsCardContentUpdate = RequestBodyOf<'/api/Srs/cards/{cardId}/content', 'put'>;
export type SrsCardPreview = ResponseOf<'/api/Srs/cards/{cardId}/preview', 'post'>;
export type SrsCardPreviewRequest = RequestBodyOf<'/api/Srs/cards/{cardId}/preview', 'post'>;

export const getSrsCardExamples = (cardId: number, includeTexts: boolean, signal?: AbortSignal) =>
  fetchApi<SrsCardExampleOptions>(`/srs/cards/${cardId}/examples?includeTexts=${includeTexts}`, { signal });

export const generateSrsCardExamples = (
  cardId: number, request: RequestBodyOf<'/api/Srs/cards/{cardId}/examples/generate', 'post'>
) =>
  fetchApi<SrsExampleSuggestion[]>(`/srs/cards/${cardId}/examples/generate`, {
    method: 'POST',
    body: JSON.stringify(request),
  });

export const generateSrsCardTranslations = (
  cardId: number,
  request: RequestBodyOf<'/api/Srs/cards/{cardId}/translations/generate', 'post'> = {},
  signal?: AbortSignal
) =>
  fetchApi<string[]>(`/srs/cards/${cardId}/translations/generate`, {
    method: 'POST',
    body: JSON.stringify(request),
    signal,
  });

export const previewSrsCard = (
  cardId: number,
  request: SrsCardPreviewRequest = {},
  signal?: AbortSignal
) =>
  fetchApi<SrsCardPreview>(`/srs/cards/${cardId}/preview`, {
    method: 'POST',
    body: JSON.stringify(request),
    signal,
  });

export const saveSrsCardContent = async (cardId: number, update: SrsCardContentUpdate) => {
  const result = await fetchApi<SrsCardContent>(`/srs/cards/${cardId}/content`, {
    method: 'PUT',
    body: JSON.stringify(update),
  });
  if (update.translation !== undefined) {
    clearLanguageVocabularyCache();
  }
  return result;
};
