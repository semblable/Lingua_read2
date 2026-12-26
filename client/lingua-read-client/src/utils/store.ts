import { accountSession, invalidateAccount, isAccountSessionOpen, isMultiUser, isOfflineAccountSession, legacyOfflineRetired, modeKey } from './accountSession';
import { hasGrant } from './accountLinks';
import { prepareAccountBrowser } from './accountBootstrap';
import { create } from 'zustand';
import { authStatus, authLogin, authLogout, authSetup } from './api';
import { AuthStatusUnavailable, ensureLoginSucceeded, type AuthStatus, type AuthUser } from './api/auth';
import { clearOfflineState } from './offline/cleanup';
import { notifyOfflineEvent } from './offline/events';
import { captureAccountOffline, hasOfflineAdmission, noteVerifiedOfflineAccount, openDisconnectedStudy } from './offline/accountOffline';
import storage, { forgetOfflineAccount, isLocallySignedOut, LAST_AUTH_USER_KEY, markSignedOut, readOfflineAccount, rememberOfflineAccount } from './storage';

export function normalizeAuthUserId(value: unknown): string | null {
  if (typeof value === 'string') {
    const trimmed = value.trim();
    return trimmed.length > 0 ? trimmed : null;
  }
  if (typeof value === 'number' && Number.isFinite(value)) return String(value);
  return null;
}

export async function syncAuthenticatedUserScope(
  nextUserId: unknown,
  currentUserId: unknown
): Promise<boolean> {
  const normalizedNext = normalizeAuthUserId(nextUserId);
  if (!normalizedNext) return false;
  const previousUserId =
    normalizeAuthUserId(storage.getItem(LAST_AUTH_USER_KEY)) ?? normalizeAuthUserId(currentUserId);
  let userChanged = false;
  if (previousUserId && previousUserId !== normalizedNext) {
    useAuthStore.setState({ isAuthenticated: false, user: null, isLoading: true, offlineAccess: false });
    await clearOfflineState(previousUserId);
    userChanged = true;
  }
  storage.setItem(LAST_AUTH_USER_KEY, normalizedNext);
  return userChanged;
}

export function offlineAccountFromStatus(status: AuthStatus): void {
  const id = status.authenticated && normalizeAuthUserId(status.user?.id);
  if (id) {
    if (status.installationId) storage.setItem('linguaReadLegacyInstallation', status.installationId);
    else storage.removeItem('linguaReadLegacyInstallation');
    rememberOfflineAccount(id, status.localMode ?? false);
  }
  else forgetOfflineAccount();
}

// --- Auth Store ---

let authRevision = 0;
let statusRequest: Promise<void> | null = null;
let logoutRequest: Promise<void> | null = null;
let legacyBooted = false;

export const hasBootedLegacy = () => legacyBooted;

export function resetInMemoryStudyStores(): void {
  useLibraryStore.setState({
    contentsFolderId: undefined,
    currentFolder: null,
    breadcrumbs: [],
    folders: [],
    books: [],
    texts: [],
    allFolders: [],
    loading: false,
    error: null,
    selectedItems: [],
    lastClickedItem: null
  });
  useCurrentTextStore.setState({ text: null, loading: false, error: null });
  useWordModalStore.setState({ isOpen: false, word: null, translation: '' });
}

export function resetLegacyBootForTests(): void {
  legacyBooted = false;
}

export function beginInPlaceSignIn(): number {
  statusRequest = null;
  return ++authRevision;
}

export function isAuthRevisionCurrent(revision: number): boolean {
  return revision === authRevision;
}

export async function awaitPendingLogout(): Promise<void> {
  if (logoutRequest) await logoutRequest;
}

export type AuthState = {
  isAuthenticated: boolean;
  user: AuthUser | null;
  isLoading: boolean;
  needsSetup: boolean;
  localMode: boolean;
  offlineAccess: boolean;
  offlineUnlockAvailable?: boolean;
  statusError?: string;
  logoutWarning: string | null;
  checkAuth: (options?: { background?: boolean; keepReader?: boolean }) => Promise<void>;
  login: (password: string, recoveryToken?: string) => Promise<void>;
  logout: () => Promise<void>;
  setup: (password: string, setupToken?: string) => Promise<void>;
};

export const useAuthStore = create<AuthState>()((set, get) => ({
  isAuthenticated: false,
  user: null,
  isLoading: true,
  needsSetup: false,
  localMode: false,
  offlineAccess: false,
  logoutWarning: null,
  checkAuth: ({ background = false, keepReader = false } = {}) => {
    if (logoutRequest) return logoutRequest;
    if (statusRequest) return statusRequest;
    const revision = authRevision;
    if (!background) set({ isLoading: true });
    const check = async () => {
      const wasRetiredBefore = legacyOfflineRetired();
      try {
        const data = await authStatus();
        if (revision !== authRevision) return;
        if (data.account) {
          if (isMultiUser()) {
            noteVerifiedOfflineAccount(data.account);
            if (data.account.sessionContext !== accountSession()?.sessionContext) invalidateAccount();
            return;
          }
          if (legacyBooted) {
            set({ isLoading: true, isAuthenticated: false, user: null, offlineAccess: false, localMode: false });
            notifyOfflineEvent('session-ended');
            resetInMemoryStudyStores();
            try { localStorage.setItem(modeKey, data.account.accountMode); } catch { /* ignore */ }
            window.location.replace('/');
            return;
          }
          if (get().isAuthenticated) {
            set({ isLoading: true, isAuthenticated: false, user: null, offlineAccess: false, localMode: false });
            notifyOfflineEvent('session-ended');
          }
          await prepareAccountBrowser(data.account);
          if (revision !== authRevision) return;
          set({ isLoading: false, needsSetup: false, offlineAccess: false, offlineUnlockAvailable: false, localMode: false,
            statusError: undefined, isAuthenticated: data.authenticated,
            user: data.authenticated ? { id: data.account.userId, username: data.account.displayName } : null });
          return;
        }
        if (isMultiUser()) return invalidateAccount();
        if (!wasRetiredBefore && legacyOfflineRetired()) {
          if (hasGrant()) {
            const refreshed = await authStatus();
            if (revision !== authRevision) return;
            if (refreshed.account) {
              await prepareAccountBrowser(refreshed.account);
              if (revision !== authRevision) return;
              set({ isLoading: false, needsSetup: false, offlineAccess: false, localMode: false,
                statusError: undefined, isAuthenticated: refreshed.authenticated,
                user: refreshed.authenticated ? { id: refreshed.account.userId, username: refreshed.account.displayName } : null });
              return;
            }
          }
          window.location.replace('/');
          return;
        }
        legacyBooted = true;
        storage.setItem(modeKey, 'legacy-owner');
        set({ statusError: undefined });
        if (data.authenticated && (!isLocallySignedOut() || data.localMode)) {
          await syncAuthenticatedUserScope(data.user?.id, get().user?.id);
        }
        if (revision !== authRevision) return;
        if (isLocallySignedOut() && !data.localMode) {
          set({ isAuthenticated: false, isLoading: false, user: null, offlineAccess: false,
            localMode: false, needsSetup: data.needsSetup ?? false });
          return;
        }
        offlineAccountFromStatus(data);
        if (!data.authenticated && keepReader && get().isAuthenticated && !get().offlineAccess) {
          // Keep the mounted online reader available for in-place reauthentication.
          notifyOfflineEvent('auth-required');
          return;
        }
        set({
          isAuthenticated: data.authenticated,
          needsSetup: data.needsSetup ?? false,
          localMode: data.localMode ?? false,
          offlineAccess: false,
          user: data.authenticated ? data.user ?? null : null,
          isLoading: false
        });
      } catch (error) {
        if (revision !== authRevision) return;
        if (isMultiUser()) {
          if (!(error instanceof AuthStatusUnavailable) || !captureAccountOffline()) invalidateAccount();
          return;
        }
        if (error instanceof AuthStatusUnavailable && wasRetiredBefore && !hasGrant() && hasOfflineAdmission()) {
          set({ isLoading: false, isAuthenticated: false, user: null, offlineAccess: false, offlineUnlockAvailable: true,
            statusError: 'The server is unavailable.' });
          return;
        }
        const account = error instanceof AuthStatusUnavailable && storage.getItem(modeKey) === 'legacy-owner'
          && !isLocallySignedOut() ? readOfflineAccount() : null;
        if (account) legacyBooted = true;
        if (!account && keepReader && get().isAuthenticated && !get().offlineAccess && error instanceof AuthStatusUnavailable) {
          set({ isLoading: false });
          notifyOfflineEvent('auth-required');
          return;
        }
        if (!account) set({ statusError: error instanceof Error && error.message
          ? error.message : 'LinguaRead is unavailable. Reconnect to the server and try again.' });
        if (!(error instanceof AuthStatusUnavailable)) forgetOfflineAccount();
        set({
          isAuthenticated: !!account,
          isLoading: false,
          needsSetup: false,
          localMode: account?.localMode ?? false,
          offlineAccess: !!account,
          user: account ? (normalizeAuthUserId(get().user?.id) === account.id ? get().user : { id: account.id }) : null,
        });
      }
    };
    const request = check().finally(() => { if (statusRequest === request) statusRequest = null; });
    statusRequest = request;
    return request;
  },
  login: async (...credentials) => {
    const revision = ++authRevision;
    statusRequest = null;
    if (logoutRequest) {
      await logoutRequest;
      if (revision !== authRevision) return;
    }
    await ensureLoginSucceeded(await authLogin(...credentials), 'Login failed.');
    // After successful login, re-check auth status to get user info
    const status = await authStatus();
    if (revision !== authRevision) return;
    if (status.authenticated) {
      await syncAuthenticatedUserScope(status.user?.id, get().user?.id);
    }
    if (revision !== authRevision) return;
    offlineAccountFromStatus(status);
    set({
      isAuthenticated: status.authenticated,
      user: status.user || null,
      isLoading: false,
      needsSetup: false,
      localMode: status.localMode ?? false,
      offlineAccess: false,
      statusError: undefined,
      logoutWarning: null
    });
  },
  logout: async () => {
    // Local mode has no session to revoke; never erase offline work for a
    // misleading sign-out action if an old UI invokes this after a mode change.
    if (logoutRequest) return logoutRequest;
    if (get().localMode) return;
    const owner = normalizeAuthUserId(get().user?.id) ?? normalizeAuthUserId(storage.getItem(LAST_AUTH_USER_KEY));
    const revision = ++authRevision;
    statusRequest = null;
    markSignedOut();
    set({ isAuthenticated: false, user: null, isLoading: false, localMode: false, offlineAccess: false, statusError: undefined });
    const clear = clearOfflineState(owner);
    logoutRequest = (async () => {
      try {
        const response = await authLogout();
        if (!response.ok) throw new Error('Logout failed');
      } catch {
        if (revision === authRevision) {
          set({ logoutWarning: 'Server logout could not be confirmed. Local offline data was cleared, but sessions may still be valid. Reconnect, sign in, and log out again to revoke them.' });
        }
      } finally {
        await clear;
        logoutRequest = null;
      }
    })();
    return logoutRequest;
  },
  setup: async (password, setupToken) => {
    const revision = ++authRevision;
    statusRequest = null;
    if (logoutRequest) {
      await logoutRequest;
      if (revision !== authRevision) return;
    }
    const res = await authSetup(password, setupToken);
    if (!res.ok) {
      const data = await res.json().catch(() => ({}));
      throw new Error(data.message || 'Setup failed.');
    }
    const status = await authStatus();
    if (revision !== authRevision) return;
    if (status.authenticated) {
      await syncAuthenticatedUserScope(status.user?.id, get().user?.id);
    }
    if (revision !== authRevision) return;
    offlineAccountFromStatus(status);
    set({
      isAuthenticated: status.authenticated,
      user: status.user || null,
      isLoading: false,
      needsSetup: false,
      localMode: status.localMode ?? false,
      offlineAccess: false,
      statusError: undefined
    });
  }
}));

export function lockOfflineSession(): void {
  ++authRevision;
  statusRequest = null;
  notifyOfflineEvent('session-ended');
  resetInMemoryStudyStores();
  useAuthStore.setState({ isAuthenticated: false, isLoading: false, user: null, localMode: false, offlineAccess: false, statusError: undefined });
}

export async function verifySyncSession(): Promise<boolean> {
  const owner = normalizeAuthUserId(useAuthStore.getState().user?.id);
  if (!owner) return false;
  if (isMultiUser()) {
    const scope = captureAccountOffline();
    if (!scope || scope.identity.owner !== owner || isOfflineAccountSession()) return false;
    try {
      const { account } = await authStatus();
      if (account) noteVerifiedOfflineAccount(account);
      const bound = accountSession();
      if (!account?.isAuthenticated || account.sessionContext !== bound?.sessionContext ||
          account.installationId !== scope.identity.installation || account.userId !== scope.identity.owner ||
          account.accountMode !== scope.identity.mode || !account.capabilities?.includes('offline-study')) {
        invalidateAccount();
        return false;
      }
      return isAccountSessionOpen() && captureAccountOffline() === scope;
    } catch { return false; }
  }
  const inReader = /^\/texts\/\d+$/.test(window.location.pathname);
  await useAuthStore.getState().checkAuth({ background: true, keepReader: inReader });
  const state = useAuthStore.getState();
  return state.isAuthenticated && !state.offlineAccess && readOfflineAccount()?.id === owner &&
    normalizeAuthUserId(state.user?.id) === owner;
}

export async function unlockDisconnectedAccount(passphrase: string) {
  if (!useAuthStore.getState().offlineUnlockAvailable) throw new Error('Reconnect to sign in.');
  const revision = ++authRevision;
  await openDisconnectedStudy(passphrase);
  if (revision !== authRevision || !isAccountSessionOpen()) throw new Error('Offline study was locked.');
  const id = accountSession()?.userId;
  useAuthStore.setState({ isAuthenticated: true, isLoading: false, statusError: undefined,
    user: { id }, localMode: false, needsSetup: false, offlineAccess: true, offlineUnlockAvailable: false });
}

// --- Texts ---

// Shape consumed by text lists (e.g. the dashboard). Fields are optional because endpoints
// like TextDto, TextListDto, and RecentTextDto each carry different subsets.
// Backed structurally by api-types.d.ts so server shape drift surfaces here.
export type StoredText = {
  textId?: number;
  title?: string;
  content?: string;
  tag?: string;
  bookId?: number | null;
  languageId?: number;
  languageName?: string;
  isAudioLesson?: boolean;
  isFinished?: boolean;
  audioProgress?: number;
  wordCount?: number;
  totalWords?: number;
  knownWords?: number;
  learningWords?: number;
  unknownWords?: number;
  unknownWordPercentage?: number | null;
  createdAt?: string;
};

// --- Current Text Store ---

export type CurrentWord = {
  wordId: number;
  term?: string;
  translation?: string;
  status?: number;
  isNew?: boolean;
};

export type CurrentText = {
  textId?: number;
  title?: string;
  content?: string;
  languageId?: number;
  languageCode?: string;
  bookId?: number | null;
  partNumber?: number;
  words?: CurrentWord[];
};

export type CurrentTextState = {
  text: CurrentText | null;
  loading: boolean;
  error: string | null;
  setText: (text: CurrentText | null) => void;
  setLoading: (loading: boolean) => void;
  setError: (error: string | null) => void;
  updateWord: (wordId: number, status: number) => void;
};

export const useCurrentTextStore = create<CurrentTextState>()((set) => ({
  text: null,
  loading: false,
  error: null,
  setText: (text) => set({ text }),
  setLoading: (loading) => set({ loading }),
  setError: (error) => set({ error }),
  updateWord: (wordId, status) =>
    set((state) => ({
      text: state.text
        ? {
            ...state.text,
            words: (state.text.words || []).map((word) =>
              word.wordId === wordId ? { ...word, status } : word
            )
          }
        : state.text
    }))
}));

// --- Library Store ---

export type SelectableType = 'text' | 'book' | 'folder';
export type SelectedItem = { id: number; type: SelectableType };

export type LibraryFolder = {
  folderId?: number;
  name?: string | null;
  color?: string | null;
  itemCount?: number;
  parentFolderId?: number | null;
  // The news feed whose articles go here; only set on the Library's current folder.
  newsFeedId?: number | null;
};

export type LibraryBook = {
  bookId?: number;
  title?: string | null;
  author?: string | null;
  createdAt?: string;
  lastReadAt?: string | null;
  coverImagePath?: string | null;
  isFinished?: boolean;
  languageName?: string | null;
  partCount?: number;
  finishedPartCount?: number;
  completionPercentage?: number;
  totalWords?: number;
  knownWords?: number;
  unknownWords?: number;
  unknownWordPercentage?: number | null;
  tags?: string[] | null;
  lastReadTextId?: number | null;
};

export type LibraryText = {
  textId?: number;
  title?: string | null;
  isAudioLesson?: boolean;
  isFinished?: boolean;
  readCount?: number;
  listenCount?: number;
  languageName?: string | null;
  tag?: string | null;
  createdAt?: string;
  lastAccessedAt?: string | null;
  totalWords?: number;
  knownWords?: number;
  unknownWords?: number;
  unknownWordPercentage?: number | null;
  // The card's picture (a news article's lead photo), relative to the site root.
  imagePath?: string | null;
};
export type Breadcrumb = { folderId?: number | null; name?: string | null };

export type LibraryContentsPayload = {
  // The folder these contents were loaded for (null = library root).
  folderId: number | null;
  currentFolder: LibraryFolder | null;
  breadcrumbs: Breadcrumb[];
  folders: LibraryFolder[];
  books: LibraryBook[];
  texts: LibraryText[];
};

export type LibraryState = {
  // Folder the current contents belong to; undefined until the first load. The page compares it
  // with the URL so it never shows (or lets you act on) the previous folder's items.
  contentsFolderId: number | null | undefined;
  currentFolder: LibraryFolder | null;
  breadcrumbs: Breadcrumb[];
  folders: LibraryFolder[];
  books: LibraryBook[];
  texts: LibraryText[];
  allFolders: LibraryFolder[];
  loading: boolean;
  error: string | null;
  selectedItems: SelectedItem[];
  lastClickedItem: SelectedItem | null;
  setContents: (data: LibraryContentsPayload) => void;
  setSectionOrder: (type: SelectableType, orderedIds: number[]) => void;
  setAllFolders: (folders: LibraryFolder[]) => void;
  setLoading: (loading: boolean) => void;
  setError: (error: string | null) => void;
  setSelectedItems: (items: SelectedItem[]) => void;
  setLastClickedItem: (item: SelectedItem | null) => void;
  toggleSelectItem: (id: number, type: SelectableType) => void;
  clearSelection: () => void;
};

const orderBy = <T>(items: T[], idOf: (item: T) => number | undefined, orderedIds: number[]): T[] => {
  const position = new Map(orderedIds.map((id, index) => [id, index]));
  return [...items].sort(
    (a, b) => (position.get(idOf(a) ?? -1) ?? Infinity) - (position.get(idOf(b) ?? -1) ?? Infinity)
  );
};

export const useLibraryStore = create<LibraryState>()((set) => ({
  contentsFolderId: undefined,
  currentFolder: null,
  breadcrumbs: [],
  folders: [],
  books: [],
  texts: [],
  allFolders: [],
  loading: false,
  error: null,
  selectedItems: [],
  lastClickedItem: null,
  setContents: (data) =>
    set({
      contentsFolderId: data.folderId,
      currentFolder: data.currentFolder,
      breadcrumbs: data.breadcrumbs,
      folders: data.folders,
      books: data.books,
      texts: data.texts
    }),
  setSectionOrder: (type, orderedIds) =>
    set((state) => {
      if (type === 'folder') return { folders: orderBy(state.folders, (f) => f.folderId, orderedIds) };
      if (type === 'book') return { books: orderBy(state.books, (b) => b.bookId, orderedIds) };
      return { texts: orderBy(state.texts, (t) => t.textId, orderedIds) };
    }),
  setAllFolders: (folders) => set({ allFolders: folders }),
  setLoading: (loading) => set({ loading }),
  setError: (error) => set({ error }),
  setSelectedItems: (items) => set({ selectedItems: items }),
  setLastClickedItem: (item) => set({ lastClickedItem: item }),
  toggleSelectItem: (id, type) =>
    set((state) => {
      const exists = state.selectedItems.find((i) => i.id === id && i.type === type);
      if (exists) {
        return {
          selectedItems: state.selectedItems.filter((i) => !(i.id === id && i.type === type))
        };
      }
      return { selectedItems: [...state.selectedItems, { id, type }] };
    }),
  clearSelection: () => set({ selectedItems: [], lastClickedItem: null })
}));

// --- Word Modal Store ---

export type ModalWord = {
  term?: string;
  wordId?: number;
  translation?: string;
  status?: number;
  nextReviewDate?: string | null;
};

export type WordModalState = {
  isOpen: boolean;
  word: ModalWord | null;
  translation: string;
  openModal: (word: ModalWord, translation?: string) => void;
  closeModal: () => void;
  setTranslation: (translation: string) => void;
};

export const useWordModalStore = create<WordModalState>()((set) => ({
  isOpen: false,
  word: null,
  translation: '',
  openModal: (word, translation = '') => set({ isOpen: true, word, translation }),
  closeModal: () => set({ isOpen: false, word: null, translation: '' }),
  setTranslation: (translation) => set({ translation })
}));
