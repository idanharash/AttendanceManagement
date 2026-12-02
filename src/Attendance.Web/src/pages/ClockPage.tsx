import { useCallback, useEffect, useRef, useState } from 'react';
import { api, problemMessage, type Me, type Shift } from '../api';
import { RETRY_MESSAGE, sendOperation } from '../clockOperation';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { formatDuration, formatLocal } from '../format';
import { loadPending, removePending, type Operation, type Owner, type PendingOperation } from '../pendingOperations';

type Message = { tone: 'ok' | 'error'; text: string } | undefined;

interface Confirmation {
  openShiftId: string;
  openShiftClockInLocal: string;
}

/**
 * Clock in / clock out. The backend is the source of truth: the current shift is read from the API on load and
 * after every answer (success, conflict or rejection). There is no polling and no live clock.
 */
export function ClockPage({ me }: { me: Me }) {
  const owner: Owner = { tenantId: me.tenantId, userId: me.id };
  // undefined = loading, null = no open shift
  const [current, setCurrent] = useState<Shift | null | undefined>(undefined);
  const [loadError, setLoadError] = useState<string>();
  const [pending, setPending] = useState<PendingOperation | undefined>(() => loadPending(owner));
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<Message>();
  const [confirmation, setConfirmation] = useState<Confirmation>();
  // Set synchronously on the first click, before React re-renders the disabled button: a double click that
  // arrives in the same frame is ignored instead of starting a second operation with a second request ID.
  const inFlight = useRef(false);

  const refresh = useCallback(async () => {
    const response = await api.currentShift();
    if (response.ok) {
      setCurrent(response.status === 204 ? null : (response.data ?? null));
      setLoadError(undefined);
    } else if (response.status !== 401) {
      setLoadError(`Could not load your current status. ${problemMessage(response.problem)}`);
    }
  }, []);

  useEffect(() => {
    void refresh();
  }, [refresh]);

  async function run(operation: PendingOperation) {
    if (inFlight.current) return;
    inFlight.current = true;
    setBusy(true);
    setMessage(undefined);
    try {
      const outcome = await sendOperation(owner, operation);
      switch (outcome.kind) {
        case 'done':
          setPending(undefined);
          setMessage({
            tone: 'ok',
            text:
              operation.operation === 'clock-in'
                ? `Clocked in at ${formatLocal(outcome.shift.clockInLocal)}.`
                : `Clocked out at ${formatLocal(outcome.shift.clockOutLocal)}. Worked ${formatDuration(outcome.shift.duration)}.`,
          });
          await refresh();
          break;
        case 'confirm':
          setPending(undefined);
          setConfirmation({ openShiftId: outcome.openShiftId, openShiftClockInLocal: outcome.openShiftClockInLocal });
          await refresh();
          break;
        case 'rejected':
          setPending(undefined);
          setMessage({ tone: 'error', text: outcome.message });
          await refresh();
          break;
        case 'retry':
          setPending(operation);
          setMessage({ tone: 'error', text: outcome.message });
          break;
        case 'signed-out':
          // The app returns to the login screen; the operation stays stored for this user.
          break;
      }
    } finally {
      inFlight.current = false;
      setBusy(false);
    }
  }

  function start(operation: Operation, confirmed?: Confirmation) {
    if (inFlight.current) return;
    // One request ID per logical operation, created once; every retry of this operation reuses it, and a clock-out
    // keeps the shift it was started for.
    void run({
      operation,
      requestId: crypto.randomUUID(),
      ...(confirmed
        ? { closeOpenShiftId: confirmed.openShiftId, openShiftClockInLocal: confirmed.openShiftClockInLocal }
        : {}),
      ...(operation === 'clock-out' && current ? { expectedShiftId: current.id } : {}),
    });
  }

  function discard() {
    if (!pending || inFlight.current) return;
    removePending(owner, pending.operation);
    setPending(undefined);
    setMessage(undefined);
    void refresh();
  }

  const isOpen = current != null;
  const canClock = !busy && !pending && current !== undefined;

  return (
    <section className="panel">
      <h2>Clock</h2>

      {current === undefined && !loadError && <p className="muted">Loading…</p>}
      {loadError && <p className="message error">{loadError}</p>}
      {current !== undefined && (
        <p className="status" data-testid="status">
          {isOpen ? (
            <>
              <span className="badge open">Clocked in</span> since {formatLocal(current.clockInLocal)}
            </>
          ) : (
            <>
              <span className="badge">Not clocked in</span>
            </>
          )}
        </p>
      )}

      {pending ? (
        <div className="pending" role="alert">
          <p>
            <strong>Unconfirmed {pending.operation === 'clock-in' ? 'clock in' : 'clock out'}.</strong>{' '}
            {pending.closeOpenShiftId && (
              <>It also marks your open shift from {formatLocal(pending.openShiftClockInLocal)} as incomplete. </>
            )}
            {message?.tone === 'error' ? message.text : RETRY_MESSAGE}
          </p>
          <p className="muted">Discard if you no longer want it; your status above is always read from the server.</p>
          <div className="actions">
            <button type="button" className="primary" disabled={busy} onClick={() => void run(pending)}>
              {busy ? 'Sending…' : 'Retry'}
            </button>
            <button type="button" disabled={busy} onClick={discard}>
              Discard
            </button>
          </div>
        </div>
      ) : (
        <>
          <button
            type="button"
            className="primary big"
            disabled={!canClock}
            onClick={() => start(isOpen ? 'clock-out' : 'clock-in')}
          >
            {busy ? 'Sending…' : isOpen ? 'Clock out' : 'Clock in'}
          </button>
          {message && <p className={`message ${message.tone}`}>{message.text}</p>}
        </>
      )}

      {confirmation && (
        <ConfirmDialog
          title="You already have an open shift"
          confirmLabel="Mark it incomplete and clock in"
          onCancel={() => setConfirmation(undefined)}
          onConfirm={() => {
            const confirmed = confirmation;
            setConfirmation(undefined);
            start('clock-in', confirmed);
          }}
        >
          <p>
            Your shift that started at <strong>{formatLocal(confirmation.openShiftClockInLocal)}</strong> has no clock
            out. If you continue, it is kept as incomplete (no clock-out time, not counted in worked time) and a new shift
            starts now.
          </p>
        </ConfirmDialog>
      )}
    </section>
  );
}
