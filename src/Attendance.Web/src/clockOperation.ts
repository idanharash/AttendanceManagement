import { api, problemMessage, type Shift } from './api';
import { removePending, savePending, type Owner, type PendingOperation } from './pendingOperations';

/** What the UI does next after sending a clock-in or clock-out. */
export type Outcome =
  | { kind: 'done'; shift: Shift }
  | { kind: 'confirm'; openShiftId: string; openShiftClockInLocal: string }
  | { kind: 'rejected'; message: string }
  | { kind: 'retry'; message: string }
  | { kind: 'signed-out' };

export const RETRY_MESSAGE = 'Your request was not confirmed. Retry sends the same request again; it is never recorded twice.';

/**
 * Sends one attempt of an operation. The operation is stored BEFORE the request leaves, so a refresh or a lost
 * response can be retried with the same request ID. It is removed only when the API gave a final answer:
 *  - 200: done;
 *  - 409 confirmation_required: the API answered, nothing changed; the user decides in the dialog;
 *  - other 4xx (400, 403, 409, 422): rejected, nothing changed by this request.
 * It is kept when the outcome is unknown or the request did not run, so the user can retry it:
 *  - network error or 5xx (including 503: no time provider answered, nothing stored);
 *  - 401: the session ended; after signing in again as the same user the operation is still there.
 */
export async function sendOperation(owner: Owner, pending: PendingOperation): Promise<Outcome> {
  savePending(owner, pending);

  const response =
    pending.operation === 'clock-in'
      ? await api.clockIn(pending.requestId, pending.closeOpenShiftId)
      : await api.clockOut(pending.requestId, pending.expectedShiftId);

  if (response.ok) {
    removePending(owner, pending.operation);
    return { kind: 'done', shift: response.data };
  }

  const { status, problem } = response;
  if (status === 401) return { kind: 'signed-out' };
  if (status === 0 || status >= 500) {
    const reason = status === 503 ? problem.title ?? 'The time service is unavailable.' : 'The server could not be reached.';
    return { kind: 'retry', message: `${reason} ${RETRY_MESSAGE}` };
  }

  removePending(owner, pending.operation);
  if (status === 409 && problem.code === 'confirmation_required' && problem.openShiftId && problem.openShiftClockInLocal) {
    return { kind: 'confirm', openShiftId: problem.openShiftId, openShiftClockInLocal: problem.openShiftClockInLocal };
  }
  return { kind: 'rejected', message: problemMessage(problem) };
}
