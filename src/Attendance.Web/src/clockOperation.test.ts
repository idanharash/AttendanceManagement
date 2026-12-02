import { describe, expect, it } from 'vitest';
import { sendOperation } from './clockOperation';
import { loadPending, pendingKey } from './pendingOperations';
import { closedShift, deferred, fakeApi, json, openShift, owner, problem, ZURICH_EMPLOYEE } from './test/fakeApi';

const me = owner(ZURICH_EMPLOYEE);
const clockIn = { operation: 'clock-in' as const, requestId: 'req-1' };

describe('sendOperation', () => {
  it('stores the operation before the request is sent', async () => {
    const answer = deferred();
    fakeApi({ 'POST /api/attendance/clock-in': () => answer.promise });

    const sending = sendOperation(me, clockIn);
    // In flight: a refresh now would find the operation with its request ID.
    expect(sessionStorage.getItem(pendingKey(me, 'clock-in'))).toContain('req-1');

    answer.resolve(json(200, openShift()));
    await sending;
  });

  it('sends the request ID, the CSRF header and the confirmation', async () => {
    document.cookie = 'XSRF-TOKEN=token-1';
    const api = fakeApi({ 'POST /api/attendance/clock-in': () => json(200, openShift()) });

    await sendOperation(me, { ...clockIn, closeOpenShiftId: 'shift-0', openShiftClockInLocal: 'x' });

    const [call] = api.calls;
    expect(call?.body).toEqual({ requestId: 'req-1', closeOpenShiftId: 'shift-0' });
    expect(call?.headers['X-XSRF-TOKEN']).toBe('token-1');
  });

  it.each([
    ['200', () => json(200, closedShift()), 'done'],
    ['409 no_open_shift', () => problem(409, 'no_open_shift'), 'rejected'],
    ['409 shift_changed', () => problem(409, 'shift_changed'), 'rejected'],
    ['422 request_id_reused', () => problem(422, 'request_id_reused'), 'rejected'],
    ['400 validation', () => problem(400), 'rejected'],
  ])('removes the operation after a final answer: %s', async (_, reply, kind) => {
    fakeApi({ 'POST /api/attendance/clock-out': reply });

    const outcome = await sendOperation(me, { operation: 'clock-out', requestId: 'req-2' });

    expect(outcome.kind).toBe(kind);
    expect(loadPending(me)).toBeUndefined();
  });

  it('returns the open shift for confirmation_required and removes the operation', async () => {
    fakeApi({
      'POST /api/attendance/clock-in': () =>
        problem(409, 'confirmation_required', { openShiftId: 'shift-0', openShiftClockInLocal: '2026-03-28T22:00:00+01:00' }),
    });

    const outcome = await sendOperation(me, clockIn);

    expect(outcome).toEqual({ kind: 'confirm', openShiftId: 'shift-0', openShiftClockInLocal: '2026-03-28T22:00:00+01:00' });
    expect(loadPending(me)).toBeUndefined();
  });

  it.each([
    ['503 time unavailable', () => problem(503, 'time_unavailable'), 'retry'],
    ['500', () => problem(500), 'retry'],
    ['network error', () => 'network-error' as const, 'retry'],
    ['401 session ended', () => problem(401), 'signed-out'],
  ])('keeps the operation with its request ID when the outcome is unknown: %s', async (_, reply, kind) => {
    fakeApi({ 'POST /api/attendance/clock-in': reply });

    const outcome = await sendOperation(me, clockIn);

    expect(outcome.kind).toBe(kind);
    expect(loadPending(me)).toEqual(clockIn);
  });
});
