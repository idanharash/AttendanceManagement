// Contention: each of 10 virtual users owns one employee and fires bursts of 10 parallel requests at it
// (double clicks, several tabs, client retries racing the original):
//   1. 10 × clock-in with the SAME request ID   → all 200, one shift
//   2. 10 × clock-out with the SAME request ID  → all 200, the same closed shift
//   3. 10 × clock-in with DIFFERENT request IDs → exactly one 200, the rest 409 confirmation_required
//   4. 10 × clock-out with DIFFERENT request IDs → exactly one 200, the rest 409
//   5. the IDs from bursts 1 and 2 are sent again one by one → 200 replays
// Parallel requests with the same ID may each call the time provider before the first one commits; that is
// accepted by design. Database integrity is checked by the runner afterwards.
import http from 'k6/http';
import exec from 'k6/execution';
import { check } from 'k6';
import { Counter } from 'k6/metrics';
import {
  BASE, clockIn, clockInCreated, clockOut, clockOutCreated, commonOptions, createEmployees, headers, replays,
  signInAsEmployee, summary, track, uuidv4,
} from './common.js';

const EMPLOYEES = 10;
const ROUNDS = 5;
const BURST = 10;

/** Clock requests sent in bursts (replays excluded): the upper bound for time provider calls. */
const burstRequests = new Counter('burst_requests');

export const options = {
  ...commonOptions,
  batchPerHost: BURST,
  scenarios: { contention: { executor: 'per-vu-iterations', vus: EMPLOYEES, iterations: ROUNDS, maxDuration: '5m' } },
  // Contention is a correctness and integrity test: its latency is measured and reported, not enforced
  // (decision of 2026-12-02, DECISIONS.md section 5b). The 500 ms p95 target applies to the steady load.
  thresholds: {
    'http_req_duration{scenario:contention}': [], // no limit: only makes k6 report the scenario's latency
    server_errors: ['count==0'],
    checks: ['rate==1'],
  },
};

export function setup() {
  return { employees: createEmployees('c', EMPLOYEES / 2) };
}

let signedIn = false;

function burst(operation, requestIds, expectedShiftId) {
  const requests = requestIds.map((requestId) => ({
    method: 'POST',
    url: `${BASE}/api/attendance/${operation}`,
    body: JSON.stringify(operation === 'clock-out' ? { requestId, expectedShiftId } : { requestId }),
    params: { headers: headers(), tags: { name: `${operation} burst` } },
  }));
  burstRequests.add(requests.length);
  return http.batch(requests).map(track);
}

const same = (id) => Array.from({ length: BURST }, () => id);
const different = () => Array.from({ length: BURST }, () => uuidv4());
const ok = (responses) => responses.filter((r) => r.status === 200);
const conflicts = (responses) => responses.filter((r) => r.status === 409);

export default function (data) {
  if (!signedIn) {
    signInAsEmployee(data.employees[exec.vu.idInTest - 1].email);
    signedIn = true;
  }

  const inId = uuidv4();
  const sameIn = burst('clock-in', same(inId));
  const shiftId = sameIn[0].json('id');
  check(sameIn, { 'same-ID clock-ins all return the one shift': (rs) => rs.every((r) => r.status === 200 && r.json('id') === shiftId) });
  clockInCreated.add(1);

  const outId = uuidv4();
  const sameOut = burst('clock-out', same(outId), shiftId);
  check(sameOut, {
    'same-ID clock-outs all return the closed shift': (rs) => rs.every((r) => r.status === 200 && r.json('id') === shiftId && r.json('status') === 'Closed'),
  });
  clockOutCreated.add(1);

  const diffIn = burst('clock-in', different());
  check(diffIn, { 'different-ID clock-ins: one wins, the rest need confirmation': (rs) => ok(rs).length === 1 && conflicts(rs).length === BURST - 1 });
  clockInCreated.add(ok(diffIn).length);

  const diffOut = burst('clock-out', different(), ok(diffIn)[0]?.json('id'));
  check(diffOut, { 'different-ID clock-outs: one wins, the rest conflict': (rs) => ok(rs).length === 1 && conflicts(rs).length === BURST - 1 });
  clockOutCreated.add(ok(diffOut).length);

  // Sequential replays after the commits: answered from the database.
  check(clockIn(inId), { 'clock-in replay after commit': (r) => r.status === 200 && r.json('id') === shiftId });
  check(clockOut(outId, shiftId), { 'clock-out replay after commit': (r) => r.status === 200 && r.json('id') === shiftId });
  replays.add(2);
}

export function handleSummary(data) {
  return summary('contention', data);
}
