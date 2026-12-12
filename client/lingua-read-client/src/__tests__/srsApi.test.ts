import { afterEach, expect, test, vi } from 'vitest';
import { fetchApi } from '../utils/api/client';
import { bulkUpdateSrsDeckCards, undoBulkSrsDeckCards } from '../utils/api/srs';

vi.mock('../utils/api/client', () => ({ fetchApi: vi.fn() }));

afterEach(() => {
  vi.resetAllMocks();
  vi.unstubAllGlobals();
});

test('removal and undo clear cached due queues for the affected language', async () => {
  const affected = new Request('https://reader.example/api/srs/due?languageId=21&deckId=3');
  const unaffected = new Request('https://reader.example/api/srs/due?languageId=22');
  const allLanguages = new Request('https://reader.example/api/srs/due?limit=20');
  const deleteRequest = vi.fn().mockResolvedValue(true);
  vi.stubGlobal('caches', {
    has: vi.fn().mockResolvedValue(true),
    open: vi.fn().mockResolvedValue({
      keys: vi.fn().mockResolvedValue([affected, unaffected, allLanguages]),
      delete: deleteRequest,
    }),
  });
  vi.mocked(fetchApi)
    .mockResolvedValueOnce({ affectedCount: 1 })
    .mockResolvedValueOnce({ action: 'remove', undoneCount: 1 });

  await bulkUpdateSrsDeckCards(21, { operationId: 'remove', action: 'remove', cardIds: [1] });
  expect(deleteRequest.mock.calls).toEqual([[affected], [allLanguages]]);
  deleteRequest.mockClear();
  await undoBulkSrsDeckCards(21, 'remove');
  expect(deleteRequest.mock.calls).toEqual([[affected], [allLanguages]]);
});
