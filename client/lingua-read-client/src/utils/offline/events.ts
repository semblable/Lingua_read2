export type OfflineEvent = 'auth-required' | 'auth-restored' | 'sync-complete' | 'session-ended';
let sessionRevision = 0;
export const offlineSessionRevision = (): number => sessionRevision;
const OFFLINE_EVENTS = new Set<OfflineEvent>(['auth-required', 'auth-restored', 'sync-complete', 'session-ended']);
const channelName = 'lingua-read:offline-events';
const eventName = (type: OfflineEvent) => `${channelName}:${type}`;
const tabId = typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
  ? crypto.randomUUID()
  : `tab-${Math.random().toString(36).slice(2)}`;
const openChannel = (): BroadcastChannel | null => {
  try { return typeof window !== 'undefined' && typeof window.BroadcastChannel === 'function' ? new window.BroadcastChannel(channelName) : null; }
  catch { return null; }
};

type BroadcastPayload = OfflineEvent | { type?: unknown; sender?: unknown };

const channelListeners = new Map<OfflineEvent, Set<() => void>>();
let sharedSubscriberChannel: BroadcastChannel | null = null;
let totalChannelListeners = 0;

function parseBroadcastEvent(data: unknown): OfflineEvent | null {
  if (typeof data === 'string') {
    return OFFLINE_EVENTS.has(data as OfflineEvent) ? (data as OfflineEvent) : null;
  }
  if (typeof data === 'object' && data !== null) {
    const payload = data as Exclude<BroadcastPayload, OfflineEvent>;
    if (payload.sender === tabId) return null;
    if (typeof payload.type === 'string' && OFFLINE_EVENTS.has(payload.type as OfflineEvent)) {
      return payload.type as OfflineEvent;
    }
  }
  return null;
}

function ensureSharedChannel(): void {
  if (sharedSubscriberChannel || totalChannelListeners <= 0) return;
  const channel = openChannel();
  if (!channel) return;
  channel.onmessage = event => {
    const incomingType = parseBroadcastEvent(event.data);
    if (!incomingType) return;
    if (incomingType === 'session-ended') sessionRevision++;
    const listeners = channelListeners.get(incomingType);
    if (!listeners) return;
    for (const entry of [...listeners]) {
      try {
        entry();
      } catch (error) {
        console.error('Offline event listener failed:', error);
      }
    }
  };
  sharedSubscriberChannel = channel;
}

// Broadcast only lifecycle notifications; vocabulary and credentials stay out
// of cross-tab messages. Each reader fetches identities under its own session.
export function notifyOfflineEvent(type: OfflineEvent): void {
  if (type === 'session-ended') sessionRevision++;
  if (typeof window === 'undefined') return;
  window.dispatchEvent(new Event(eventName(type)));
  const channel = openChannel();
  try { channel?.postMessage({ type, sender: tabId }); } catch { /* Local notifications still work. */ }
  finally { channel?.close(); }
}

export function subscribeOfflineEvent(type: OfflineEvent, listener: () => void): () => void {
  if (typeof window === 'undefined') return () => {};
  const handler = () => listener();
  window.addEventListener(eventName(type), handler);
  let listeners = channelListeners.get(type);
  if (!listeners) {
    listeners = new Set();
    channelListeners.set(type, listeners);
  }
  listeners.add(handler);
  totalChannelListeners++;
  ensureSharedChannel();
  return () => {
    window.removeEventListener(eventName(type), handler);
    const currentListeners = channelListeners.get(type);
    if (currentListeners?.delete(handler)) {
      totalChannelListeners--;
    }
    if (currentListeners && currentListeners.size === 0) {
      channelListeners.delete(type);
    }
    if (totalChannelListeners <= 0 && sharedSubscriberChannel) {
      sharedSubscriberChannel.close();
      sharedSubscriberChannel = null;
    }
  };
}

// Per-word replay results stay in this tab. Cross-tab lifecycle events above
// deliberately carry no vocabulary; other readers reconcile through their API.
export type WordReplayResult = {
  op: Extract<import('./syncQueue').StoredPendingOp, { type: 'wordCreate' | 'wordStatusUpdate' }>;
  outcome: 'confirmed' | 'conflict' | 'rejected' | 'retryable';
  result?: unknown;
};

export type ConflictingWord = { wordId: number; term: string; status: number; translation: string; revision?: string };

export function getConflictingWord(error: unknown): ConflictingWord | undefined {
  if (typeof error !== 'object' || error === null ||
    !('status' in error) || error.status !== 409 || !('body' in error)) return undefined;
  const body = error.body;
  if (typeof body !== 'object' || body === null || !('word' in body)) return undefined;
  const word = body.word;
  if (typeof word !== 'object' || word === null ||
    !('wordId' in word) || typeof word.wordId !== 'number' ||
    !('status' in word) || typeof word.status !== 'number' ||
    !('term' in word) || typeof word.term !== 'string' ||
    !('translation' in word) || typeof word.translation !== 'string') return undefined;
  return { wordId: word.wordId, term: word.term, status: word.status, translation: word.translation,
    ...('revision' in body && typeof body.revision === 'string' ? { revision: body.revision } : {}) };
}
const wordReplayListeners = new Set<(event: WordReplayResult) => void>();
export function notifyWordReplay(event: WordReplayResult): void {
  wordReplayListeners.forEach(listener => {
    try { listener(event); } catch { /* UI observers cannot turn a replay success into a retry. */ }
  });
}
export function subscribeWordReplay(listener: (event: WordReplayResult) => void): () => void {
  wordReplayListeners.add(listener);
  return () => { wordReplayListeners.delete(listener); };
}
