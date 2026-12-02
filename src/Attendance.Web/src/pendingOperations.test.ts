import { describe, expect, it } from 'vitest';
import { clearPending, loadPending, pendingKey, removePending, savePending } from './pendingOperations';

const alice = { tenantId: 'tenant-a', userId: 'alice' };
const bob = { tenantId: 'tenant-a', userId: 'bob' };
const aliceInOtherTenant = { tenantId: 'tenant-b', userId: 'alice' };

describe('pending operations in sessionStorage', () => {
  it('uses one key per tenant, user and operation', () => {
    expect(pendingKey(alice, 'clock-in')).toBe('attendance.pending.tenant-a.alice.clock-in');
    expect(pendingKey(alice, 'clock-out')).toBe('attendance.pending.tenant-a.alice.clock-out');
  });

  it('keeps the request ID and the confirmation details', () => {
    const pending = { operation: 'clock-in' as const, requestId: 'r1', closeOpenShiftId: 's1', openShiftClockInLocal: '2026-03-28T22:00:00+01:00' };
    savePending(alice, pending);

    expect(loadPending(alice)).toEqual(pending);
  });

  it('keeps the shift a clock-out was started for', () => {
    const pending = { operation: 'clock-out' as const, requestId: 'r2', expectedShiftId: 's7' };
    savePending(alice, pending);

    expect(loadPending(alice)).toEqual(pending);
  });

  it('never returns another user or tenant an operation', () => {
    savePending(alice, { operation: 'clock-out', requestId: 'r1' });

    expect(loadPending(bob)).toBeUndefined();
    expect(loadPending(aliceInOtherTenant)).toBeUndefined();
  });

  it('removes only the given operation, and logout clears only that user', () => {
    savePending(alice, { operation: 'clock-out', requestId: 'r1' });
    savePending(bob, { operation: 'clock-in', requestId: 'r2' });

    removePending(alice, 'clock-in');
    expect(loadPending(alice)?.requestId).toBe('r1');

    clearPending(alice);
    expect(loadPending(alice)).toBeUndefined();
    expect(loadPending(bob)?.requestId).toBe('r2');
  });

  it('ignores corrupt or mismatched entries', () => {
    sessionStorage.setItem(pendingKey(alice, 'clock-in'), '{not json');
    sessionStorage.setItem(pendingKey(alice, 'clock-out'), JSON.stringify({ operation: 'clock-in', requestId: 'r1' }));

    expect(loadPending(alice)).toBeUndefined();
  });
});
