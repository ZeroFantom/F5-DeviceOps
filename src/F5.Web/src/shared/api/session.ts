import { routes } from '../../config/protocol.ts';
import { ApiError, request } from './http.ts';

type Layout = 'overview' | 'hall' | 'duty';
export interface WorkspacePreferences {
  layout: Layout;
  simpleLayout: Layout;
  simple: boolean;
  cards: boolean;
  order: string[];
}

/** Session state lives in memory. Server-side restoration uses the same-origin cookie. */
export interface Session {
  token: string;
  role: 'admin';
  expiresAt: string | null;
  name?: string;
  accountId?: string | null;
  workspace?: WorkspacePreferences | null;
}

const adminSession = routes.admin + '/session';

/** Отклоняет просроченный, неполный или неадминистративный сеанс до показа панели управления. */
function validate(value: Session | null): Session {
  const expiry = value?.expiresAt == null ? null : Date.parse(value.expiresAt);
  if (
    !value ||
    typeof value.token !== 'string' ||
    !value.token.startsWith('f5-session:') ||
    value.role !== 'admin' ||
    (expiry !== null && (!Number.isFinite(expiry) || expiry <= Date.now()))
  ) {
    throw new Error('Некорректная сессия сервера');
  }
  return value;
}

/** Only an absent or expired session goes directly to login. Connection errors remain visible. */
export async function restore(signal: AbortSignal): Promise<Session | null> {
  try {
    const result = await request<Session | null>(adminSession, {
      headers: { 'X-F5-Session': 'restore' },
      signal,
    });
    return result ? validate(result) : null;
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) return null;
    throw error;
  }
}

/** Personal accounts and emergency keys use separate authentication endpoints. */
export async function login(name: string, secret: string): Promise<Session> {
  const response = name
    ? await request<Session>(routes.auth + '/session', {
        method: 'POST',
        body: { login: name, password: secret },
      })
    : await request<Session>(adminSession, { method: 'POST', token: secret.trim() });
  return validate(response);
}

/** Завершает текущий сеанс на сервере и отзывает возможность его восстановления. */
export function logout(session: Session) {
  return request<null>(adminSession, { method: 'DELETE', token: session.token });
}
