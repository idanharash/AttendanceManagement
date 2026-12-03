import type { Shift } from '../api';
import { formatDuration, formatLocal, STATUS_LABEL } from '../format';

interface Row {
  shift: Shift;
  employeeName?: string;
}

interface Props {
  rows: Row[];
  showEmployee?: boolean;
  /** When set, closed and incomplete shifts get a Correct button (company admins). */
  onCorrect?: (shiftId: string) => void;
}

export function ShiftsTable({ rows, showEmployee = false, onCorrect }: Props) {
  if (rows.length === 0) return <p className="muted">No shifts in this period.</p>;
  return (
    <div className="table-wrap">
      <table>
        <thead>
          <tr>
            {showEmployee && <th>Employee</th>}
            <th>Clock in</th>
            <th>Clock out</th>
            <th>Duration</th>
            <th>Status</th>
            <th>Time source</th>
            {onCorrect && <th />}
          </tr>
        </thead>
        <tbody>
          {rows.map(({ shift, employeeName }) => (
            <tr key={shift.id}>
              {showEmployee && <td>{employeeName}</td>}
              <td className="time">{formatLocal(shift.clockInLocal)}</td>
              <td className="time">{formatLocal(shift.clockOutLocal)}</td>
              <td>{formatDuration(shift.duration)}</td>
              <td>
                <span className={`badge ${shift.status.toLowerCase()}`}>{STATUS_LABEL[shift.status] ?? shift.status}</span>
              </td>
              <td className="muted">
                {shift.clockInSource}
                {shift.clockOutSource && shift.clockOutSource !== shift.clockInSource ? ` / ${shift.clockOutSource}` : ''}
              </td>
              {onCorrect && (
                <td>
                  {shift.status !== 'Open' && (
                    <button type="button" onClick={() => onCorrect(shift.id)}>
                      Correct
                    </button>
                  )}
                </td>
              )}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
