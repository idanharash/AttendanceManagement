// Shared helpers for the load-test scripts. The API is the real one; only the time providers are WireMock stubs.
import http from 'k6/http';
import { check, fail } from 'k6';
import { Counter } from 'k6/metrics';

export const BASE = __ENV.BASE_URL || 'https://host.docker.internal:7093';
const RUN_ID = __ENV.RUN_ID || 'local';
const EMPLOYEE_PASSWORD = __ENV.LOADTEST_EMPLOYEE_PASSWORD;
const DEMO_PASSWORD = __ENV.DEMO_PASSWORD;

export const TENANTS = [
  { admin: 'admin@zurich.example.com', domain: 'zurich.example.com' },
  { admin: 'admin@newyork.example.com', domain: 'newyork.example.com' },
];

/** 5xx answers and requests without any answer: the run must have none. */
export const serverErrors = new Counter('server_errors');
export const clockInCreated = new Counter('clock_in_created');
export const clockOutCreated = new Counter('clock_out_created');
export const replays = new Counter('clock_replays');

export const commonOptions = {
  insecureSkipTLSVerify: true, // the development certificate is issued for localhost, not host.docker.internal
  noCookiesReset: true,        // each virtual user keeps its session across iterations
  setupTimeout: '180s',
  summaryTrendStats: ['avg', 'min', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
};

export function track(res) {
  if (res.status === 0 || res.status >= 500) serverErrors.add(1, { endpoint: res.request.url.split('?')[0].replace(BASE, '') });
  return res;
}

function csrfToken() {
  const cookies = http.cookieJar().cookiesForURL(BASE)['XSRF-TOKEN'];
  return cookies && cookies[0];
}

export function refreshCsrf() {
  track(http.get(`${BASE}/api/auth/csrf`, { tags: { name: 'csrf' } }));
}

export function headers() {
  return { 'Content-Type': 'application/json', 'X-XSRF-TOKEN': csrfToken() };
}

export function post(path, body, name) {
  return track(http.post(`${BASE}${path}`, JSON.stringify(body), { headers: headers(), tags: { name } }));
}

export function get(path, name) {
  return track(http.get(`${BASE}${path}`, { tags: { name } }));
}

/** Signs in on this virtual user's cookie jar. The CSRF token is bound to the user, so it is refreshed afterwards. */
export function signIn(email, password) {
  refreshCsrf();
  const res = post('/api/auth/login', { email, password }, 'login');
  if (!check(res, { 'sign-in succeeded': (r) => r.status === 204 })) fail(`sign-in failed with ${res.status}`);
  refreshCsrf();
}

export function signInAsEmployee(email) {
  signIn(email, EMPLOYEE_PASSWORD);
}

export function signInAsAdmin(tenant) {
  signIn(tenant.admin, DEMO_PASSWORD);
}

/** Creates `perTenant` employees in each demo tenant through the admin API; returns them in tenant-alternating order. */
export function createEmployees(group, perTenant) {
  const created = TENANTS.map(() => []);
  TENANTS.forEach((tenant, t) => {
    http.cookieJar().clear(BASE);
    signInAsAdmin(tenant);
    for (let i = 0; i < perTenant; i++) {
      const email = `load-${group}-${RUN_ID}-${i}@${tenant.domain}`;
      const res = post('/api/employees', { email, fullName: `Load ${group} ${i}`, password: EMPLOYEE_PASSWORD }, 'create employee');
      if (!check(res, { 'employee created': (r) => r.status === 201 })) fail(`creating ${email} failed with ${res.status}`);
      created[t].push({ email, tenant: t });
    }
  });
  http.cookieJar().clear(BASE);
  const employees = [];
  for (let i = 0; i < perTenant; i++) TENANTS.forEach((_, t) => employees.push(created[t][i]));
  return employees;
}

export function clockIn(requestId, closeOpenShiftId) {
  return post('/api/attendance/clock-in', { requestId, closeOpenShiftId }, 'clock-in');
}

/** Clock-out of the shift the caller saw open (the API requires it, as the UI sends it). */
export function clockOut(requestId, expectedShiftId) {
  return post('/api/attendance/clock-out', { requestId, expectedShiftId }, 'clock-out');
}

export const uuidv4 = () => crypto.randomUUID();

export function monthRange() {
  // Browser-style date filter: the client's clock only pre-fills the report range, as in the web UI.
  const now = new Date();
  const from = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), 1)).toISOString().slice(0, 10);
  const to = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth() + 1, 0)).toISOString().slice(0, 10);
  return `from=${from}&to=${to}`;
}

export function summary(name, data) {
  return { [`/results/${name}.json`]: JSON.stringify(data, null, 2), stdout: `\n${name}: summary written to results/${name}.json\n` };
}
