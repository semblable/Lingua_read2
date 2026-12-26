import { captureAccountOffline, readVaultJson, withVaultLock, writeVaultRecords } from './accountOffline';
import { checkSessionResponse, isMultiUser, isOfflineAccountSession } from '../accountSession';

type Scope = NonNullable<ReturnType<typeof captureAccountOffline>>;
type Entry = { url: string; text?: { id: number; title: string }; savedAt: number };
type Index = { next: number; entries: Record<string, Entry> };
const group = 'study-reads';
const indexId = 'index';
const limit = 100;
const encoder = new TextEncoder();
const encode = (value: unknown) => encoder.encode(JSON.stringify(value));

export function offlineReadPath(endpoint: string): string | undefined {
  if (!endpoint.startsWith('/') || endpoint.startsWith('//')) return;
  const url = new URL(endpoint, 'https://offline.invalid');
  const path = url.pathname.toLowerCase();
  if (!/^\/(?:texts\/\d+(?:\/(?:content|srt|reader-vocabulary|word-linking-status))?|languages(?:\/\d+)?|words\/language\/\d+|books\/\d+|bookmarks\/\d+|activity\/(?:sentenceprogress|audiolessonprogress)\/\d+|srs\/(?:due|decks(?:\/\d+\/settings)?))$/.test(path)) return;
  // Use exact query values and ordering. The server may vary data by any filter.
  return path + url.search;
}

export async function readAccountStudy<T>(scope: Scope, path: string): Promise<T | undefined> {
  return withVaultLock(scope, group, async () => {
    const index = await readVaultJson<Index>(scope, group, indexId);
    const id = Object.keys(index?.entries ?? {}).find(key => index?.entries[key].url === path);
    if (id) return readVaultJson<T>(scope, group, id);
  });
}

export async function rememberAccountStudy(scope: Scope, path: string, value: unknown) {
  const json = JSON.stringify(value);
  if (json === undefined) return;
  const contents = encoder.encode(json);
  if (contents.byteLength > 4_000_000) return;
  await withVaultLock(scope, group, async () => {
    const index = await readVaultJson<Index>(scope, group, indexId) ?? { next: 0, entries: {} };
    const existing = Object.keys(index.entries).find(key => index.entries[key].url === path);
    const id = existing ?? String(++index.next);
    const textId = /^\/texts\/(\d+)$/.exec(path)?.[1];
    const title = (value as { title?: unknown } | null)?.title;
    const text = textId && typeof title === 'string' ? { id: Number(textId), title } : undefined;
    index.entries[id] = { url: path, savedAt: Date.now(), text };
    const entries = Object.entries(index.entries);
    const evicted = entries.sort(([, a], [, b]) => b.savedAt - a.savedAt).slice(limit);
    for (const [stale] of evicted) delete index.entries[stale];
    await writeVaultRecords(scope, group, [[id, contents], [indexId, encode(index)], ...evicted.map(([stale]): [string, undefined] => [stale, undefined])]);
  });
}

export async function forgetAccountStudy(scope: Scope, path: string) {
  await withVaultLock(scope, group, async () => {
    const index = await readVaultJson<Index>(scope, group, indexId);
    const id = Object.keys(index?.entries ?? {}).find(key => index?.entries[key].url === path);
    if (!index || !id) return;
    delete index.entries[id];
    await writeVaultRecords(scope, group, [[id, undefined], [indexId, encode(index)]]);
  });
}

export async function listAccountOfflineTexts() {
  const scope = captureAccountOffline();
  if (!scope) return [];
  return withVaultLock(scope, group, async () => {
    const index = await readVaultJson<Index>(scope, group, indexId);
    return Object.values(index?.entries ?? {}).sort((a, b) => b.savedAt - a.savedAt).flatMap(entry => entry.text ? [entry.text] : []);
  });
}

export async function fetchAccountStudyResponse(endpoint: string, send: (noStore: boolean) => Promise<Response>, format: 'json' | 'text' = 'json') {
  const scope = captureAccountOffline();
  const path = scope && offlineReadPath(endpoint);
  if (isOfflineAccountSession()) {
    const body = scope && path ? await readAccountStudy(scope, path) : undefined;
    if (body === undefined || scope !== captureAccountOffline()) return new Response(null, { status: 404 });
    return new Response(format === 'json' ? JSON.stringify(body) : String(body), {
      headers: { 'Content-Type': format === 'json' ? 'application/json' : 'text/plain' },
    });
  }
  const response = await send(isMultiUser());
  if (!scope || !path || scope !== captureAccountOffline()) return response;
  if (response.status === 403 || response.status === 404) await forgetAccountStudy(scope, path).catch(() => undefined);
  if (response.status === 200) {
    const parsed = response.clone();
    await (format === 'json' ? parsed.json() : parsed.text())
      .then(value => rememberAccountStudy(scope, path, value)).catch(() => undefined);
    checkSessionResponse(response.status);
  }
  return response;
}
