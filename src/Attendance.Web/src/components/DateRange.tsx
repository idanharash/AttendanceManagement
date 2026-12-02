import type { ReactNode } from 'react';

interface Props {
  from: string;
  to: string;
  onChange: (range: { from: string; to: string }) => void;
  onSubmit: () => void;
  busy: boolean;
  children?: ReactNode;
}

/** Local dates in the company's time zone, both inclusive; a shift belongs to the date it started on. */
export function DateRange({ from, to, onChange, onSubmit, busy, children }: Props) {
  return (
    <form
      className="filters"
      onSubmit={(e) => {
        e.preventDefault();
        onSubmit();
      }}
    >
      <label>
        From
        <input type="date" required value={from} onChange={(e) => onChange({ from: e.target.value, to })} />
      </label>
      <label>
        To
        <input type="date" required value={to} onChange={(e) => onChange({ from, to: e.target.value })} />
      </label>
      {children}
      <button type="submit" disabled={busy}>
        {busy ? 'Loading…' : 'Show'}
      </button>
    </form>
  );
}
