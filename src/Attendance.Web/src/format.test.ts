import { describe, expect, it } from 'vitest';
import { currentMonthRange, formatDuration, formatLocal, todayIn } from './format';

describe('formatLocal', () => {
  it('shows the company-local time with the numeric UTC offset the API returned', () => {
    // A DST night in Zurich: the offset changes between clock-in and clock-out.
    expect(formatLocal('2026-03-28T22:00:00+01:00')).toBe('2026-03-28 22:00 UTC+01:00');
    expect(formatLocal('2026-03-29T06:00:00.1234567+02:00')).toBe('2026-03-29 06:00 UTC+02:00');
    expect(formatLocal('2026-10-31T22:00:00-04:00')).toBe('2026-10-31 22:00 UTC-04:00');
  });

  it('does not convert to the browser time zone', () => {
    // Whatever zone the browser is in, the text is the API's local value.
    expect(formatLocal('2026-11-01T01:30:00-05:00')).toBe('2026-11-01 01:30 UTC-05:00');
  });

  it('shows a dash when there is no time', () => {
    expect(formatLocal(null)).toBe('—');
  });
});

describe('formatDuration', () => {
  it.each([
    ['07:00:00', '7 h 00 min'],
    ['09:00:00', '9 h 00 min'],
    ['04:30:00.5', '4 h 30 min'],
    ['1.02:05:00', '26 h 05 min'],
  ])('%s -> %s', (value, text) => {
    expect(formatDuration(value)).toBe(text);
  });
});

describe('default date range', () => {
  it("uses the company's date, not the browser's", () => {
    // 2026-03-31 23:30 UTC is already April 1st in Zurich, still March 31st in New York.
    const now = new Date('2026-03-31T23:30:00Z');

    expect(todayIn('Europe/Zurich', now)).toBe('2026-04-01');
    expect(todayIn('America/New_York', now)).toBe('2026-03-31');
    expect(currentMonthRange('Europe/Zurich', now)).toEqual({ from: '2026-04-01', to: '2026-04-01' });
    expect(currentMonthRange('America/New_York', now)).toEqual({ from: '2026-03-01', to: '2026-03-31' });
  });
});
