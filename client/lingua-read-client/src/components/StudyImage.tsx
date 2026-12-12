import React, { useEffect, useState } from 'react';
import { accountHeaders, checkSessionResponse, isMultiUser } from '../utils/accountSession';

// Native img requests cannot send the context header. Only load an EPUB
// resource from the current origin and retain it for the mounted image.
export function StudyImage({ src, alt, ...props }: React.ImgHTMLAttributes<HTMLImageElement>) {
  const [asset, setAsset] = useState<{ path: string; url: string }>();
  useEffect(() => {
    if (!isMultiUser() || !src) return;
    let url: URL;
    try { url = new URL(src, location.origin); } catch { return; }
    if (url.origin !== location.origin || !url.pathname.startsWith('/epub_assets/')) return;
    let objectUrl: string | undefined;
    const controller = new AbortController();
    void fetch(url, { credentials: 'same-origin', headers: accountHeaders(), cache: 'no-store',
      redirect: 'error', signal: controller.signal }).then(async response => {
        checkSessionResponse(response.status);
        if (!response.ok || !response.headers.get('Content-Type')?.startsWith('image/')) return;
        const blob = await response.blob();
        if (controller.signal.aborted) return;
        objectUrl = URL.createObjectURL(blob);
        setAsset({ path: src, url: objectUrl });
      }).catch(() => { /* Keep alt text available for unavailable images. */ });
    return () => {
      controller.abort();
      if (objectUrl) URL.revokeObjectURL(objectUrl);
    };
  }, [src]);
  const source = isMultiUser() ? asset && asset.path === src ? asset.url : undefined : src;
  return <img {...props} alt={alt} src={source} />;
}
