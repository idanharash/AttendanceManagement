import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { App, SESSION_ENDED } from './App';
import { TOO_MANY_ATTEMPTS } from './pages/LoginPage';
import { loadPending, savePending } from './pendingOperations';
import { fakeApi, json, noContent, openShift, owner, problem, ZURICH_EMPLOYEE as me } from './test/fakeApi';

const CLOCK_IN = 'POST /api/attendance/clock-in';

function csrf() {
  document.cookie = 'XSRF-TOKEN=token';
  return noContent();
}

async function signIn(user: ReturnType<typeof userEvent.setup>, email: string) {
  await user.type(screen.getByLabelText('Email'), email);
  await user.type(screen.getByLabelText('Password'), 'secret');
  await user.click(screen.getByRole('button', { name: 'Sign in' }));
}

describe('App', () => {
  it('shows the login screen without a session', async () => {
    fakeApi({ 'GET /api/auth/me': () => problem(401) });

    render(<App />);

    expect(await screen.findByRole('button', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.queryByText(SESSION_ENDED)).not.toBeInTheDocument();
  });

  it.each([
    [true, 1],
    [false, 0],
  ])('shows the demo mode banner only when time is simulated (%s)', async (simulatedTime, count) => {
    fakeApi({ 'GET /api/auth/me': () => json(200, { ...me, simulatedTime }), 'GET /api/attendance/current': () => noContent() });

    render(<App />);

    await screen.findByRole('button', { name: 'Clock in' });
    expect(screen.queryAllByText(/Demo Mode — Simulated Time Provider/)).toHaveLength(count);
  });

  it('tells the user to wait when sign-in is rate limited', async () => {
    const user = userEvent.setup();
    fakeApi({
      'GET /api/auth/csrf': csrf,
      'GET /api/auth/me': () => problem(401),
      'POST /api/auth/login': [() => problem(401), () => problem(429)],
    });
    render(<App />);
    await screen.findByRole('button', { name: 'Sign in' });

    await signIn(user, me.email);
    expect(await screen.findByText('Invalid email or password.')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Sign in' }));
    expect(await screen.findByText(TOO_MANY_ATTEMPTS)).toBeInTheDocument();
    expect(screen.queryByText('Invalid email or password.')).not.toBeInTheDocument();
  });

  it('on 401 returns to login, keeps the unresolved operation, and resumes it for the same user', async () => {
    const user = userEvent.setup();
    const api = fakeApi({
      'GET /api/auth/csrf': csrf,
      'GET /api/auth/me': () => json(200, me),
      'GET /api/attendance/current': () => noContent(),
      [CLOCK_IN]: [() => problem(401), () => json(200, openShift())],
      'POST /api/auth/login': () => noContent(),
    });
    render(<App />);

    await user.click(await screen.findByRole('button', { name: 'Clock in' }));

    expect(await screen.findByText(SESSION_ENDED)).toBeInTheDocument();
    const stored = loadPending(owner(me));
    expect(stored?.operation).toBe('clock-in');

    await signIn(user, me.email);

    expect(await screen.findByRole('alert')).toHaveTextContent('Unconfirmed clock in');
    await user.click(screen.getByRole('button', { name: 'Retry' }));
    await waitFor(() => expect(api.callsTo(CLOCK_IN)).toHaveLength(2));
    expect(api.callsTo(CLOCK_IN)[1]?.body?.requestId).toBe(stored?.requestId);
    expect(api.callsTo(CLOCK_IN)[1]?.headers['X-XSRF-TOKEN']).toBe('token');
  });

  it('does not resume the operation when a different user signs in on the same tab', async () => {
    const user = userEvent.setup();
    savePending(owner(me), { operation: 'clock-in', requestId: 'req-1' });
    const colleague = { ...me, id: '33333333-3333-3333-3333-333333333333', email: 'colleague@zurich.example.com' };
    const api = fakeApi({
      'GET /api/auth/csrf': csrf,
      'GET /api/auth/me': [() => problem(401), () => json(200, colleague)],
      'GET /api/attendance/current': () => noContent(),
      'POST /api/auth/login': () => noContent(),
    });
    render(<App />);
    await screen.findByRole('button', { name: 'Sign in' });

    await signIn(user, colleague.email);

    await waitFor(() => expect(screen.getByRole('button', { name: 'Clock in' })).toBeEnabled());
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(api.callsTo(CLOCK_IN)).toHaveLength(0);
    expect(loadPending(owner(me))?.requestId).toBe('req-1'); // still there for its own user
  });

  it("signing out forgets this user's unresolved operations", async () => {
    const user = userEvent.setup();
    savePending(owner(me), { operation: 'clock-out', requestId: 'req-1' });
    fakeApi({
      'GET /api/auth/csrf': csrf,
      'GET /api/auth/me': () => json(200, me),
      'GET /api/attendance/current': () => json(200, openShift()),
      'POST /api/auth/logout': () => noContent(),
    });
    render(<App />);

    await user.click(await screen.findByRole('button', { name: 'Sign out' }));

    expect(await screen.findByRole('button', { name: 'Sign in' })).toBeInTheDocument();
    expect(loadPending(owner(me))).toBeUndefined();
  });

  it('shows the admin tabs only to company admins', async () => {
    fakeApi({
      'GET /api/auth/csrf': csrf,
      'GET /api/auth/me': () => json(200, me),
      'GET /api/attendance/current': () => noContent(),
    });
    render(<App />);

    expect(await screen.findByRole('button', { name: 'My shifts' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Employees' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Report' })).not.toBeInTheDocument();
  });
});
