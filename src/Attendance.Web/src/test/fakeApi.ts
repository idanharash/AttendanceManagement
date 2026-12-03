import { vi } from 'vitest';
import type { Me, Shift } from '../api';

export interface Call {
  method: string;
  path: string;
  body: Record<string, unknown> | undefined;
  headers: Record<string, string>;
}

type Reply = Response | 'network-error' | Promise<Response | 'network-error'>;
type Handler = (call: Call) => Reply;

export const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
export const noContent = () => new Response(null, { status: 204 });
export const problem = (status: number, code?: string, extra: Record<string, unknown> = {}) =>
  new Response(JSON.stringify({ title: `Problem ${status}${code ? ` ${code}` : ''}`, status, code, ...extra }), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });

/** A request whose answer the test releases later (to observe the UI while a request is in flight). */
export function deferred() {
  let resolve!: (reply: Response | 'network-error') => void;
  const promise = new Promise<Response | 'network-error'>((r) => (resolve = r));
  return { promise, resolve };
}

/**
 * Replaces fetch. Handlers are keyed "METHOD /path" (without the query string); an array is answered in order and
 * its last entry repeats. Unknown requests fail the test.
 */
export function fakeApi(handlers: Record<string, Handler | Handler[]>) {
  const calls: Call[] = [];
  const queues = new Map(Object.entries(handlers).map(([k, v]) => [k, Array.isArray(v) ? [...v] : [v]]));

  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = typeof input === 'string' ? input : input.toString();
    const method = init?.method ?? 'GET';
    const call: Call = {
      method,
      path: url,
      body: init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : undefined,
      headers: { ...(init?.headers as Record<string, string> | undefined) },
    };
    calls.push(call);
    const key = `${method} ${url.split('?')[0]}`;
    const queue = queues.get(key);
    if (!queue || queue.length === 0) throw new Error(`Unexpected request: ${key}`);
    const handler = queue.length > 1 ? queue.shift()! : queue[0]!;
    const reply = await handler(call);
    if (reply === 'network-error') throw new TypeError('Failed to fetch');
    return reply;
  });
  vi.stubGlobal('fetch', fetchMock);

  return {
    calls,
    /** Requests to one endpoint, e.g. callsTo('POST /api/attendance/clock-in'). */
    callsTo: (key: string) => calls.filter((c) => `${c.method} ${c.path.split('?')[0]}` === key),
    /** Replaces the handlers of an endpoint. */
    set: (key: string, handler: Handler | Handler[]) => queues.set(key, Array.isArray(handler) ? [...handler] : [handler]),
  };
}

export const ZURICH_EMPLOYEE: Me = {
  id: '11111111-1111-1111-1111-111111111111',
  tenantId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
  email: 'employee@zurich.example.com',
  fullName: 'Zurich Employee',
  role: 'Employee',
  tenantName: 'Zurich Demo AG',
  timeZoneId: 'Europe/Zurich',
  simulatedTime: false,
};

export const owner = (me: Me) => ({ tenantId: me.tenantId, userId: me.id });

export function openShift(overrides: Partial<Shift> = {}): Shift {
  return {
    id: '22222222-2222-2222-2222-222222222222',
    status: 'Open',
    clockInUtc: '2026-03-28T21:00:00Z',
    clockInLocal: '2026-03-28T22:00:00+01:00',
    clockInSource: 'ipgeolocation.io',
    clockOutUtc: null,
    clockOutLocal: null,
    clockOutSource: null,
    duration: null,
    ...overrides,
  };
}

export function closedShift(overrides: Partial<Shift> = {}): Shift {
  return openShift({
    status: 'Closed',
    clockOutUtc: '2026-03-29T04:00:00Z',
    clockOutLocal: '2026-03-29T06:00:00+02:00',
    clockOutSource: 'ipgeolocation.io',
    duration: '07:00:00',
    ...overrides,
  });
}
