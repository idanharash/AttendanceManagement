import { useEffect, useId, useState, type FormEvent } from 'react';
import { api, problemMessage, CORRECTION_REASON_MAX_LENGTH, type ReportShift, type ShiftCorrection } from '../api';
import { formatLocal, STATUS_LABEL } from '../format';

interface Props {
  row: ReportShift;
  timeZoneId: string;
  onSaved: () => void;
  onClose: () => void;
}

/** "2026-12-01T08:00:10.123+01:00" -> "2026-12-01T08:00": the wall time in the company zone, for datetime-local. */
const wallTime = (local: string | null) => local?.slice(0, 16) ?? '';

/**
 * What to send for a time field: the edited value, or, when the admin left it as shown, the stored wall time with its
 * seconds (without the offset), so the server keeps that timestamp and its source instead of rounding it to the minute.
 */
const toSend = (edited: string, stored: string | null) =>
  stored && edited === wallTime(stored) ? stored.replace(/(Z|[+-]\d{2}:\d{2})$/, '') : edited;

/**
 * An administrator sets both times of a closed or incomplete shift, with a reason. Times are wall times in the
 * company's time zone (not the browser's). The shift's row version from the report is sent back, so a shift changed
 * in the meantime is refused instead of overwritten. Shows the shift's correction history.
 */
export function CorrectShiftDialog({ row, timeZoneId, onSaved, onClose }: Props) {
  const titleId = useId();
  const { shift } = row;
  const [clockIn, setClockIn] = useState(wallTime(shift.clockInLocal));
  const [clockOut, setClockOut] = useState(wallTime(shift.clockOutLocal));
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [history, setHistory] = useState<ShiftCorrection[]>();

  useEffect(() => {
    void api.shiftCorrections(shift.id).then((r) => r.ok && setHistory(r.data));
  }, [shift.id]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    const response = await api.correctShift(shift.id, {
      clockInLocal: toSend(clockIn, shift.clockInLocal),
      clockOutLocal: toSend(clockOut, shift.clockOutLocal),
      reason,
      expectedRowVersion: row.rowVersion,
    });
    setBusy(false);
    if (response.ok) onSaved();
    else if (response.status !== 401) setError(problemMessage(response.problem));
  }

  return (
    <div className="backdrop">
      <form className="dialog" role="dialog" aria-modal="true" aria-labelledby={titleId} onSubmit={(e) => void submit(e)}>
        <h2 id={titleId}>Correct shift</h2>
        <p className="muted">
          {row.employeeName}, {STATUS_LABEL[shift.status] ?? shift.status}. Times in {timeZoneId}.
        </p>
        <label>
          Clock in
          <input type="datetime-local" required value={clockIn} onChange={(e) => setClockIn(e.target.value)} />
        </label>
        <label>
          Clock out
          <input type="datetime-local" required value={clockOut} onChange={(e) => setClockOut(e.target.value)} />
        </label>
        <label>
          Reason
          <textarea required maxLength={CORRECTION_REASON_MAX_LENGTH} value={reason} onChange={(e) => setReason(e.target.value)} />
        </label>
        {error && <p className="message error">{error}</p>}
        <div className="actions">
          <button type="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Saving…' : 'Save correction'}
          </button>
        </div>
        {history && history.length > 0 && (
          <>
            <h3>Previous corrections</h3>
            <ul className="history">
              {history.map((c) => (
                <li key={c.id}>
                  {formatLocal(c.correctedAtLocal)} by {c.correctedByName}: {formatLocal(c.previousClockInLocal)} –{' '}
                  {formatLocal(c.previousClockOutLocal)} ({c.previousStatus}) → {formatLocal(c.clockInLocal)} –{' '}
                  {formatLocal(c.clockOutLocal)}. <span className="muted">{c.reason}</span>
                </li>
              ))}
            </ul>
          </>
        )}
      </form>
    </div>
  );
}
