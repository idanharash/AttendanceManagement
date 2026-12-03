import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type { ReportShift } from '../api';
import { closedShift, fakeApi, json, openShift, problem } from '../test/fakeApi';
import { ShiftsTable } from './ShiftsTable';
import { CorrectShiftDialog } from './CorrectShiftDialog';

const SHIFT_ID = '22222222-2222-2222-2222-222222222222';
const CORRECT = `POST /api/shifts/${SHIFT_ID}/correction`;
const HISTORY = `GET /api/shifts/${SHIFT_ID}/corrections`;

const incomplete: ReportShift = {
  employeeId: 'e',
  employeeName: 'Zurich Employee',
  employeeEmail: 'employee@zurich.example.com',
  shift: openShift({ status: 'Incomplete' }), // clock-in 2026-03-28 22:00 +01:00
  rowVersion: 'AAAAAAAAB9E=',
};

function renderDialog(onSaved = vi.fn()) {
  render(<CorrectShiftDialog row={incomplete} timeZoneId="Europe/Zurich" onSaved={onSaved} onClose={vi.fn()} />);
  return onSaved;
}

describe('CorrectShiftDialog', () => {
  it('sends the company wall times, the reason and the row version from the report', async () => {
    const user = userEvent.setup();
    const api = fakeApi({ [HISTORY]: () => json(200, []), [CORRECT]: () => json(200, { shift: closedShift(), rowVersion: 'x' }) });
    const onSaved = renderDialog();

    expect(screen.getByLabelText('Clock in')).toHaveValue('2026-03-28T22:00'); // as shown in the company zone
    expect(screen.getByLabelText('Clock out')).toHaveValue(''); // incomplete: no clock-out
    await user.type(screen.getByLabelText('Clock out'), '2026-03-29T06:00');
    await user.type(screen.getByLabelText('Reason'), 'Forgot to clock out');
    await user.click(screen.getByRole('button', { name: 'Save correction' }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    expect(api.callsTo(CORRECT)[0]!.body).toEqual({
      clockInLocal: '2026-03-28T22:00:00', // unchanged: the stored wall time with its seconds, so the server keeps it
      clockOutLocal: '2026-03-29T06:00',
      reason: 'Forgot to clock out',
      expectedRowVersion: 'AAAAAAAAB9E=',
    });
  });

  it('sends an edited time as entered', async () => {
    const user = userEvent.setup();
    const api = fakeApi({ [HISTORY]: () => json(200, []), [CORRECT]: () => json(200, { shift: closedShift(), rowVersion: 'x' }) });
    renderDialog();

    await user.clear(screen.getByLabelText('Clock in'));
    await user.type(screen.getByLabelText('Clock in'), '2026-03-28T21:30');
    await user.type(screen.getByLabelText('Clock out'), '2026-03-29T06:00');
    await user.type(screen.getByLabelText('Reason'), 'Started earlier');
    await user.click(screen.getByRole('button', { name: 'Save correction' }));

    await waitFor(() => expect(api.callsTo(CORRECT)).toHaveLength(1));
    expect(api.callsTo(CORRECT)[0]!.body?.clockInLocal).toBe('2026-03-28T21:30');
  });

  it.each([
    ['a changed shift', () => problem(409, 'shift_changed')],
    ['a validation error', () => problem(400, 'invalid_correction', { errors: { clockOutLocal: ['A corrected time cannot be in the future.'] } })],
  ])('shows %s and stays open', async (_, answer) => {
    const user = userEvent.setup();
    fakeApi({ [HISTORY]: () => json(200, []), [CORRECT]: answer });
    const onSaved = renderDialog();

    await user.type(screen.getByLabelText('Clock out'), '2026-03-29T06:00');
    await user.type(screen.getByLabelText('Reason'), 'Reason');
    await user.click(screen.getByRole('button', { name: 'Save correction' }));

    expect(await screen.findByText(/^Problem (409|400)/)).toBeInTheDocument();
    expect(onSaved).not.toHaveBeenCalled();
  });

  it('lists previous corrections with the original values', async () => {
    fakeApi({
      [HISTORY]: () =>
        json(200, [
          {
            id: 'c1',
            correctedAtUtc: '2026-03-30T08:00:00Z',
            correctedAtLocal: '2026-03-30T10:00:00+02:00',
            correctedByUserId: 'a',
            correctedByName: 'Zurich Admin',
            reason: 'Forgot to clock out',
            previousStatus: 'Incomplete',
            previousClockInLocal: '2026-03-28T22:00:00+01:00',
            previousClockInSource: 'ipgeolocation.io',
            previousClockOutLocal: null,
            previousClockOutSource: null,
            clockInLocal: '2026-03-28T22:00:00+01:00',
            clockOutLocal: '2026-03-29T06:00:00+02:00',
          },
        ]),
    });
    renderDialog();

    expect(await screen.findByText(/2026-03-30 10:00 UTC\+02:00 by Zurich Admin/)).toHaveTextContent(
      '2026-03-28 22:00 UTC+01:00 – — (Incomplete) → 2026-03-28 22:00 UTC+01:00 – 2026-03-29 06:00 UTC+02:00. Forgot to clock out',
    );
  });
});

describe('ShiftsTable correction button', () => {
  it('is offered for closed and incomplete shifts, never for an open one', async () => {
    const user = userEvent.setup();
    const onCorrect = vi.fn();
    render(
      <ShiftsTable
        rows={[
          { shift: openShift({ id: 'open' }) },
          { shift: closedShift({ id: 'closed' }) },
          { shift: openShift({ id: 'incomplete', status: 'Incomplete' }) },
        ]}
        onCorrect={onCorrect}
      />,
    );

    const buttons = screen.getAllByRole('button', { name: 'Correct' });
    expect(buttons).toHaveLength(2);
    await user.click(buttons[0]!);
    expect(onCorrect).toHaveBeenCalledWith('closed');
  });
});
