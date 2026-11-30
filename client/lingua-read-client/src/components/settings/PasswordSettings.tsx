import { useState } from 'react';
import { Alert, Button, Form } from 'react-bootstrap';
import { fetchApi } from '../../utils/api/client';
import { useAuthStore } from '../../utils/store';

export default function PasswordSettings() {
  const localMode = useAuthStore(state => state.localMode);
  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');
  if (localMode) return <Alert variant="info" className="mb-0">
    <h3 className="settings-subheading">Password-free local mode</h3>
    <p className="mb-0">This installation opens automatically on this computer. To require a password, disable local mode in the server configuration and restart. Existing passwords are preserved.</p>
  </Alert>;
  return <Form className="settings-control-group" onSubmit={async (event) => {
    event.preventDefault();
    setBusy(true); setMessage(''); setError('');
    try {
      await fetchApi('/auth/change-password', { method: 'POST', body: JSON.stringify({ currentPassword, newPassword }) });
      setCurrentPassword(''); setNewPassword('');
      setMessage('Password changed. Other sessions have been signed out.');
    } catch (err) { setError((err as Error).message); }
    finally { setBusy(false); }
  }}>
    <h3 className="settings-subheading">Change password</h3>
    <p className="text-muted small">Changing your password signs out other sessions. Logout signs out all devices. If you forget your password, ask the server operator to follow the recovery guide.</p>
    <Form.Group controlId="currentPassword" className="mb-2">
      <Form.Label>Current password</Form.Label>
      <Form.Control type="password" autoComplete="current-password" required value={currentPassword} onChange={e => setCurrentPassword(e.target.value)} />
    </Form.Group>
    <Form.Group controlId="newPassword" className="mb-3">
      <Form.Label>New password</Form.Label>
      <Form.Control type="password" autoComplete="new-password" minLength={12} required
        aria-describedby="settings-password-help" value={newPassword} onChange={e => setNewPassword(e.target.value)} />
      <Form.Text id="settings-password-help">Use at least 12 characters.</Form.Text>
    </Form.Group>
    {message && <Alert variant="success">{message}</Alert>}
    {error && <Alert variant="danger">{error}</Alert>}
    <Button type="submit" disabled={busy}>{busy ? 'Changing password...' : 'Change password'}</Button>
  </Form>;
}
