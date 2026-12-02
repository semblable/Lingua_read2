export type ReaderDictionary = {
  dictionaryId?: number;
  isActive?: boolean;
  purpose?: string;
  displayType?: string;
  urlTemplate?: string;
  sortOrder?: number;
};

export type DictionaryLink = {
  key: string;
  href: string;
  label: string;
  embedded: boolean;
};

const SKIPPED_SUBDOMAINS = new Set([
  'www',
  'm',
  'mobile',
  'dict',
  'dictionary',
  'dicionario',
  'diccionario',
  'dictionnaire',
  'app',
  'search',
]);

const HOST_LABELS = new Map([
  ['context.reverso.net', 'Reverso Context'],
  ['conjugator.reverso.net', 'Reverso Conjugator'],
  ['translate.google.com', 'Google'],
]);

const SECOND_LEVEL_TLDS = new Set(['co', 'com', 'org', 'net', 'gov', 'edu', 'ac', 'ne', 'or']);

function labelFromHostname(hostname: string): string {
  const normalizedHostname = hostname.toLowerCase().replace(/\.$/, '');
  const knownLabel = HOST_LABELS.get(normalizedHostname);
  if (knownLabel) return knownLabel;

  const parts = normalizedHostname.split('.').filter(Boolean);
  while (
    parts.length > 2
    && !(parts.length === 3 && SECOND_LEVEL_TLDS.has(parts[1]) && parts[2].length === 2)
    && (SKIPPED_SUBDOMAINS.has(parts[0]) || /^[a-z]{2}$/.test(parts[0]))
  ) {
    parts.shift();
  }
  const site = parts[0] ?? hostname;
  return site.charAt(0).toUpperCase() + site.slice(1);
}

/**
 * Builds validated external/embedded dictionary lookup links for a term from a
 * language's configured dictionaries.
 */
export function buildTermDictionaryLinks(
  dictionaries: readonly ReaderDictionary[] | null | undefined,
  term: string
): DictionaryLink[] {
  const trimmedTerm = term.trim();
  if (!dictionaries?.length || !trimmedTerm) return [];
  const encodedTerm = encodeURIComponent(trimmedTerm);
  return dictionaries
    .filter(dict => dict.isActive && dict.purpose === 'terms')
    .slice()
    .sort((a, b) => (a.sortOrder ?? 0) - (b.sortOrder ?? 0))
    .flatMap((dict): DictionaryLink[] => {
      try {
        const url = new URL((dict.urlTemplate ?? '').replaceAll('###', () => encodedTerm));
        if (url.protocol !== 'https:' && url.protocol !== 'http:') return [];

        const label = labelFromHostname(url.hostname);
        const embedded = dict.displayType === 'embedded' && url.protocol === 'https:';
        return [{ key: String(dict.dictionaryId ?? url.href), href: url.href, label, embedded }];
      } catch {
        return [];
      }
    });
}
