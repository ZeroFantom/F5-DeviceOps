import { useState } from 'react';
export function readTelegramProxy(data: FormData) {
  const mode = String(data.get('proxyMode') || '');
  return mode
    ? {
        mode,
        address: String(data.get('proxyAddress') || '').trim(),
        user: String(data.get('proxyUser') || ''),
        password: String(data.get('proxyPassword') || ''),
      }
    : undefined;
}
// Return field identifiers and fixed descriptions, never credential values.
export function telegramProxyError(data: FormData): { field: string; message: string } | null {
  const p = readTelegramProxy(data);
  if (!p || p.mode === 'system' || p.mode === 'direct') return null;
  const addressError = {
    field: 'proxyAddress',
    message: 'Укажите адрес прокси выбранного типа с портом, без реквизитов, пути, параметров или фрагмента.',
  };
  if (!['http', 'https', 'socks4', 'socks4a', 'socks5'].includes(p.mode))
    return { field: 'proxyMode', message: 'Выберите поддерживаемый тип прокси.' };
  try {
    const u = new URL(p.address);
    const port = u.port ? Number(u.port) : p.mode === 'http' ? 80 : p.mode === 'https' ? 443 : 0;
    if (
      p.address.length > 512 ||
      u.protocol !== p.mode + ':' ||
      !u.hostname ||
      port < 1 ||
      port > 65535 ||
      u.username ||
      u.password ||
      !['', '/'].includes(u.pathname) ||
      u.search ||
      u.hash
    )
      return addressError;
  } catch {
    return addressError;
  }
  if (p.user.length > 256) return { field: 'proxyUser', message: 'Логин прокси: не более 256 символов.' };
  if (p.password.length > 256)
    return { field: 'proxyPassword', message: 'Пароль прокси: не более 256 символов.' };
  if (p.password && !p.user)
    return { field: 'proxyUser', message: 'При заданном пароле необходимо указать логин прокси.' };
  if (p.password && (p.mode === 'socks4' || p.mode === 'socks4a'))
    return { field: 'proxyMode', message: 'SOCKS4/4a не поддерживает пароль; выберите SOCKS5.' };
  return null;
}
export function botTokenError(value: string, required: boolean) {
  const token = value.trim();
  return !token && !required
    ? ''
    : /^[0-9]{5,20}:[A-Za-z0-9_-]{20,100}$/.test(token)
      ? ''
      : 'Токен BotFather: числовой ID, двоеточие и секретная часть (20–100 символов).';
}
export function TelegramProxyFields({
  existing = false,
  busy = false,
}: {
  existing?: boolean;
  busy?: boolean;
}) {
  const [mode, setMode] = useState(existing ? '' : 'system');
  const custom = mode !== '' && mode !== 'system' && mode !== 'direct';
  return (
    <>
      <label>
        Подключение к Telegram
        <select name="proxyMode" value={mode} disabled={busy} onChange={(e) => setMode(e.target.value)}>
          {existing && <option value="">Оставить сохранённое подключение</option>}
          <option value="system">Системный прокси Windows</option>
          <option value="direct">Напрямую (без прокси)</option>
          <option value="http">HTTP</option>
          <option value="https">HTTPS</option>
          <option value="socks5">SOCKS5</option>
          <option value="socks4">SOCKS4</option>
          <option value="socks4a">SOCKS4a</option>
        </select>
      </label>
      {custom && (
        <>
          <label>
            Адрес прокси
            <input
              key={mode}
              name="proxyAddress"
              required
              maxLength={512}
              placeholder={mode + '://127.0.0.1:1080'}
              disabled={busy}
            />
          </label>
          <label>
            Логин прокси (необязательно)
            <input name="proxyUser" maxLength={256} autoComplete="off" disabled={busy} />
          </label>
          {mode !== 'socks4' && mode !== 'socks4a' && (
            <label>
              Пароль прокси (необязательно)
              <input
                name="proxyPassword"
                type="password"
                maxLength={256}
                autoComplete="new-password"
                disabled={busy}
              />
            </label>
          )}
        </>
      )}
      <p>Прокси применяется только к Telegram. Используйте доверенный сервер; TLS остаётся включён.</p>
    </>
  );
}
