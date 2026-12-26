import React, { useEffect, useRef, useState } from 'react';
import { accountHeaders, checkSessionResponse, isMultiUser, withAccountAbort } from '../utils/accountSession';

const SAFE_IMAGE_TYPES = new Set(['image/jpeg', 'image/png', 'image/gif', 'image/webp', 'image/avif', 'image/bmp']);

// Native img requests cannot send the context header. Only load a protected
// resource from the current origin and retain it for the mounted image.
export function StudyImage({ src, alt, ...props }: React.ImgHTMLAttributes<HTMLImageElement>) {
  const [asset, setAsset] = useState<{ path: string; url: string }>();
  const onErrorRef = useRef(props.onError);
  useEffect(() => {
    onErrorRef.current = props.onError;
  }, [props.onError]);
  useEffect(() => {
    if (!isMultiUser() || !src) return;
    const reportError = () => onErrorRef.current?.({} as React.SyntheticEvent<HTMLImageElement>);
    let url: URL;
    try { url = new URL(src, location.origin); } catch { reportError(); return; }
    if (url.origin !== location.origin || (!url.pathname.startsWith('/epub_assets/') && !url.pathname.startsWith('/hardcover-covers/'))) {
      reportError();
      return;
    }
    let objectUrl: string | undefined;
    const controller = new AbortController();
    const request = withAccountAbort(controller.signal);
    void (async () => {
      try {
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
        const mime = response.headers.get('Content-Type')?.split(';')[0].trim().toLowerCase() ?? '';
        if (!response.ok || !SAFE_IMAGE_TYPES.has(mime)) {
          reportError();
          return;
        }
        const blob = await response.blob();
        if (request.signal?.aborted) return;
        checkSessionResponse(response.status);
        objectUrl = URL.createObjectURL(blob);
        setAsset({ path: src, url: objectUrl });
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
  }, [src]);
  const source = isMultiUser() ? asset && asset.path === src ? asset.url : undefined : src;
  return <img {...props} alt={alt} src={source} />;
}
