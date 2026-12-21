import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { SessionGuard } from '../components/Accounts';
import WordLookupSheet from '../components/reader/WordLookupSheet';
import { bindAccount } from '../utils/accountSession';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  localStorage.clear();
  sessionStorage.clear();
  document.getElementById('root')?.remove();
});

test('closed reduced-motion mount never steals focus; an opened sheet restores once and makes its background inert', async () => {
  vi.stubGlobal('matchMedia', () => ({ matches: true, addEventListener: () => {}, removeEventListener: () => {} }));
  const root = document.createElement('div');
  root.id = 'root';
  document.body.append(root);
  const restore = vi.fn();
  const props = { onClose: vi.fn(), onRestoreFocus: restore, children: <p>Synthetic lookup</p> };
  const view = render(<WordLookupSheet {...props} show={false} />, { container: root });
  expect(restore).not.toHaveBeenCalled();
  view.rerender(<WordLookupSheet {...props} show />);
  await screen.findByRole('dialog', { name: 'Word information' });
  expect(root.inert).toBe(true);
  view.rerender(<WordLookupSheet {...props} show={false} />);
  await waitFor(() => expect(restore).toHaveBeenCalledTimes(1));
  expect(root.inert).toBeFalsy();
  view.rerender(<WordLookupSheet {...props} show={false} />);
  expect(restore).toHaveBeenCalledTimes(1);
});

test('enabling animations while closing releases the Bootstrap scroll lock and restores focus', async () => {
  const media = Object.assign(new EventTarget(), { matches: true });
  vi.stubGlobal('matchMedia', () => media);
  const root = document.createElement('div');
  root.id = 'root';
  document.body.append(root);
  const originalOverflow = document.body.style.overflow;
  const restore = vi.fn();
  const props = { onClose: vi.fn(), onRestoreFocus: restore, children: <p>Motion preference lookup</p> };
  const view = render(<WordLookupSheet {...props} show />, { container: root });
  await screen.findByRole('dialog', { name: 'Word information' });
  expect(root.inert).toBe(true);
  expect(document.body.style.overflow).toBe('hidden');

  act(() => {
    media.matches = false;
    media.dispatchEvent(new Event('change'));
    view.rerender(<WordLookupSheet {...props} show={false} />);
  });

  expect(screen.queryByRole('dialog', { name: 'Word information' })).not.toBeInTheDocument();
  expect(root.inert).toBe(false);
  expect(document.body.style.overflow).toBe(originalOverflow);
  expect(restore).toHaveBeenCalledTimes(1);
});

test('animated exit keeps background inert until transition completes, restores focus once, and skips restore when focus moved elsewhere', async () => {
  vi.stubGlobal('matchMedia', () => ({ matches: false, addEventListener: () => {}, removeEventListener: () => {} }));
  const root = document.createElement('div');
  root.id = 'root';
  document.body.append(root);
  const externalButton = document.createElement('button');
  externalButton.textContent = 'External Retry';
  document.body.append(externalButton);
  try {
    const restore = vi.fn();
    const props = { onClose: vi.fn(), onRestoreFocus: restore, children: <p>Animated lookup</p> };
    const view = render(<WordLookupSheet {...props} show />, { container: root });
    const dialog = await screen.findByRole('dialog', { name: 'Word information' });
    dialog.style.transitionDuration = '200ms';
    expect(root.inert).toBe(true);

    // Starting animated exit keeps background inert until onExited fires.
    view.rerender(<WordLookupSheet {...props} show={false} />);
    expect(root.inert).toBe(true);
    expect(restore).not.toHaveBeenCalled();

    fireEvent.transitionEnd(dialog);
    await waitFor(() => expect(restore).toHaveBeenCalledTimes(1));
    expect(root.inert).toBe(false);

    // Reopen, move focus outside the sheet before exit completes, and confirm focus is not stolen.
    view.rerender(<WordLookupSheet {...props} show />);
    const reopenedDialog = await screen.findByRole('dialog', { name: 'Word information' });
    reopenedDialog.style.transitionDuration = '200ms';
    expect(root.inert).toBe(true);

    externalButton.focus();
    expect(document.activeElement).toBe(externalButton);
    view.rerender(<WordLookupSheet {...props} show={false} />);
    expect(root.inert).toBe(true);

    fireEvent.transitionEnd(reopenedDialog);
    await waitFor(() => expect(root.inert).toBe(false));
    expect(restore).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(externalButton);
  } finally {
    externalButton.remove();
  }
});

test('unmounting while open restores background inert state', async () => {
  vi.stubGlobal('matchMedia', () => ({ matches: false, addEventListener: () => {}, removeEventListener: () => {} }));
  const root = document.createElement('div');
  root.id = 'root';
  document.body.append(root);
  const view = render(
    <WordLookupSheet show onClose={vi.fn()} onRestoreFocus={vi.fn()}>
      <p>Unmount lookup</p>
    </WordLookupSheet>,
    { container: root },
  );
  await screen.findByRole('dialog', { name: 'Word information' });
  expect(root.inert).toBe(true);

  view.unmount();
  expect(root.inert).toBe(false);
});

test('SessionGuard keeps WordLookupSheet dialog interactive and renders offlineCheck retryPanel in scrollable fixed overlay', async () => {
  vi.stubGlobal('matchMedia', () => ({ matches: true, addEventListener: () => {}, removeEventListener: () => {} }));
  bindAccount({
    accountMode: 'online',
    setupState: 'ready',
    isAuthenticated: true,
    userId: 'user-sheet',
    sessionContext: 'ctx-sheet',
    capabilities: ['study'],
  });
  const restore = vi.fn();
  const guardedLookup = (show: boolean) => (
    <SessionGuard>
      <div>Reader background content</div>
      <WordLookupSheet show={show} onClose={vi.fn()} onRestoreFocus={restore}>
        <p>Guarded lookup</p>
      </WordLookupSheet>
    </SessionGuard>
  );
  const view = render(guardedLookup(true));

  const reader = await screen.findByText('Reader background content');
  const dialog = await screen.findByRole('dialog', { name: 'Word information' });
  expect(reader.closest('[inert]')).not.toBeNull();
  expect(dialog.closest('[inert]')).toBeNull();

  await act(async () => {
    window.dispatchEvent(new Event('linguaread:unavailable'));
  });

  const retryButton = await screen.findByRole('button', { name: 'Retry' });
  expect(retryButton.closest('[inert]')).toBeNull();
  const overlay = retryButton.closest('.overflow-auto');
  expect(overlay).not.toBeNull();
  expect(overlay).toHaveClass('position-fixed', 'overflow-auto');
  expect((overlay as HTMLElement).style.zIndex).toBe('1060');

  retryButton.focus();
  view.rerender(guardedLookup(false));
  expect(restore).not.toHaveBeenCalled();
  expect(retryButton).toHaveFocus();
});
