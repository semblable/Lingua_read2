import React from 'react';
import '@testing-library/jest-dom';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import SharedDeepLSettings from '../components/settings/SharedDeepLSettings';
import { canBulkTranslate } from '../utils/bulkTranslation';
import { can } from '../utils/accountSession';
import { accountRequest } from '../utils/api/accounts';

vi.mock('../utils/accountSession', () => ({ can: vi.fn(), isMultiUser: () => true }));
vi.mock('../utils/api/accounts', () => ({ accountRequest: vi.fn() }));

afterEach(() => {
  cleanup();
  vi.resetAllMocks();
});

test('operator saves only the shared policy and cannot exceed the pool', async () => {
  vi.mocked(can).mockReturnValue(true);
  vi.mocked(accountRequest).mockResolvedValue({ enabled: false, learnerLimit: 50000, totalLimit: 250000, used: 0 });
  render(<SharedDeepLSettings personal />);
  const per = await screen.findByLabelText('Characters per learner per month');
  expect(per).toHaveValue(50000);
  fireEvent.click(screen.getByLabelText(/Share my DeepL/));
  fireEvent.change(per, { target: { value: '300000' } });
  const button = screen.getByRole('button', { name: 'Save shared limits' });
  expect(button).toBeDisabled();
  fireEvent.change(per, { target: { value: '45000' } });
  fireEvent.click(button);
  await screen.findByText('Shared DeepL settings saved.');
  expect(accountRequest).toHaveBeenLastCalledWith('/accounts/shared-deepl',
    { enabled: true, learnerLimit: 45000, totalLimit: 250000 }, 'PUT');
});

test('a failed usage request is announced and can be retried', async () => {
  vi.mocked(can).mockReturnValue(false);
  vi.mocked(accountRequest).mockRejectedValueOnce(new Error()).mockResolvedValueOnce({ enabled: false });
  render(<SharedDeepLSettings personal={false} />);
  expect(await screen.findByRole('alert')).toHaveTextContent('Unable to load');
  fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
  expect(await screen.findByText(/Shared DeepL is unavailable/)).toBeVisible();
});

test('learners see read-only usage and no sharing controls', async () => {
  vi.mocked(can).mockReturnValue(false);
  vi.mocked(accountRequest).mockResolvedValue({ enabled: true, learnerLimit: 50000, used: 123, exhausted: true });
  render(<SharedDeepLSettings personal={false} />);
  expect(await screen.findByText(/Your shared usage this month/)).toHaveTextContent(/123.*Shared limit reached/);
  expect(screen.queryByRole('button')).toBeNull();
  expect(screen.queryByRole('spinbutton')).toBeNull();
});

test('bulk requires a personal DeepL key and never runs for Wiktionary', () => {
  expect(canBulkTranslate({ wordTranslationProvider: 'google', hasDeepLApiKey: true })).toBe(false);
  expect(canBulkTranslate({ wordTranslationProvider: 'azure', hasDeepLApiKey: false, hasAzureTranslatorKey: true })).toBe(true);
  expect(canBulkTranslate({ wordTranslationProvider: 'deepl', hasDeepLApiKey: false })).toBe(false);
  expect(canBulkTranslate({ wordTranslationProvider: 'deepl', hasDeepLApiKey: true })).toBe(true);
  expect(canBulkTranslate({ wordTranslationProvider: 'wiktionary', hasDeepLApiKey: true })).toBe(false);
});
