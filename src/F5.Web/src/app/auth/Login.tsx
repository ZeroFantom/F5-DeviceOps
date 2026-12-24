import { useState, type FormEvent } from 'react';
import { ApiError, login, messageOf, type Session } from '../../shared/api/api';
import { Icon } from '../Brand';

/** Clear the credential field before waiting for a response, including on failure. */
export function Login({ onLogin }: { onLogin: (session: Session) => void }) {
  const [busy, setBusy] = useState(false),
    [error, setError] = useState('');
  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (busy) return;
    setBusy(true);
    setError('');
    const f = e.currentTarget;
    const data = new FormData(f),
      secret = String(data.get('secret') || '');
    const field = f.elements.namedItem('secret');
    if (field instanceof HTMLInputElement) field.value = '';
    try {
      onLogin(await login(String(data.get('login') || '').trim(), secret));
    } catch (e) {
      setError(e instanceof ApiError && e.status === 401 ? 'Неверный логин, пароль или ключ.' : messageOf(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <form className="login" onSubmit={submit}>
      <div className="login-icon">
        <Icon path="M5 10h14v11H5z M8 10V7a4 4 0 0 1 8 0v3 M12 14v3" />
      </div>
      <h2>Вход в F5 DeviceOps</h2>
      <p>Личный аккаунт администратора. Для аварийного входа оставьте логин пустым.</p>
      <label>
        Логин
        <input name="login" autoComplete="username" />
      </label>
      <label>
        Пароль или ключ сервера
        <input name="secret" type="password" autoComplete="current-password" required />
      </label>
      <button disabled={busy}>{busy ? 'Вход…' : 'Войти'}</button>
      <p role="alert">{error}</p>
    </form>
  );
}
