import { useEffect, useRef, useState } from 'react';
import { Button, ProgressBar } from 'react-bootstrap';
import { Link } from 'react-router-dom';
import { ApiError, handleUnauthorized } from '../../utils/api/client';
import { getAudioLessonProgress } from '../../utils/api/audiobook';
import { getTextSrt } from '../../utils/api/texts';
import { getDownloadedLesson, saveDownloadedLesson, type DownloadedLesson } from '../../utils/offline/audioLessons';
import { subscribeOfflineEvent } from '../../utils/offline/events';
import { parseSrtContent } from '../../utils/srtParser';
import { normalizeAuthUserId, useAuthStore, verifySyncSession } from '../../utils/store';
import { checkSessionResponse, isMultiUser } from '../../utils/accountSession';
import { offlineDownloadOwner } from '../../utils/offline/accountOffline';
import { useOfflineVaultRevision } from '../../hooks/useOfflineVaultRevision';
import './DownloadForOfflineButton.css';

type LessonDetails = Pick<DownloadedLesson, 'textId' | 'title' | 'languageName' | 'languageCode' | 'transcript'>;

type DownloadForOfflineButtonProps = {
  lesson: LessonDetails;
  audioSrc: string;
  hasTranscript: boolean;
};

async function downloadAudio(
  url: string,
  signal: AbortSignal,
  onProgress: (received: number, total: number) => void,
): Promise<Blob> {
  const response = await fetch(url, { credentials: 'include', cache: 'no-store', signal });
  if (response.status === 401) {
    handleUnauthorized();
    throw new ApiError('Authentication required', 401);
  }
  if (response.status === 409) {
    const body = await response.json().catch(() => undefined);
    checkSessionResponse(response.status, body);
    throw new ApiError('Session expired', 409, body);
  }
  const type = (response.headers.get('Content-Type') ?? '').trim();
  if (response.status !== 200 || response.headers.has('Content-Range') ||
      !/^(audio\/|application\/(octet-stream|ogg)|video\/mp4)\b/i.test(type)) {
    throw new Error('The server did not send a complete audio file.');
  }

  const encoding = response.headers.get('Content-Encoding')?.trim().toLowerCase();
  const total = !encoding || encoding === 'identity' ? Number(response.headers.get('Content-Length')) || 0 : 0;
  let received = 0;
  const maximum = isMultiUser() ? 128 * 1024 * 1024 : Infinity;
  if (total > maximum) throw new Error('This lesson exceeds the offline download size limit.');
  const body = response.body?.pipeThrough(new TransformStream<Uint8Array, Uint8Array>({
    transform(chunk, controller) {
      received += chunk.byteLength;
      if (received > maximum) throw new Error('This lesson exceeds the offline download size limit.');
      onProgress(received, total);
      controller.enqueue(chunk);
    },
  }));
  const audio = body ? await new Response(body, { headers: { 'Content-Type': type } }).blob() : await response.blob();
  if (!audio.size || audio.size > maximum || (total > 0 && audio.size !== total)) throw new Error('The audio file is incomplete or too large to download.');
  return audio;
}

export default function DownloadForOfflineButton({ lesson, audioSrc, hasTranscript }: DownloadForOfflineButtonProps) {
  const authenticatedOwner = useAuthStore(state => normalizeAuthUserId(state.user?.id));
  const revision = useOfflineVaultRevision();
  const owner = offlineDownloadOwner(authenticatedOwner);
  const offlineAccess = useAuthStore(state => state.offlineAccess);
  const textId = lesson.textId;
  const scopeKey = `${owner ?? ''}:${revision}:${textId}`;
  const [readyKey, setReadyKey] = useState<string | null>(null);
  const [progress, setProgress] = useState<{ received: number; total: number } | null>(null);
  const [errorState, setErrorState] = useState<{ key: string; message: string } | null>(null);
  const ready = Boolean(owner) && readyKey === scopeKey;
  const error = errorState?.key === scopeKey ? errorState.message : '';
  const setError = (message: string) => setErrorState(message ? { key: scopeKey, message } : null);
  const active = useRef<AbortController | null>(null);

  useEffect(() => {
    if (!owner) return;
    let mounted = true;
    const stop = subscribeOfflineEvent('session-ended', () => active.current?.abort());
    getDownloadedLesson(owner, textId).then(
      saved => { if (mounted) setReadyKey(saved ? scopeKey : null); },
      () => { if (mounted) setErrorState({ key: scopeKey, message: 'Download storage is unavailable on this device.' }); },
    );
    return () => {
      mounted = false;
      stop();
      active.current?.abort();
    };
  }, [owner, scopeKey, textId]);

  const begin = async () => {
    if (!owner || active.current) return;
    const controller = new AbortController();
    const { signal } = controller;
    active.current = controller;
    setError('');
    setProgress({ received: 0, total: 0 });
    try {
      if (import.meta.env.PROD) {
        const registration = await navigator.serviceWorker?.getRegistration();
        if (registration?.active?.state !== 'activated') {
          setError('Offline access is still being set up. Wait a moment and try again.');
          return;
        }
      }
      if (!await verifySyncSession()) throw new Error('Reconnect to download this lesson.');
      if (signal.aborted) return;
      const transcript = hasTranscript && !lesson.transcript.length
        ? getTextSrt(textId, signal).then(parseSrtContent).catch(error => {
          if (error instanceof ApiError && error.status === 404) return [];
          throw error;
        })
        : Promise.resolve(lesson.transcript);
      const [audio, cues, savedProgress] = await Promise.all([
        downloadAudio(audioSrc, signal, (received, total) => setProgress({ received, total })),
        transcript,
        getAudioLessonProgress(textId, { signal }).catch(() => null),
      ]);
      const position = savedProgress?.currentPosition;
      const timestamp = Date.parse(savedProgress?.updatedAt ?? '');
      await saveDownloadedLesson({
        ...lesson, owner, audio, transcript: cues, savedAt: Date.now(),
        initialProgress: typeof position === 'number' && Number.isFinite(position) && position >= 0
          ? { position, timestamp: Number.isFinite(timestamp) ? timestamp : 0 }
          : undefined,
      }, signal);
      setReadyKey(scopeKey);
    } catch (error) {
      if (signal.aborted) return;
      if (error instanceof DOMException && error.name === 'QuotaExceededError') {
        setError('There is not enough space to save this lesson. Remove a download and try again.');
      } else {
        setError('Could not save this lesson. Check your connection and device storage, then try again.');
      }
      controller.abort();
    } finally {
      if (active.current === controller) {
        active.current = null;
        setProgress(null);
      }
    }
  };

  if (!owner) return isMultiUser() && !offlineAccess ? <Link to="/settings#settings-offline">Enable offline downloads</Link> : null;
  if (ready) return <Link className="offline-status" to={`/downloads/${textId}`}>
    <i className="bi bi-check-circle-fill" aria-hidden="true" />Available offline
  </Link>;

  if (progress) {
    const percent = progress.total > 0 ? Math.min(100, Math.round(100 * progress.received / progress.total)) : null;
    return (
      <div className="d-flex align-items-center flex-wrap gap-2">
        {percent !== null && <ProgressBar className="flex-grow-1" style={{ minWidth: 90 }} now={percent} aria-label="Audio download progress" />}
        <small role="status">{percent == null ? 'Downloading…' : `Downloading… ${percent}%`}</small>
        <Button size="sm" variant="outline-secondary" onClick={() => active.current?.abort()}>Cancel download</Button>
      </div>
    );
  }

  return (
    <div className="d-flex align-items-center flex-wrap gap-2">
      <Button size="sm" variant="outline-primary" onClick={() => void begin()} disabled={offlineAccess}>
        <i className="bi bi-cloud-download me-1" aria-hidden="true" />Download for offline
      </Button>
      {error && <small className="text-danger" role="alert">{error}</small>}
    </div>
  );
}
