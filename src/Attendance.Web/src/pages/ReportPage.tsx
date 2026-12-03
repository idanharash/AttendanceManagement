import { useEffect, useState } from 'react';
import { api, problemMessage, type AttendanceReport, type Employee, type Me } from '../api';
import { CorrectShiftDialog } from '../components/CorrectShiftDialog';
import { DateRange } from '../components/DateRange';
import { ShiftsTable } from '../components/ShiftsTable';
import { currentMonthRange, formatDuration } from '../format';

export function ReportPage({ me }: { me: Me }) {
  const [range, setRange] = useState(() => currentMonthRange(me.timeZoneId));
  const [employeeId, setEmployeeId] = useState('');
  const [employees, setEmployees] = useState<Employee[]>([]);
  const [report, setReport] = useState<AttendanceReport>();
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [correcting, setCorrecting] = useState<string>();

  useEffect(() => {
    void api.employees().then((r) => r.ok && setEmployees(r.data));
  }, []);

  async function load() {
    setBusy(true);
    const response = await api.report(range.from, range.to, employeeId || undefined);
    setBusy(false);
    if (response.ok) {
      setReport(response.data);
      setError(undefined);
    } else if (response.status !== 401) {
      setError(problemMessage(response.problem));
    }
  }

  return (
    <section className="panel">
      <h2>Attendance report</h2>
      <DateRange {...range} onChange={setRange} onSubmit={() => void load()} busy={busy}>
        <label>
          Employee
          <select value={employeeId} onChange={(e) => setEmployeeId(e.target.value)}>
            <option value="">All employees</option>
            {employees.map((e) => (
              <option key={e.id} value={e.id}>
                {e.fullName}
                {e.isActive ? '' : ' (deactivated)'}
              </option>
            ))}
          </select>
        </label>
      </DateRange>
      {error && <p className="message error">{error}</p>}

      {report && (
        <>
          <p className="muted">
            {report.from} to {report.to}, {report.timeZoneId}. Worked time counts closed shifts only; open and incomplete
            shifts are listed but not counted.
          </p>
          {report.employees.length > 0 && (
            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>Employee</th>
                    <th>Closed</th>
                    <th>Open</th>
                    <th>Incomplete</th>
                    <th>Worked time</th>
                  </tr>
                </thead>
                <tbody>
                  {report.employees.map((t) => (
                    <tr key={t.employeeId}>
                      <td>
                        {t.employeeName} <span className="muted">{t.employeeEmail}</span>
                      </td>
                      <td>{t.closedShifts}</td>
                      <td>{t.openShifts}</td>
                      <td>{t.incompleteShifts}</td>
                      <td>{formatDuration(t.workedTime)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          <h3>Shifts</h3>
          <ShiftsTable
            rows={report.shifts.map((s) => ({ shift: s.shift, employeeName: s.employeeName }))}
            showEmployee
            onCorrect={setCorrecting}
          />
        </>
      )}
      {report && correcting && (
        <CorrectShiftDialog
          row={report.shifts.find((s) => s.shift.id === correcting)!}
          timeZoneId={report.timeZoneId}
          onSaved={() => {
            setCorrecting(undefined);
            void load();
          }}
          onClose={() => setCorrecting(undefined)}
        />
      )}
    </section>
  );
}
