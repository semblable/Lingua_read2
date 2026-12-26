import React, { useEffect, useRef, useState } from 'react';
import { useOfflineVaultRevision } from '../hooks/useOfflineVaultRevision';
import { accountHeaders, checkSessionResponse, isMultiUser, isOfflineAccountSession, withAccountAbort } from '../utils/accountSession';
import { forgetAccountStudyImage, readAccountStudyImage, rememberAccountStudyImage, studyImageMime } from '../utils/offline/accountImages';
import { captureAccountOffline } from '../utils/offline/accountOffline';

// Native img requests cannot send the context header. Protected images load
// from this origin or the active account's encrypted offline vault.
export function StudyImage({ src, alt, ...props }: React.ImgHTMLAttributes<HTMLImageElement>) {
  const revision = useOfflineVaultRevision();
  const scope = captureAccountOffline();
  const disconnected = isOfflineAccountSession();
  const [asset, setAsset] = useState<{ path: string; url: string; revision: number }>();
  const onErrorRef = useRef(props.onError);
  useEffect(() => {
    onErrorRef.current = props.onError;
  }, [props.onError]);
  useEffect(() => {
    if (!isMultiUser() || !src || (disconnected && !scope)) return;
    const reportError = () => onErrorRef.current?.({} as React.SyntheticEvent<HTMLImageElement>);
    let url: URL;
    try { url = new URL(src, location.origin); } catch { reportError(); return; }
    const epub = url.pathname.startsWith('/epub_assets/');
    if (url.origin !== location.origin || (!epub && !url.pathname.startsWith('/hardcover-covers/'))) {
      reportError();
      return;
    }
    const path = url.pathname + url.search;
    let objectUrl: string | undefined;
    const controller = new AbortController();
    const request = withAccountAbort(controller.signal);
    const loadImage = async () => {
      if (disconnected) return epub && scope ? readAccountStudyImage(scope, path) : undefined;
      const response = await fetch(url, {
        credentials: 'same-origin',
        headers: accountHeaders(),
        cache: 'no-store',
        redirect: 'error',
        signal: request.signal
      });
      const body = response.status === 409 && typeof response.json === 'function'
        ? await response.json().catch(() => undefined)
        : undefined;
      checkSessionResponse(response.status, body);
      const mime = studyImageMime(response.headers.get('Content-Type'));
      if (epub && scope && (response.status === 403 || response.status === 404 || (response.ok && !mime))) {
        await forgetAccountStudyImage(scope, path, controller.signal).catch(() => undefined);
      }
      if (!response.ok || !mime) return;
      const blob = await response.blob();
      if (epub && scope) await rememberAccountStudyImage(scope, path, mime, blob, controller.signal).catch(() => undefined);
      checkSessionResponse(response.status);
      return blob;
    };
    void (async () => {
      try {
        const blob = await loadImage();
        if (request.signal?.aborted) return;
        if (!blob) { reportError(); return; }
        objectUrl = URL.createObjectURL(blob);
        setAsset({ path: src, url: objectUrl, revision });
      } catch {
        /* Keep alt text available for unavailable images. */
        if (!request.signal?.aborted) reportError();
      } finally {
        request.release();
      }
    })();
    return () => {
      controller.abort();
      if (objectUrl) URL.revokeObjectURL(objectUrl);
    };
  }, [disconnected, revision, scope, src]);
  const source = isMultiUser() ? asset && asset.path === src && asset.revision === revision ? asset.url : undefined : src;
  return <img {...props} alt={alt} src={source} />;
}
