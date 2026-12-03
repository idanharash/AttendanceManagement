import { useCallback, useEffect, useRef, useState } from 'react';
import { api, setUnauthorizedHandler, type Me } from './api';
import { clearPending } from './pendingOperations';
import { ClockPage } from './pages/ClockPage';
import { EmployeesPage } from './pages/EmployeesPage';
import { LoginPage } from './pages/LoginPage';
import { MyShiftsPage } from './pages/MyShiftsPage';
import { ReportPage } from './pages/ReportPage';

type Tab = 'clock' | 'shifts' | 'employees' | 'report';

const TABS: { id: Tab; label: string; adminOnly: boolean }[] = [
  { id: 'clock', label: 'Clock', adminOnly: false },
  { id: 'shifts', label: 'My shifts', adminOnly: false },
  { id: 'employees', label: 'Employees', adminOnly: true },
  { id: 'report', label: 'Report', adminOnly: true },
];

export const SESSION_ENDED = 'Your session has ended. Sign in again; an unconfirmed clock request is kept.';

export function App() {
  // undefined = checking the session, null = signed out
  const [me, setMe] = useState<Me | null | undefined>(undefined);
  const [tab, setTab] = useState<Tab>('clock');
  const [notice, setNotice] = useState<string>();
  const signedIn = useRef(false);
  signedIn.current = !!me;

  const loadMe = useCallback(async () => {
    const response = await api.me();
    if (response.ok) {
      // Tokens are bound to the user: fetch a fresh one for this session.
      await api.refreshCsrf();
      setNotice(undefined);
      setTab('clock');
      setMe(response.data);
    } else {
      setMe(null);
      if (response.status !== 401) setNotice('The server could not be reached. Reload the page to try again.');
    }
  }, []);

  useEffect(() => {
    // A 401 on any request means the session ended (expired, signed out elsewhere, deactivated).
    // Unresolved clock operations stay in sessionStorage and reappear when the same user signs in again.
    setUnauthorizedHandler(() => {
      if (signedIn.current) setNotice(SESSION_ENDED);
      setMe(null);
    });
    void loadMe();
  }, [loadMe]);

  async function logout() {
    if (me) clearPending({ tenantId: me.tenantId, userId: me.id });
    await api.logout();
    await api.refreshCsrf();
    setNotice(undefined);
    setMe(null);
  }

  if (me === undefined) return <p className="muted center">Loading…</p>;
  if (me === null) return <LoginPage notice={notice} onSignedIn={loadMe} />;

  const isAdmin = me.role === 'CompanyAdmin';
  return (
    <>
      {me.simulatedTime && (
        <p className="demo-banner" role="status">
          Demo Mode — Simulated Time Provider. Clock times come from the server clock (source “demo-clock”), not from
          the external time APIs.
        </p>
      )}
      <div className="topbar">
        <div className="topbar-inner">
          <header>
            <div>
              <strong>{me.tenantName}</strong>
              <span className="muted"> · times in {me.timeZoneId}</span>
            </div>
            <div className="user">
              <span>
                {me.fullName} <span className="muted">({isAdmin ? 'Company admin' : 'Employee'})</span>
              </span>
              <button type="button" onClick={() => void logout()}>
                Sign out
              </button>
            </div>
          </header>
          <nav aria-label="Sections">
            {TABS.filter((t) => isAdmin || !t.adminOnly).map((t) => (
              <button
                key={t.id}
                type="button"
                className={tab === t.id ? 'tab active' : 'tab'}
                aria-current={tab === t.id ? 'page' : undefined}
                onClick={() => setTab(t.id)}
              >
                {t.label}
              </button>
            ))}
          </nav>
        </div>
      </div>
      <main className="app">
        {tab === 'clock' && <ClockPage me={me} />}
        {tab === 'shifts' && <MyShiftsPage me={me} />}
        {tab === 'employees' && isAdmin && <EmployeesPage me={me} />}
        {tab === 'report' && isAdmin && <ReportPage me={me} />}
      </main>
    </>
  );
}
