import { expect, test } from 'vitest';
import { READER_FONTS, readerFontOption, readerFontFamily } from '../utils/readerAppearance';

test.each([undefined, null, '', '  ', ' DEFAULT '])('missing or default key %j resolves to Literata', key => {
  expect(readerFontOption(key).value).toBe('default');
  expect(readerFontFamily(key)).toContain('Literata');
});

test('each selectable font resolves uniquely and obsolete keys retain their fallback', () => {
  for (const font of READER_FONTS) expect(readerFontOption(font.value)).toBe(font);
  expect(readerFontOption('sans-serif').value).toBe('inter');
  expect(readerFontOption('serif').label).toBe('Lora');
});
