// Display helpers. Times are shown exactly as the API returns them: local time in the company's time zone with
// its numeric UTC offset (the offset changes across DST, so "22:00 UTC+01:00" and "06:00 UTC+02:00" read
// correctly). The browser's clock and time zone are never used for attendance times.

const LOCAL = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})(?::(\d{2})(?:\.\d+)?)?(Z|[+-]\d{2}:\d{2})$/;

/** "2026-03-28T22:00:00.123+01:00" -> "2026-03-28 22:00 UTC+01:00". */
export function formatLocal(value: string | null | undefined): string {
  if (!value) return '—';
  const m = LOCAL.exec(value);
  if (!m) return value;
  const [, y, mo, d, h, mi, , offset] = m;
  return `${y}-${mo}-${d} ${h}:${mi} UTC${offset === 'Z' ? '+00:00' : offset}`;
}

const SPAN = /^(-)?(?:(\d+)\.)?(\d{1,2}):(\d{2}):(\d{2})(?:\.\d+)?$/;

/** A .NET TimeSpan ("08:00:00", "1.02:30:00") -> "8 h 00 min", "26 h 30 min". */
export function formatDuration(value: string | null | undefined): string {
  if (!value) return '—';
  const m = SPAN.exec(value);
  if (!m) return value;
  const [, sign, days, hours, minutes] = m;
  const totalHours = Number(days ?? 0) * 24 + Number(hours);
  return `${sign ?? ''}${totalHours} h ${minutes} min`;
}

/**
 * Today's date in the company's time zone, as YYYY-MM-DD. Used ONLY to pre-fill date filters (the user can change
 * them); never for an attendance timestamp.
 */
export function todayIn(timeZone: string, now: Date = new Date()): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' })
    .formatToParts(now);
  const get = (type: string) => parts.find((p) => p.type === type)?.value ?? '';
  return `${get('year')}-${get('month')}-${get('day')}`;
}

/** The default filter: the first day of the current month up to today, in the company's time zone. */
export function currentMonthRange(timeZone: string, now: Date = new Date()): { from: string; to: string } {
  const today = todayIn(timeZone, now);
  return { from: `${today.slice(0, 8)}01`, to: today };
}

export const STATUS_LABEL: Record<string, string> = {
  Open: 'Open',
  Closed: 'Closed',
  Incomplete: 'Incomplete (no clock-out)',
};
