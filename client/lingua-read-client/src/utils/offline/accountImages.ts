import { captureAccountOffline, readVaultBytes, readVaultJson, withVaultLock, writeVaultRecords } from './accountOffline';

type Scope = NonNullable<ReturnType<typeof captureAccountOffline>>;
type Entry = { id: string; path: string; mime: string };

const group = 'study-images';
const indexId = 'index';
const maxImages = 16;
const maxImageBytes = 2_000_000;
const encoder = new TextEncoder();
const encode = (entries: Entry[]) => encoder.encode(JSON.stringify(entries));
const safeImageTypes = new Set(['image/jpeg', 'image/png', 'image/gif', 'image/webp', 'image/avif', 'image/bmp']);

export function studyImageMime(contentType: string | null) {
  const mime = contentType?.split(';')[0].trim().toLowerCase();
  return mime && safeImageTypes.has(mime) ? mime : undefined;
}

export async function readAccountStudyImage(scope: Scope, path: string): Promise<Blob | undefined> {
  return withVaultLock(scope, group, async () => {
    const entries = await readVaultJson<Entry[]>(scope, group, indexId);
    const entry = entries?.find(item => item.path === path);
    if (!entry || !safeImageTypes.has(entry.mime)) return;
    const bytes = await readVaultBytes(scope, group, entry.id);
    if (bytes) return new Blob([bytes], { type: entry.mime });
  });
}

export async function rememberAccountStudyImage(scope: Scope, path: string, mime: string, blob: Blob, signal: AbortSignal) {
  if (!safeImageTypes.has(mime) || blob.size === 0 || blob.size > maxImageBytes || signal.aborted) return;
  const bytes = await blob.arrayBuffer();
  await withVaultLock(scope, group, async () => {
    const entries = await readVaultJson<Entry[]>(scope, group, indexId) ?? [];
    const id = entries.find(item => item.path === path)?.id ?? crypto.randomUUID();
    const updated = [{ id, path, mime }, ...entries.filter(item => item.path !== path)];
    await writeVaultRecords(scope, group, [
      [id, bytes],
      [indexId, encode(updated.slice(0, maxImages))],
      ...updated.slice(maxImages).map(({ id: evicted }): [string, undefined] => [evicted, undefined]),
    ], signal);
  });
}

export async function forgetAccountStudyImage(scope: Scope, path: string, signal: AbortSignal) {
  await withVaultLock(scope, group, async () => {
    const entries = await readVaultJson<Entry[]>(scope, group, indexId) ?? [];
    const entry = entries.find(item => item.path === path);
    if (entry) {
      await writeVaultRecords(scope, group, [
        [entry.id, undefined], [indexId, encode(entries.filter(item => item.path !== path))],
      ], signal);
    }
  });
}
