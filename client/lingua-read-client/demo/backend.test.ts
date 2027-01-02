import { afterEach, describe, expect, it, vi } from 'vitest';
import { createDemoBackend, createDemoFetch, DEMO_API } from './backend';
import { demoSrt, lessons } from './content/fixtures';

const request = (path: string, method = 'GET', body?: unknown) => new Request(`http://localhost${DEMO_API}${path}`, {
  method, ...(body === undefined ? {} : { body: JSON.stringify(body) }),
});

afterEach(() => vi.restoreAllMocks());

describe('static demo boundary', () => {
  it('defaults accessibility preferences compatibly and retains explicit changes in this tab', async () => {
    const backend = createDemoBackend('/Lingua_read2/');
    const initial = await (await backend.respond(request('/usersettings'))).json();
    expect(initial).toMatchObject({ textFont: 'default', textSize: 19, lineSpacing: 1.75, readerContentWidth: 680, readerParagraphIndent: false });
    expect(initial.readerCharacterShortcutsEnabled).toBe(true);
    expect(initial.readerStatusMarkersEnabled).toBe(false);
    expect(initial.srsAutoCreateCards).toBe('always');
    await backend.respond(request('/usersettings', 'PUT', {
      theme: 'high-contrast-dark', readerCharacterShortcutsEnabled: false, readerStatusMarkersEnabled: true,
    }));
    await backend.respond(request('/usersettings', 'PUT', { textSize: 22 }));
    const reloaded = await (await backend.respond(request('/usersettings'))).json();
    expect(reloaded).toMatchObject({
      theme: 'high-contrast-dark', readerCharacterShortcutsEnabled: false, readerStatusMarkersEnabled: true, textSize: 22,
    });
  });

  it('edits fractional totals, rejects stale edits, and preserves whole-pass recording', async () => {
    const backend = createDemoBackend('/');
    const lesson = await (await backend.respond(request('/texts/2'))).json();
    const payload = { clientEventId: 'set-1', sourceRevision: lesson.studyRevision, kind: 'read', count: 2.5, expectedCount: 0 };
    expect((await backend.respond(request('/lesson-study/2/count', 'PUT', payload))).ok).toBe(true);
    expect((await backend.respond(request('/lesson-study/2/count', 'PUT', payload))).ok).toBe(true);
    expect((await backend.respond(request('/lesson-study/2/count', 'PUT', { ...payload, clientEventId: 'stale', count: 0.3 }))).status).toBe(409);
    await backend.respond(request(`/texts/2/complete?clientEventId=read-1&repeat=true&sourceRevision=${lesson.studyRevision}`, 'PUT'));
    expect(await (await backend.respond(request('/lesson-study/2'))).json()).toEqual({ readCount: 3.5, listenCount: 0 });
    expect((await backend.respond(request('/lesson-study/2/count', 'PUT', { ...payload, clientEventId: 'set-2', expectedCount: 3.5, count: 0.3 }))).ok).toBe(true);
    expect(await (await backend.respond(request('/lesson-study/2'))).json()).toEqual({ readCount: 0.3, listenCount: 0 });
  });
  it('records study passes locally, deduplicates retries, and resets counts with the sample', async () => {
    const backend = createDemoBackend('/Lingua_read2/');
    const other = createDemoBackend('/Lingua_read2/');
    const lesson = await (await backend.respond(request('/texts/2'))).json();
    expect(lesson.studyRevision).toHaveLength(64);
    const counts = async (instance = backend) => (await instance.respond(request('/lesson-study/2'))).json();
    expect(await counts()).toEqual({ readCount: 0, listenCount: 0 });
    const read = `/texts/2/complete?clientEventId=read-1&repeat=true&sourceRevision=${lesson.studyRevision}`;
    expect((await backend.respond(request(read, 'PUT'))).ok).toBe(true);
    expect((await backend.respond(request(read, 'PUT'))).ok).toBe(true);
    const listen = { clientEventId: 'listen-1', sourceRevision: lesson.studyRevision, durationSeconds: 60 };
    expect((await backend.respond(request('/lesson-study/2/listen', 'POST', listen))).ok).toBe(true);
    expect((await backend.respond(request('/lesson-study/2/listen', 'POST', listen))).ok).toBe(true);
    expect((await backend.respond(request('/lesson-study/2/listen', 'POST', { ...listen, durationSeconds: 120 }))).status).toBe(409);
    expect((await backend.respond(request('/lesson-study/2/listen', 'POST', { ...listen, clientEventId: 'stale', sourceRevision: 'stale' }))).status).toBe(409);
    await backend.respond(request('/texts/2/complete?skipStats=true', 'PUT'));
    expect(await counts()).toEqual({ readCount: 1, listenCount: 1 });
    expect(await counts(other)).toEqual({ readCount: 0, listenCount: 0 });
    backend.reset();
    expect(await counts()).toEqual({ readCount: 0, listenCount: 0 });
    expect((await backend.respond(request(read, 'PUT'))).ok).toBe(true);
    expect(await counts()).toEqual({ readCount: 1, listenCount: 0 });
  });

  it('keeps reader word edits in this instance and resets them without affecting another visitor', async () => {
    const first = createDemoBackend('/Lingua_read2/');
    const second = createDemoBackend('/Lingua_read2/');
    const word = first.snapshot().words.find(w => w.term === 'río')!;
    await first.respond(request(`/words/${word.wordId}`, 'PUT', { status: 5, translation: 'river' }));
    const reader = await (await first.respond(request('/texts/1'))).json();
    expect(reader.words.find((w: { wordId: number }) => w.wordId === word.wordId).status).toBe(5);
    expect(second.snapshot().words.find(w => w.wordId === word.wordId)?.status).toBe(2);
    first.reset();
    expect(first.snapshot().words.find(w => w.wordId === word.wordId)?.status).toBe(2);
  });

  it('serves audio below the Pages project path with one timestamped cue per transcript segment', async () => {
    const backend = createDemoBackend('/another-repository/');
    const audioLesson = await (await backend.respond(request('/texts/2'))).json();
    expect(audioLesson.audioFilePath).toBe('another-repository/audio/north-wind-and-sun.mp3');
    const srt = await (await backend.respond(request('/texts/2/srt'))).text();
    expect(srt).toBe(demoSrt);
    expect(srt.match(/ --> /g)).toHaveLength(lessons[1].sentences.length);
    for (const sentence of lessons[1].sentences) expect(srt).toContain(sentence);
  });

  it('captures the first example with an existing learning word without inventing scheduling results', async () => {
    const backend = createDemoBackend('/');
    const word = backend.snapshot().words.find(item => item.term === 'río')!;
    await backend.respond(request(`/words/${word.wordId}`, 'PUT', { status: 2, textId: 1, sentence: 'El río es tranquilo.' }));
    await backend.respond(request(`/words/${word.wordId}`, 'PUT', { status: 3, textId: 1, sentence: 'Otro río sigue.' }));
    expect(backend.snapshot().mined).toHaveLength(1);
    expect(backend.snapshot().mined[0]).toMatchObject({ wordId: word.wordId, sentence: 'El río es tranquilo.', textId: 1, textTitle: lessons[0].title });
    expect((await backend.respond(request('/srs/review', 'POST', { grade: 3 }))).status).toBe(501);
    expect((await backend.respond(request('/translation', 'POST', { sourceLanguageCode: 'ES', text: 'not in the sample' }))).status).toBe(422);
    expect((await backend.respond(request('/database/restore', 'POST', {}))).status).toBe(501);
    backend.reset();
    expect(backend.snapshot().mined).toHaveLength(0);
  });

  it('captures examples on new learning words and leaves Known and Ignored words out', async () => {
    const backend = createDemoBackend('/');
    for (const [term, status, sentence] of [['nuevo', 1, 'Un nuevo ejemplo.'], ['conocido', 5, 'Un conocido ejemplo.'], ['nombre', 6, 'Un nombre propio.']] as const) {
      await backend.respond(request('/words', 'POST', { textId: 1, term, status, sentence }));
    }
    expect(backend.snapshot().mined.map(item => item.sentence)).toEqual(['Un nuevo ejemplo.']);
  });

  it('blocks external and real API requests while allowing same-origin sample assets', async () => {
    const native = vi.fn().mockResolvedValue(new Response('asset'));
    const demoFetch = createDemoFetch(createDemoBackend('/Lingua_read2/'), native, 'http://localhost/');
    await expect(demoFetch('https://example.com/api/translation')).rejects.toThrow('cannot call');
    await expect(demoFetch('/api/words')).rejects.toThrow('cannot call');
    const sample = await demoFetch(`${DEMO_API}/texts/1`);
    expect(sample.status).toBe(200);
    expect(native).not.toHaveBeenCalled();
    await demoFetch('/Lingua_read2/audio/north-wind-and-sun.mp3');
    expect(native).toHaveBeenCalledOnce();
  });
});
