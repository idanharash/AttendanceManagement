import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { loadPending, savePending } from '../pendingOperations';
import {
  closedShift,
  deferred,
  fakeApi,
  json,
  noContent,
  openShift,
  owner,
  problem,
  ZURICH_EMPLOYEE as me,
} from '../test/fakeApi';
import { ClockPage } from './ClockPage';

const CLOCK_IN = 'POST /api/attendance/clock-in';
const CLOCK_OUT = 'POST /api/attendance/clock-out';
const CURRENT = 'GET /api/attendance/current';

const requestIds = (api: ReturnType<typeof fakeApi>, key: string) => api.callsTo(key).map((c) => c.body?.requestId);

describe('ClockPage', () => {
  it('shows the current shift in company time with its UTC offset', async () => {
    fakeApi({ [CURRENT]: () => json(200, openShift()) });

    render(<ClockPage me={me} />);

    expect(await screen.findByTestId('status')).toHaveTextContent('Clocked in since 2026-03-28 22:00 UTC+01:00');
    expect(screen.getByRole('button', { name: 'Clock out' })).toBeEnabled();
  });

  it('sends one request for a double click and disables the button while it is pending', async () => {
    const answer = deferred();
    const api = fakeApi({ [CURRENT]: [() => noContent(), () => json(200, openShift())], [CLOCK_IN]: () => answer.promise });
    render(<ClockPage me={me} />);
    const button = await screen.findByRole('button', { name: 'Clock in' });

    // Both clicks land before React re-renders the button as disabled.
    act(() => {
      button.click();
      button.click();
    });

    expect(api.callsTo(CLOCK_IN)).toHaveLength(1);
    expect(screen.getByRole('button', { name: 'Sending…' })).toBeDisabled();

    await act(async () => answer.resolve(json(200, openShift())));
    expect(await screen.findByText('Clocked in at 2026-03-28 22:00 UTC+01:00.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Clock out' })).toBeEnabled());
    expect(api.callsTo(CURRENT)).toHaveLength(2); // refreshed from the server after the answer
  });

  it.each([
    ['503', () => problem(503, 'time_unavailable')],
    ['a network error', () => 'network-error' as const],
  ])('after %s, Retry sends the same request ID and nothing else can start', async (_, failure) => {
    const user = userEvent.setup();
    const api = fakeApi({
      [CURRENT]: [() => json(200, openShift()), () => noContent()],
      [CLOCK_OUT]: [failure, () => json(200, closedShift())],
    });
    render(<ClockPage me={me} />);

    await user.click(await screen.findByRole('button', { name: 'Clock out' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Unconfirmed clock out');
    expect(screen.queryByRole('button', { name: /Clock (in|out)/ })).not.toBeInTheDocument();
    expect(loadPending(owner(me))?.operation).toBe('clock-out');

    await user.click(screen.getByRole('button', { name: 'Retry' }));

    expect(await screen.findByText('Clocked out at 2026-03-29 06:00 UTC+02:00. Worked 7 h 00 min.')).toBeInTheDocument();
    const [first, second] = requestIds(api, CLOCK_OUT);
    expect(second).toBe(first);
    expect(api.callsTo(CLOCK_OUT).map((c) => c.body?.expectedShiftId)).toEqual([openShift().id, openShift().id]);
    expect(loadPending(owner(me))).toBeUndefined();
  });

  it('a clock-out retried after a refresh still names the shift it was started for, and a 409 ends it', async () => {
    const user = userEvent.setup();
    savePending(owner(me), { operation: 'clock-out', requestId: 'req-1', expectedShiftId: 'shift-shown-before' });
    const api = fakeApi({
      [CURRENT]: [() => json(200, openShift({ id: 'newer-shift' })), () => json(200, openShift({ id: 'newer-shift' }))],
      [CLOCK_OUT]: () => problem(409, 'shift_changed'),
    });
    render(<ClockPage me={me} />);

    await user.click(await screen.findByRole('button', { name: 'Retry' }));

    await waitFor(() => expect(api.callsTo(CLOCK_OUT)).toHaveLength(1));
    expect(api.callsTo(CLOCK_OUT)[0]?.body).toEqual({ requestId: 'req-1', expectedShiftId: 'shift-shown-before' });
    await waitFor(() => expect(loadPending(owner(me))).toBeUndefined());
    await waitFor(() => expect(api.callsTo(CURRENT)).toHaveLength(2)); // reloaded from the server
    expect(await screen.findByRole('button', { name: 'Clock out' })).toBeEnabled();
  });

  it('after a refresh shows the unresolved operation and does not resend it by itself', async () => {
    const user = userEvent.setup();
    savePending(owner(me), {
      operation: 'clock-in',
      requestId: 'req-from-before-refresh',
      closeOpenShiftId: 'shift-0',
      openShiftClockInLocal: '2026-03-28T22:00:00+01:00',
    });
    const api = fakeApi({ [CURRENT]: () => json(200, openShift()), [CLOCK_IN]: () => json(200, openShift({ id: 'shift-1' })) });

    render(<ClockPage me={me} />);

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Unconfirmed clock in');
    expect(alert).toHaveTextContent('marks your open shift from 2026-03-28 22:00 UTC+01:00 as incomplete');
    await waitFor(() => expect(api.callsTo(CURRENT)).toHaveLength(1));
    expect(api.callsTo(CLOCK_IN)).toHaveLength(0);

    await user.click(screen.getByRole('button', { name: 'Retry' }));

    await waitFor(() => expect(api.callsTo(CLOCK_IN)).toHaveLength(1));
    expect(api.callsTo(CLOCK_IN)[0]?.body).toEqual({ requestId: 'req-from-before-refresh', closeOpenShiftId: 'shift-0' });
  });

  it('Discard forgets the operation and reloads the status from the server', async () => {
    const user = userEvent.setup();
    savePending(owner(me), { operation: 'clock-out', requestId: 'req-1' });
    const api = fakeApi({ [CURRENT]: [() => json(200, openShift()), () => json(200, closedShift())] });
    render(<ClockPage me={me} />);

    await user.click(await screen.findByRole('button', { name: 'Discard' }));

    expect(loadPending(owner(me))).toBeUndefined();
    await waitFor(() => expect(api.callsTo(CURRENT)).toHaveLength(2));
    expect(api.callsTo(CLOCK_OUT)).toHaveLength(0);
  });

  it("never shows another user's or tenant's unresolved operation", async () => {
    savePending({ tenantId: me.tenantId, userId: 'someone-else' }, { operation: 'clock-in', requestId: 'r1' });
    savePending({ tenantId: 'other-tenant', userId: me.id }, { operation: 'clock-in', requestId: 'r2' });
    fakeApi({ [CURRENT]: () => noContent() });

    render(<ClockPage me={me} />);

    await waitFor(() => expect(screen.getByRole('button', { name: 'Clock in' })).toBeEnabled());
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('asks for confirmation when a shift is already open, then sends a new request with closeOpenShiftId', async () => {
    const user = userEvent.setup();
    const api = fakeApi({
      [CURRENT]: [() => noContent(), () => json(200, openShift()), () => json(200, openShift({ id: 'shift-1' }))],
      [CLOCK_IN]: [
        () => problem(409, 'confirmation_required', { openShiftId: 'shift-0', openShiftClockInLocal: '2026-03-28T22:00:00+01:00' }),
        () => json(200, openShift({ id: 'shift-1' })),
      ],
    });
    render(<ClockPage me={me} />);

    await user.click(await screen.findByRole('button', { name: 'Clock in' }));

    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('2026-03-28 22:00 UTC+01:00');
    expect(loadPending(owner(me))).toBeUndefined();

    await user.click(screen.getByRole('button', { name: 'Mark it incomplete and clock in' }));

    await waitFor(() => expect(api.callsTo(CLOCK_IN)).toHaveLength(2));
    const [first, confirmed] = api.callsTo(CLOCK_IN);
    expect(confirmed?.body?.closeOpenShiftId).toBe('shift-0');
    expect(confirmed?.body?.requestId).not.toBe(first?.body?.requestId); // a new logical operation
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('Cancel in the confirmation dialog sends nothing', async () => {
    const user = userEvent.setup();
    const api = fakeApi({
      [CURRENT]: [() => noContent(), () => json(200, openShift())],
      [CLOCK_IN]: () => problem(409, 'confirmation_required', { openShiftId: 'shift-0', openShiftClockInLocal: '2026-03-28T22:00:00+01:00' }),
    });
    render(<ClockPage me={me} />);
    await user.click(await screen.findByRole('button', { name: 'Clock in' }));

    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Cancel' }));

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(api.callsTo(CLOCK_IN)).toHaveLength(1);
  });

  it('a confirmed clock-in that fails keeps its confirmation for the retry', async () => {
    const user = userEvent.setup();
    fakeApi({
      [CURRENT]: [() => noContent(), () => json(200, openShift())],
      [CLOCK_IN]: [
        () => problem(409, 'confirmation_required', { openShiftId: 'shift-0', openShiftClockInLocal: '2026-03-28T22:00:00+01:00' }),
        () => problem(503, 'time_unavailable'),
      ],
    });
    render(<ClockPage me={me} />);
    await user.click(await screen.findByRole('button', { name: 'Clock in' }));
    await user.click(await screen.findByRole('button', { name: 'Mark it incomplete and clock in' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('marks your open shift from 2026-03-28 22:00 UTC+01:00');
    expect(loadPending(owner(me))).toMatchObject({ closeOpenShiftId: 'shift-0', openShiftClockInLocal: '2026-03-28T22:00:00+01:00' });
  });

  it('shows a rejection and reloads the status from the server', async () => {
    const user = userEvent.setup();
    const api = fakeApi({
      [CURRENT]: [() => json(200, openShift()), () => noContent()],
      [CLOCK_OUT]: () => problem(409, 'no_open_shift'),
    });
    render(<ClockPage me={me} />);

    await user.click(await screen.findByRole('button', { name: 'Clock out' }));

    expect(await screen.findByText('Problem 409 no_open_shift')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Clock in' })).toBeEnabled());
    expect(api.callsTo(CURRENT)).toHaveLength(2);
    expect(loadPending(owner(me))).toBeUndefined();
  });
});
