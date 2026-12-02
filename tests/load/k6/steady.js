// Steady load: 40 virtual users for 3 minutes. 36 employees (18 per tenant) clock in and out with think time,
// replay some requests sequentially (the response was "lost") and read their shifts; 4 admins read the report
// and the employee list. Every virtual user has its own employee, so each answer is predictable.
import exec from 'k6/execution';
import { check, sleep } from 'k6';
import {
  TENANTS, clockIn, clockInCreated, clockOut, clockOutCreated, commonOptions, createEmployees, get, monthRange,
  replays, signInAsAdmin, signInAsEmployee, summary, uuidv4,
} from './common.js';

const EMPLOYEES = 36;
const ADMINS = 4;

export const options = {
  ...commonOptions,
  scenarios: { steady: { executor: 'constant-vus', vus: EMPLOYEES + ADMINS, duration: '3m' } },
  thresholds: {
    'http_req_duration{scenario:steady}': ['p(95)<500'],
    server_errors: ['count==0'],
    checks: ['rate==1'],
  },
};

export function setup() {
  return { employees: createEmployees('s', EMPLOYEES / 2) };
}

let signedIn = false;

export default function (data) {
  const vu = exec.vu.idInTest; // 1-based
  if (vu <= EMPLOYEES) employee(data.employees[vu - 1]);
  else admin(TENANTS[vu % TENANTS.length]);
}

function employee(account) {
  if (!signedIn) {
    signInAsEmployee(account.email);
    signedIn = true;
  }

  const current = get('/api/attendance/current', 'current');
  check(current, { 'current answered': (r) => r.status === 200 || r.status === 204 });
  const open = current.status === 200;
  const openShiftId = open ? current.json('id') : undefined;

  const requestId = uuidv4();
  const res = open ? clockOut(requestId, openShiftId) : clockIn(requestId);
  if (check(res, { 'clock operation succeeded': (r) => r.status === 200 })) (open ? clockOutCreated : clockInCreated).add(1);

  // A quarter of the operations are sent again with the same request ID, as the UI's Retry does after a lost response.
  if (Math.random() < 0.25) {
    const replay = open ? clockOut(requestId, openShiftId) : clockIn(requestId);
    check(replay, { 'replay returns the same shift': (r) => r.status === 200 && r.json('id') === res.json('id') });
    replays.add(1);
  }

  if (exec.vu.iterationInScenario % 4 === 0) {
    check(get(`/api/attendance/shifts?${monthRange()}`, 'my shifts'), { 'my shifts answered': (r) => r.status === 200 });
  }
  sleep(0.5 + Math.random());
}

function admin(tenant) {
  if (!signedIn) {
    signInAsAdmin(tenant);
    signedIn = true;
  }
  check(get(`/api/reports/attendance?${monthRange()}`, 'report'), { 'report answered': (r) => r.status === 200 });
  check(get('/api/employees', 'employees'), { 'employees answered': (r) => r.status === 200 });
  sleep(1 + Math.random());
}

export function handleSummary(data) {
  return summary('steady', data);
}
