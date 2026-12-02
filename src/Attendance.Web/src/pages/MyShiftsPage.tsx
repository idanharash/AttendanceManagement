import { useCallback, useEffect, useState } from 'react';
import { api, problemMessage, type Me, type Shift } from '../api';
import { DateRange } from '../components/DateRange';
import { ShiftsTable } from '../components/ShiftsTable';
import { currentMonthRange } from '../format';

export function MyShiftsPage({ me }: { me: Me }) {
  const [range, setRange] = useState(() => currentMonthRange(me.timeZoneId));
  const [shifts, setShifts] = useState<Shift[]>();
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);

  const load = useCallback(async (from: string, to: string) => {
    setBusy(true);
    const response = await api.myShifts(from, to);
    setBusy(false);
    if (response.ok) {
      setShifts(response.data);
      setError(undefined);
    } else if (response.status !== 401) {
      setError(problemMessage(response.problem));
    }
  }, []);

  // Load the default range once; later loads are triggered by the Show button.
  const [initial] = useState(range);
  useEffect(() => {
    void load(initial.from, initial.to);
  }, [load, initial]);

  return (
    <section className="panel">
      <h2>My shifts</h2>
      <DateRange {...range} onChange={setRange} onSubmit={() => void load(range.from, range.to)} busy={busy} />
      {error && <p className="message error">{error}</p>}
      {shifts && <ShiftsTable rows={shifts.map((shift) => ({ shift }))} />}
    </section>
  );
}
