import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { api, problemMessage, type Employee, type Me, type Problem } from '../api';
import { ConfirmDialog } from '../components/ConfirmDialog';

const ROLE_LABEL: Record<string, string> = { CompanyAdmin: 'Company admin', Employee: 'Employee' };

/** Field messages from a validation problem, matched to a form field by name (case-insensitive). */
function fieldErrors(problem: Problem | undefined, field: string): string[] {
  if (!problem?.errors) return [];
  return Object.entries(problem.errors)
    .filter(([key]) => key.replace(/^\$\./, '').toLowerCase() === field.toLowerCase())
    .flatMap(([, messages]) => messages);
}

export function EmployeesPage({ me }: { me: Me }) {
  const [employees, setEmployees] = useState<Employee[]>();
  const [error, setError] = useState<string>();
  const [toDeactivate, setToDeactivate] = useState<Employee>();
  const [busy, setBusy] = useState(false);

  const [form, setForm] = useState({ email: '', fullName: '', password: '' });
  const [formProblem, setFormProblem] = useState<Problem>();
  const [created, setCreated] = useState<string>();

  const load = useCallback(async () => {
    const response = await api.employees();
    if (response.ok) {
      setEmployees(response.data);
      setError(undefined);
    } else if (response.status !== 401) {
      setError(problemMessage(response.problem));
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  async function create(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    setBusy(true);
    setCreated(undefined);
    const response = await api.createEmployee(form.email.trim(), form.fullName.trim(), form.password);
    setBusy(false);
    if (response.ok) {
      setFormProblem(undefined);
      setCreated(`${response.data.fullName} can now sign in.`);
      setForm({ email: '', fullName: '', password: '' });
      await load();
    } else if (response.status !== 401) {
      setFormProblem(response.problem);
    }
  }

  async function deactivate(employee: Employee) {
    setToDeactivate(undefined);
    setCreated(undefined);
    setBusy(true);
    const response = await api.deactivateEmployee(employee.id);
    setBusy(false);
    if (!response.ok && response.status !== 401) setError(problemMessage(response.problem));
    await load();
  }

  const generalProblem =
    formProblem && ['email', 'fullName', 'password'].every((f) => fieldErrors(formProblem, f).length === 0)
      ? problemMessage(formProblem)
      : formProblem?.title;

  return (
    <section className="panel">
      <h2>Employees</h2>
      {error && <p className="message error">{error}</p>}
      {employees && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th>Name</th>
                <th>Email</th>
                <th>Role</th>
                <th>Status</th>
                <th />
              </tr>
            </thead>
            <tbody>
              {employees.map((employee) => (
                <tr key={employee.id}>
                  <td>{employee.fullName}</td>
                  <td>{employee.email}</td>
                  <td>{ROLE_LABEL[employee.role] ?? employee.role}</td>
                  <td>
                    <span className={`badge ${employee.isActive ? 'closed' : 'incomplete'}`}>
                      {employee.isActive ? 'Active' : 'Deactivated'}
                    </span>
                  </td>
                  <td>
                    {employee.isActive && employee.id !== me.id && (
                      <button type="button" disabled={busy} onClick={() => setToDeactivate(employee)}>
                        Deactivate
                      </button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <h3>Add an employee</h3>
      <form className="stack" onSubmit={(e) => void create(e)} noValidate>
        {(['email', 'fullName', 'password'] as const).map((field) => (
          <label key={field}>
            {field === 'email' ? 'Email' : field === 'fullName' ? 'Full name' : 'Initial password'}
            <input
              type={field === 'password' ? 'password' : field === 'email' ? 'email' : 'text'}
              autoComplete={field === 'password' ? 'new-password' : 'off'}
              value={form[field]}
              onChange={(e) => setForm({ ...form, [field]: e.target.value })}
              aria-invalid={fieldErrors(formProblem, field).length > 0}
            />
            {fieldErrors(formProblem, field).map((m) => (
              <span key={m} className="field-error">
                {m}
              </span>
            ))}
          </label>
        ))}
        {generalProblem && <p className="message error">{generalProblem}</p>}
        {created && <p className="message ok">{created}</p>}
        <div>
          <button type="submit" className="primary" disabled={busy}>
            Add employee
          </button>
        </div>
      </form>

      {toDeactivate && (
        <ConfirmDialog
          title={`Deactivate ${toDeactivate.fullName}?`}
          confirmLabel="Deactivate"
          onCancel={() => setToDeactivate(undefined)}
          onConfirm={() => void deactivate(toDeactivate)}
        >
          <p>They can no longer sign in, and an open session ends within a minute. Their shifts stay in the reports.</p>
        </ConfirmDialog>
      )}
    </section>
  );
}
