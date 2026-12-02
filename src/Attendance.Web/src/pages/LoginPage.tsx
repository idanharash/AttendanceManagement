import { useState, type FormEvent } from 'react';
import { api } from '../api';

interface Props {
  notice?: string;
  onSignedIn: () => Promise<void>;
}

export function LoginPage({ notice, onSignedIn }: Props) {
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    setBusy(true);
    setError(undefined);
    // A CSRF token is bound to the user it was issued to; after an expired session the old one is invalid.
    await api.refreshCsrf();
    const response = await api.login(email.trim(), password);
    if (response.ok) {
      setPassword('');
      await onSignedIn();
    } else {
      setError(response.status === 0 ? 'The server could not be reached.' : 'Invalid email or password.');
    }
    setBusy(false);
  }

  return (
    <main className="login">
      <form className="panel stack" onSubmit={(e) => void submit(e)}>
        <h1>Attendance</h1>
        {notice && <p className="message">{notice}</p>}
        <label>
          Email
          <input type="email" autoComplete="username" required value={email} onChange={(e) => setEmail(e.target.value)} />
        </label>
        <label>
          Password
          <input
            type="password"
            autoComplete="current-password"
            required
            value={password}
            onChange={(e) => setPassword(e.target.value)}
          />
        </label>
        {error && <p className="message error">{error}</p>}
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Signing in…' : 'Sign in'}
        </button>
      </form>
    </main>
  );
}
