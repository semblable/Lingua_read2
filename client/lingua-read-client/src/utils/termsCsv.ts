import Papa from 'papaparse';

export type Row = { term: string; translation: string; language: string; status: number | null };

export function parseTermsCsv(csv: string): Row[] {
  const result = Papa.parse<Record<string, string>>(csv, {
    header: true, skipEmptyLines: 'greedy', transformHeader: h => h.trim().toLowerCase()
  });
  if (result.errors.length || !result.meta.fields?.includes('term') || result.meta.renamedHeaders && Object.keys(result.meta.renamedHeaders).length) {
    throw new Error('Use a valid CSV with a Term header and no duplicate columns.');
  }
  if (result.data.length === 0 || result.data.length > 2000) throw new Error('Choose a CSV with 1 to 2,000 terms.');
  return result.data.map((row, i) => {
    const value = row.status?.trim();
    if (value && !/^[0-6]$/.test(value)) throw new Error('Invalid status in row ' + (i + 2));
    return { term: row.term.trim(), translation: row.translation?.trim() || '', language: row.language?.trim() || '',
      status: value ? Number(value) : null };
  });
}
