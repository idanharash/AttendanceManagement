// The only module that talks to the API. Same origin: the session cookie is sent automatically;
// every POST carries the CSRF token from the XSRF-TOKEN cookie in the X-XSRF-TOKEN header.

export interface Me {
  id: string;
  tenantId: string;
  email: string;
  fullName: string;
  role: 'CompanyAdmin' | 'Employee' | string;
  tenantName: string;
  timeZoneId: string;
  /** Demo mode only (Demo environment): times come from a simulated clock, not the external time providers. */
  simulatedTime: boolean;
}

export type ShiftStatus = 'Open' | 'Closed' | 'Incomplete';

export interface Shift {
  id: string;
  status: ShiftStatus;
  clockInUtc: string;
  clockInLocal: string;
  clockInSource: string;
  clockOutUtc: string | null;
  clockOutLocal: string | null;
  clockOutSource: string | null;
  duration: string | null;
}

export interface Employee {
  id: string;
  email: string;
  fullName: string;
  role: string;
  isActive: boolean;
}

export interface EmployeeTotal {
  employeeId: string;
  employeeName: string;
  employeeEmail: string;
  closedShifts: number;
  openShifts: number;
  incompleteShifts: number;
  workedTime: string;
}

export interface ReportShift {
  employeeId: string;
  employeeName: string;
  employeeEmail: string;
  shift: Shift;
  /** Opaque; sent back as `expectedRowVersion` with a correction. */
  rowVersion: string;
}

/** A correction's reason, at most this many characters (the API's limit). */
export const CORRECTION_REASON_MAX_LENGTH = 500;

export interface CorrectionInput {
  /** Local wall times in the company's time zone, "YYYY-MM-DDTHH:mm", no offset. */
  clockInLocal: string;
  clockOutLocal: string;
  reason: string;
  expectedRowVersion: string;
}

export interface CorrectedShift {
  shift: Shift;
  rowVersion: string;
}

export interface ShiftCorrection {
  id: string;
  correctedAtUtc: string;
  correctedAtLocal: string;
  correctedByUserId: string;
  correctedByName: string;
  reason: string;
  previousStatus: ShiftStatus;
  previousClockInLocal: string;
  previousClockInSource: string;
  previousClockOutLocal: string | null;
  previousClockOutSource: string | null;
  clockInLocal: string;
  clockOutLocal: string;
}

export interface AttendanceReport {
  from: string;
  to: string;
  timeZoneId: string;
  employees: EmployeeTotal[];
  shifts: ReportShift[];
}

/** An RFC 9457 problem response; attendance errors add `code` and, for `confirmation_required`, the open shift. */
export interface Problem {
  title?: string;
  code?: string;
  errors?: Record<string, string[]>;
  openShiftId?: string;
  openShiftClockInLocal?: string;
}

/** `status` 0 means the request got no HTTP response (network error, server down). */
export type ApiResponse<T> =
  | { ok: true; status: number; data: T }
  | { ok: false; status: number; problem: Problem };

export const CSRF_COOKIE = 'XSRF-TOKEN';
export const CSRF_HEADER = 'X-XSRF-TOKEN';

let onUnauthorized: () => void = () => {};

/** Called on any 401 from a signed-in request: the session has ended. */
export function setUnauthorizedHandler(handler: () => void): void {
  onUnauthorized = handler;
}

function readCookie(name: string): string | undefined {
  const prefix = `${name}=`;
  const cookie = document.cookie.split('; ').find((c) => c.startsWith(prefix));
  return cookie ? decodeURIComponent(cookie.slice(prefix.length)) : undefined;
}

async function request<T>(method: 'GET' | 'POST', path: string, body?: unknown): Promise<ApiResponse<T>> {
  const headers: Record<string, string> = { Accept: 'application/json' };
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  if (method !== 'GET') {
    const token = readCookie(CSRF_COOKIE);
    if (token) headers[CSRF_HEADER] = token;
  }

  let response: Response;
  try {
    response = await fetch(path, {
      method,
      headers,
      credentials: 'same-origin',
      body: body === undefined ? undefined : JSON.stringify(body),
    });
  } catch {
    return { ok: false, status: 0, problem: { title: 'The server could not be reached.' } };
  }

  let json: unknown = undefined;
  if (response.headers.get('Content-Type')?.includes('json')) {
    try {
      json = await response.json();
    } catch {
      json = undefined;
    }
  }

  if (response.ok) return { ok: true, status: response.status, data: json as T };

  if (response.status === 401 && path !== '/api/auth/login') onUnauthorized();
  const problem: Problem = (json && typeof json === 'object' ? json : {}) as Problem;
  // A gateway or proxy error has no problem body.
  if (!problem.title && response.status >= 500) problem.title = 'The server is not available. Try again later.';
  return { ok: false, status: response.status, problem };
}

export const api = {
  /** Issues the CSRF token cookie. Tokens are bound to the signed-in user: call it again after login and logout. */
  refreshCsrf: () => request<void>('GET', '/api/auth/csrf'),
  login: (email: string, password: string) => request<void>('POST', '/api/auth/login', { email, password }),
  logout: () => request<void>('POST', '/api/auth/logout'),
  me: () => request<Me>('GET', '/api/auth/me'),

  currentShift: () => request<Shift | undefined>('GET', '/api/attendance/current'),
  clockIn: (requestId: string, closeOpenShiftId?: string) =>
    request<Shift>('POST', '/api/attendance/clock-in', { requestId, closeOpenShiftId: closeOpenShiftId ?? null }),
  clockOut: (requestId: string, expectedShiftId?: string) =>
    request<Shift>('POST', '/api/attendance/clock-out', { requestId, expectedShiftId: expectedShiftId ?? null }),
  myShifts: (from: string, to: string) =>
    request<Shift[]>('GET', `/api/attendance/shifts?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`),

  employees: () => request<Employee[]>('GET', '/api/employees'),
  createEmployee: (email: string, fullName: string, password: string) =>
    request<Employee>('POST', '/api/employees', { email, fullName, password }),
  deactivateEmployee: (id: string) => request<void>('POST', `/api/employees/${encodeURIComponent(id)}/deactivate`),

  report: (from: string, to: string, employeeId?: string) => {
    const query = new URLSearchParams({ from, to });
    if (employeeId) query.set('employeeId', employeeId);
    return request<AttendanceReport>('GET', `/api/reports/attendance?${query}`);
  },
  correctShift: (shiftId: string, input: CorrectionInput) =>
    request<CorrectedShift>('POST', `/api/shifts/${encodeURIComponent(shiftId)}/correction`, input),
  shiftCorrections: (shiftId: string) =>
    request<ShiftCorrection[]>('GET', `/api/shifts/${encodeURIComponent(shiftId)}/corrections`),
};

/** A message for the user: the problem's title, plus field messages for validation errors. */
export function problemMessage(problem: Problem): string {
  const fields = Object.values(problem.errors ?? {}).flat();
  return [problem.title ?? 'Something went wrong.', ...fields].join(' ');
}
