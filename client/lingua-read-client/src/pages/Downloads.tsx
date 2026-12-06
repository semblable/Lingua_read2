import { useContext, useEffect, useRef, useState } from 'react';
import { Alert, Button, ListGroup, Spinner } from 'react-bootstrap';
import { Link, useNavigate, useParams } from 'react-router-dom';
import type { ListImperativeAPI } from 'react-window';
import AudiobookPlayer from '../components/AudiobookPlayer';
import AudioTranscriptView from '../components/reader/AudioTranscriptView';
import { SettingsContext } from '../contexts/SettingsContext';
import { getDownloadedLesson, listDownloadedLessons, removeDownloadedLesson, type DownloadedLesson } from '../utils/offline/audioLessons';
import { findSrtLineIndex } from '../utils/srtParser';
import { normalizeAuthUserId, useAuthStore } from '../utils/store';
import { getScrollBehavior } from '../utils/motion';
import { readOfflineAccount } from '../utils/storage';
import './TextDisplay.css';

function DownloadedPlayer({ lesson, src }: { lesson: DownloadedLesson; src: string }) {
  const { settings } = useContext(SettingsContext);
  const [isMobile, setIsMobile] = useState(() => window.matchMedia('(max-width: 768px)').matches);
  const player = useRef<{ seek: (time: number) => void }>(null);
  const textContentRef = useRef<HTMLDivElement>(null);
  const readingContainerRef = useRef<HTMLDivElement>(null);
  const listRef = useRef<ListImperativeAPI>(null);
  const [time, setTime] = useState(0);
  const [playing, setPlaying] = useState(false);
  const lineIndex = findSrtLineIndex(lesson.transcript, time);
  const line = lesson.transcript[lineIndex];
  useEffect(() => {
    const query = window.matchMedia('(max-width: 768px)');
    const change = (event: MediaQueryListEvent) => setIsMobile(event.matches);
    query.addEventListener('change', change);
    return () => query.removeEventListener('change', change);
  }, []);
  useEffect(() => {
    if (!line) return;
    if (isMobile) {
      const cue = document.getElementById(`srt-line-${line.id}`);
      const bounds = cue?.getBoundingClientRect();
      if (bounds && (bounds.top < 0 || bounds.bottom > window.innerHeight)) {
        cue?.scrollIntoView({ block: 'center', behavior: getScrollBehavior() });
      }
    } else {
      listRef.current?.scrollToRow({ index: lineIndex, align: 'center' });
    }
  }, [isMobile, line, lineIndex]);

  return (
    <>
      <div className="lesson-audio-bar theme-aware-audio-player-container">
        <AudiobookPlayer ref={player} type="lesson" audioSrc={src} textId={lesson.textId} downloadedLesson={lesson}
          onTimeUpdate={setTime} onPlaybackStateChange={setPlaying} />
      </div>
      {lesson.transcript.length > 0 && (
        <section className="mt-3" ref={readingContainerRef} aria-labelledby="downloaded-transcript">
          <h2 className="h5" id="downloaded-transcript">Transcript</h2>
          <AudioTranscriptView
            isMobile={isMobile}
            srtLines={lesson.transcript}
            currentSrtLineId={line?.id ?? null}
            isAudioPlaying={playing}
            getFontStyling={lineHeight => ({ lineHeight, fontSize: settings.textSize })}
            handleLineClick={startTime => player.current?.seek(startTime)}
            handleWordSelection={() => {}}
            processTextContent={text => text}
            globalSettings={settings}
            mobileReadingConfig={{ lineSpacing: settings.lineSpacing, blockPadding: 0 }}
            textContentRef={textContentRef}
            readingContainerRef={readingContainerRef}
            listRef={listRef}
            languageCode={lesson.languageCode}
          />
        </section>
      )}
    </>
  );
}

function DownloadsContent({ owner }: { owner: string }) {
  const { textId } = useParams();
  const navigate = useNavigate();
  const [result, setResult] = useState<{
    lessons: DownloadedLesson[];
    src?: string;
    error?: string;
  } | null>(null);
  const [removing, setRemoving] = useState<number | null>(null);
  const [removeError, setRemoveError] = useState('');

  useEffect(() => {
    let current = true;
    let url: string | undefined;
    const load = async () => {
      try {
        if (!textId) {
          const lessons = await listDownloadedLessons(owner);
          if (current) setResult({ lessons: lessons.sort((a, b) => b.savedAt - a.savedAt) });
          return;
        }
        const parsedId = Number(textId);
        if (!Number.isSafeInteger(parsedId) || parsedId <= 0) {
          setResult({ lessons: [], error: 'This lesson is unavailable in your downloads.' });
          return;
        }
        const lesson = await getDownloadedLesson(owner, parsedId);
        if (!current) return;
        if (!lesson) {
          setResult({ lessons: [], error: 'This lesson is unavailable in your downloads.' });
          return;
        }
        url = URL.createObjectURL(lesson.audio);
        setResult({ lessons: [lesson], src: url });
      } catch {
        if (current) setResult({ lessons: [], error: 'Could not open download storage on this device.' });
      }
    };
    void load();
    return () => {
      current = false;
      if (url) URL.revokeObjectURL(url);
    };
  }, [owner, textId]);

  const remove = async (lesson: DownloadedLesson) => {
    setRemoveError('');
    setRemoving(lesson.textId);
    try {
      await removeDownloadedLesson(owner, lesson.textId);
      if (textId) navigate('/downloads', { replace: true });
      else setResult(previous => previous && ({ lessons: previous.lessons.filter(item => item.textId !== lesson.textId) }));
    } catch {
      setRemoveError('Could not remove the download. Try again.');
    } finally {
      setRemoving(null);
    }
  };

  const lesson = textId && result?.lessons[0];
  const removeButton = (item: DownloadedLesson) => (
    <Button size="sm" variant="outline-danger" disabled={removing !== null}
      aria-label={`Remove download for ${item.title}`} onClick={() => void remove(item)}>
      Remove download
    </Button>
  );

  return (
    <main className="container app-content-width py-3">
      {textId && <Link to="/downloads" className="d-inline-block mb-2">Back to Downloads</Link>}
      <h1 className="h3">{lesson ? lesson.title : 'Downloads'}</h1>
      {removeError && <Alert variant="danger">{removeError}</Alert>}
      {result?.error && <Alert variant="warning">{result.error}</Alert>}
      {!result ? <Spinner animation="border" role="status"><span className="visually-hidden">Loading downloads</span></Spinner> :
        lesson && result.src ? (
          <>
            <div className="d-flex align-items-center gap-2 flex-wrap mb-3">
              {lesson.languageName && <span className="text-muted">{lesson.languageName}</span>}
              {removeButton(lesson)}
            </div>
            <DownloadedPlayer lesson={lesson} src={result.src} />
          </>
        ) : !textId && (
          result.lessons.length ? (
            <ListGroup>
              {result.lessons.map(item => (
                <ListGroup.Item key={item.textId} className="d-flex align-items-center justify-content-between gap-2 flex-wrap">
                  <div>
                    <Link to={`/downloads/${item.textId}`}>{item.title}</Link>
                    {item.languageName && <div className="small text-muted">{item.languageName}</div>}
                  </div>
                  {removeButton(item)}
                </ListGroup.Item>
              ))}
            </ListGroup>
          ) : !result.error && <p>No downloaded lessons yet. Open an audio lesson while connected and choose Download for offline.</p>
        )}
    </main>
  );
}

export default function Downloads() {
  const owner = useAuthStore(state => normalizeAuthUserId(state.user?.id));
  const { textId } = useParams();
  return owner && readOfflineAccount()?.id === owner
    ? <DownloadsContent key={`${owner}:${textId ?? ''}`} owner={owner} />
    : <main className="container app-content-width py-3"><h1 className="h3">Downloads</h1><p>Sign in to open downloads.</p></main>;
}
