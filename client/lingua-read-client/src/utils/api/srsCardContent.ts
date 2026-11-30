import { fetchApi } from './client';
import type { RequestBodyOf, ResponseOf } from '../fetchApi';

export type SrsCardExampleOptions = ResponseOf<'/api/Srs/cards/{cardId}/examples', 'get'>;
export type SrsExampleSuggestion = ResponseOf<'/api/Srs/cards/{cardId}/examples/generate', 'post'>[number];
export type SrsCardContent = ResponseOf<'/api/Srs/cards/{cardId}/content', 'put'>;
export type SrsCardContentUpdate = RequestBodyOf<'/api/Srs/cards/{cardId}/content', 'put'>;

export const getSrsCardExamples = (cardId: number, includeTexts: boolean, signal?: AbortSignal) =>
  fetchApi<SrsCardExampleOptions>(`/srs/cards/${cardId}/examples?includeTexts=${includeTexts}`, { signal });

export const generateSrsCardExamples = (
  cardId: number, request: RequestBodyOf<'/api/Srs/cards/{cardId}/examples/generate', 'post'>
) =>
  fetchApi<SrsExampleSuggestion[]>(`/srs/cards/${cardId}/examples/generate`, {
    method: 'POST',
    body: JSON.stringify(request),
  });

export const saveSrsCardContent = (cardId: number, update: SrsCardContentUpdate) =>
  fetchApi<SrsCardContent>(`/srs/cards/${cardId}/content`, {
    method: 'PUT',
    body: JSON.stringify(update),
  });
