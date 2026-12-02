// Unresolved clock-in / clock-out operations, kept in sessionStorage so that a retry after a failure, a refresh or
// an expired session sends the SAME request ID (and the same confirmation details). The API stores the request ID
// with the shift and returns the stored shift for a repeated ID, so a retry never executes the operation twice.
//
// Key: attendance.pending.{tenantId}.{userId}.{operation}. An entry is only ever read for the signed-in user of
// the signed-in tenant, so an operation is never resumed for a different user or company.

export type Operation = 'clock-in' | 'clock-out';

export interface PendingOperation {
  operation: Operation;
  requestId: string;
  /** Confirmed clock-in only: the open shift the user agreed to mark incomplete. */
  closeOpenShiftId?: string;
  /** Confirmed clock-in only: that shift's local start, as shown in the confirmation dialog. */
  openShiftClockInLocal?: string;
  /**
   * Clock-out only: the open shift shown when the user clicked Clock out. Every retry sends this same ID, so a late
   * retry cannot close a newer shift opened in the meantime (the API answers 409 shift_changed instead).
   */
  expectedShiftId?: string;
}

export interface Owner {
  tenantId: string;
  userId: string;
}

const PREFIX = 'attendance.pending.';
const OPERATIONS: Operation[] = ['clock-in', 'clock-out'];

export function pendingKey(owner: Owner, operation: Operation): string {
  return `${PREFIX}${owner.tenantId}.${owner.userId}.${operation}`;
}

// sessionStorage can be unavailable or full (private modes, quotas); the UI must still work without it.
function storage(): Storage | undefined {
  try {
    return window.sessionStorage;
  } catch {
    return undefined;
  }
}

export function savePending(owner: Owner, pending: PendingOperation): void {
  try {
    storage()?.setItem(pendingKey(owner, pending.operation), JSON.stringify(pending));
  } catch {
    // Not persisted: the operation still runs, it just cannot be resumed after a refresh.
  }
}

export function removePending(owner: Owner, operation: Operation): void {
  try {
    storage()?.removeItem(pendingKey(owner, operation));
  } catch {
    // ignore
  }
}

function parse(raw: string | null, operation: Operation): PendingOperation | undefined {
  if (!raw) return undefined;
  try {
    const value = JSON.parse(raw) as Partial<PendingOperation>;
    if (value.operation !== operation || typeof value.requestId !== 'string' || value.requestId === '') return undefined;
    return {
      operation,
      requestId: value.requestId,
      ...(typeof value.closeOpenShiftId === 'string' ? { closeOpenShiftId: value.closeOpenShiftId } : {}),
      ...(typeof value.openShiftClockInLocal === 'string' ? { openShiftClockInLocal: value.openShiftClockInLocal } : {}),
      ...(typeof value.expectedShiftId === 'string' ? { expectedShiftId: value.expectedShiftId } : {}),
    };
  } catch {
    return undefined;
  }
}

/** The signed-in user's unresolved operation, if any. The UI allows only one at a time. */
export function loadPending(owner: Owner): PendingOperation | undefined {
  for (const operation of OPERATIONS) {
    let raw: string | null = null;
    try {
      raw = storage()?.getItem(pendingKey(owner, operation)) ?? null;
    } catch {
      return undefined;
    }
    const pending = parse(raw, operation);
    if (pending) return pending;
  }
  return undefined;
}

/** On explicit logout: forget this user's unresolved operations (other users' entries are left alone). */
export function clearPending(owner: Owner): void {
  for (const operation of OPERATIONS) removePending(owner, operation);
}
