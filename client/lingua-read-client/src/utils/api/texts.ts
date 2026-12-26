import { accountHeaders, checkSessionResponse, isMultiUser, withAccountAbort } from '../accountSession';
import { fetchApi, uploadWithProgress, API_URL, ApiError, handleUnauthorized } from './client';
import type { FetchApiOptions, UploadProgressCallback } from './client';
import type { ResponseOf } from '../fetchApi';
import { fetchAccountStudyResponse } from '../offline/accountReads';

export type Text = ResponseOf<'/api/Texts/{id}', 'get'> & { studyRevision?: string; segmentationProfile?: string | null };
export type TextsList = ResponseOf<'/api/Texts', 'get'>;
export type RecentTexts = ResponseOf<'/api/Texts/recent', 'get'>;

// Swagger spec for word-linking-status endpoint has no response body schema
// ({ content?: never }), so ResponseOf<> resolves to void. The endpoint
// actually returns { wordLinkingStatus?: string } at runtime. Same shape as
// the audiobook progress endpoints — see audiobook.ts.
export type WordLinkingStatus = { wordLinkingStatus?: string } | null;

export const getTexts = ({ liveCoverage = false }: { liveCoverage?: boolean } = {}): Promise<TextsList> => {
  return fetchApi<TextsList>(liveCoverage ? '/texts?liveCoverage=true' : '/texts');
};

export const getText = (textId: number | string, options?: FetchApiOptions): Promise<Text> => {
  return options ? fetchApi<Text>(`/texts/${textId}`, options) : fetchApi<Text>(`/texts/${textId}`);
};

export const getTextSrt = async (textId: number | string, signal?: AbortSignal): Promise<string> => {
  const endpoint = `/texts/${textId}/srt`;
  const request = withAccountAbort(signal);
  try {
    const response = await fetchAccountStudyResponse(endpoint, noStore => fetch(API_URL + endpoint, {
      headers: { 'X-Requested-With': 'XMLHttpRequest', ...accountHeaders() },
      credentials: 'include',
      ...(request.signal ? { signal: request.signal } : {}),
      ...(noStore ? { cache: 'no-store' as const } : {}),
      mode: 'cors'
    }), 'text').catch(error => {
      if (error instanceof TypeError && !request.signal?.aborted && isMultiUser()) {
        window.dispatchEvent(new Event('linguaread:unavailable'));
      }
      throw error;
    });
    if (response.status === 502 || response.status === 504) {
      if (isMultiUser()) window.dispatchEvent(new Event('linguaread:unavailable'));
    }
    const body = response.status === 409 && typeof response.json === 'function'
      ? await response.json().catch(() => undefined)
      : undefined;
    checkSessionResponse(response.status, body);
    if (response.status === 401) {
      handleUnauthorized();
      throw new Error('Authentication required');
    }
    if (!response.ok) throw new ApiError(`HTTP error! Status: ${response.status}`, response.status, body);
    const text = await response.text();
    checkSessionResponse(response.status);
    return text;
  } finally {
    request.release();
  }
};

export const getWordLinkingStatus = (textId: number | string): Promise<WordLinkingStatus> => {
  return fetchApi<WordLinkingStatus>(`/texts/${textId}/word-linking-status`, { suppressAuthRedirect: true, background: true });
};

export const getRecentTexts = (): Promise<RecentTexts> => {
  return fetchApi<RecentTexts>('/texts/recent');
};

export const createText = (
  title: string,
  content: string,
  languageId: number | string,
  tag: string | null = null,
  folderId: number | null = null,
  segmentationProfile: string | null = null
): Promise<Text> => {
  const payload: Record<string, unknown> = { title, content, languageId };
  if (segmentationProfile) payload.segmentationProfile = segmentationProfile;
  if (tag) {
    payload.tag = tag;
  }
  if (folderId) {
    payload.folderId = folderId;
  }
  return fetchApi<Text>('/texts', {
    method: 'POST',
    body: JSON.stringify(payload)
  });
};

// XHR-based uploader so the caller can show progress
export const createAudioLesson = async (
  title: string,
  languageId: number | string,
  audioFile: File,
  srtFile: File,
  tag: string | null = null,
  onProgress: UploadProgressCallback | null = null,
  folderId: number | null = null,
  segmentationProfile: string | null = null
): Promise<unknown> => {
  const endpoint = '/texts/audio';

  try {
    const formData = new FormData();
    formData.append('title', title);
    formData.append('languageId', String(languageId));
    formData.append('audioFile', audioFile);
    formData.append('srtFile', srtFile);
    if (tag) {
      formData.append('tag', tag);
    }
    if (folderId) {
      formData.append('folderId', String(folderId));
    }
    if (segmentationProfile) {
      formData.append('segmentationProfile', segmentationProfile);
    }

    return await uploadWithProgress(endpoint, formData, onProgress);
  } catch (error) {
    console.error('[API Error] Failed to create audio lesson:', error);
    throw error;
  }
};

export type UpdateTextInput = { title?: string; content?: string; tag?: string | null };

export const updateText = (
  textId: number | string,
  { title, content, tag }: UpdateTextInput
): Promise<Text> => {
  return fetchApi<Text>(`/texts/${textId}`, {
    method: 'PUT',
    body: JSON.stringify({ title, content, tag })
  });
};

export const deleteText = (textId: number | string): Promise<unknown> => {
  return fetchApi(`/texts/${textId}`, {
    method: 'DELETE'
  });
};

// Marks a text as completed and logs activity
export const completeText = (textId: number | string): Promise<unknown> => {
  return fetchApi(`/texts/${textId}/complete`, {
    method: 'PUT'
  });
};
