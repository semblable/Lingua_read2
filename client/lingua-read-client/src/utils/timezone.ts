// The user's current UTC offset in minutes, east positive (UTC+2 -> 120), as the
// server's timezoneOffsetMinutes parameters expect. Date#getTimezoneOffset has
// the opposite sign.
export const tzOffsetMinutes = (): number => -new Date().getTimezoneOffset();

export const deviceTimeZoneId = (): string | undefined => Intl.DateTimeFormat().resolvedOptions().timeZone;

export function srsTimeQuery(params = new URLSearchParams(), offset = tzOffsetMinutes(),
  timeZoneId: string | null = deviceTimeZoneId() ?? null): URLSearchParams {
  params.set('timezoneOffsetMinutes', String(offset));
  if (timeZoneId) params.set('timeZoneId', timeZoneId);
  return params;
}

export function studyDateOffsetMinutes(date: string, startHour: number): number {
  const [year, month, day] = date.split('-').map(Number);
  const localStart = new Date(year, month - 1, day, startHour);
  // The difference also accounts for a rollover time skipped by a DST transition.
  return Math.round((Date.UTC(year, month - 1, day, startHour) - localStart.getTime()) / 60_000);
}
