import { routes } from '../../config/protocol.ts';
import { request } from './http.ts';
import type { Session } from './session.ts';

export { ApiError, adminTransfer, messageOf } from './http.ts';
export { login, logout, restore, type Session, type WorkspacePreferences } from './session.ts';

/** Read an admin resource. The path is relative to the versioned admin API. */
export function readAdmin<T>(path: string, session: Session, signal?: AbortSignal) {
  return request<T>(routes.admin + path, { token: session.token, signal });
}

/** Perform exactly one POST. A timed-out command must not be repeated implicitly. */
export function writeAdmin<T>(path: string, session: Session, body?: unknown, signal?: AbortSignal) {
  return request<T>(routes.admin + path, { method: 'POST', token: session.token, body, signal });
}

/** Удаляет ресурс через административный API. Ответ может не содержать тело. */
export function deleteAdmin(path: string, session: Session) {
  return request<null>(routes.admin + path, { method: 'DELETE', token: session.token });
}
