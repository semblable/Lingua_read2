import React, { useEffect, useRef, useState } from 'react';
import { accountHeaders, checkSessionResponse, isMultiUser } from '../utils/accountSession';

// Native img requests cannot send the context header. Only load an EPUB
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
    if (url.origin !== location.origin || !url.pathname.startsWith('/epub_assets/')) {
      reportError();
      return;
    }
    let objectUrl: string | undefined;
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await fetch(url, {
          credentials: 'same-origin',
          headers: accountHeaders(),
          cache: 'no-store',
          redirect: 'error',
          signal: controller.signal
        });
        const body = response.status === 409 && typeof response.json === 'function'
          ? await response.json().catch(() => undefined)
          : undefined;
        checkSessionResponse(response.status, body);
        if (!response.ok || !response.headers.get('Content-Type')?.startsWith('image/')) {
          reportError();
          return;
        }
        const blob = await response.blob();
        if (controller.signal.aborted) return;
        objectUrl = URL.createObjectURL(blob);
        setAsset({ path: src, url: objectUrl });
      } catch {
        /* Keep alt text available for unavailable images. */
        if (!controller.signal.aborted) reportError();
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
