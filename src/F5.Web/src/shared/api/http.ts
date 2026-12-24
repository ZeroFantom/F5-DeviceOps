import { routes } from '../../config/protocol.ts';

export interface JsonOptions {
  method?: 'GET' | 'POST' | 'DELETE';
  signal?: AbortSignal;
  token?: string;
  body?: unknown;
  headers?: Record<string, string>;
}

/** Structured server error. The optional code identifies a domain-specific conflict. */
export class ApiError extends Error {
  readonly status: number;
  readonly code?: string;
  constructor(status: number, message?: string, code?: string) {
    super(message || (status === 401 ? 'Сессия истекла. Войдите снова.' : 'Ошибка HTTP ' + status));
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
  }
}

/** Send credentials only to local API paths. A redirect never receives the request body or token. */
function send(url: string, token: string | undefined, options: RequestInit): Promise<Response> {
  const headers = new Headers(options.headers);
  if (token) headers.set('Authorization', 'Bearer ' + token);
  return fetch(url, {
    ...options,
    headers,
    mode: 'same-origin',
    credentials: 'same-origin',
    cache: 'no-store',
    redirect: 'error',
  });
}

/** Keep binary and signed payloads intact. The caller owns the success stream. */
export async function adminTransfer(
  path: string,
  token: string,
  options: RequestInit,
  errorMessage?: string | ((status: number) => string),
): Promise<Response> {
  const response = await send(routes.admin + path, token, options);
  if (!response.ok) throw await responseError(response, errorMessage);
  return response;
}

/** One serialization path for ordinary requests and first-run setup, whose errors also include missing steps. */
export function jsonResponse(url: string, { method = 'GET', token, signal, headers, body }: JsonOptions) {
  const init: RequestInit = { method, signal, headers };
  if (body !== undefined) {
    init.body = JSON.stringify(body);
    init.headers = { ...headers, 'Content-Type': 'application/json' };
  }
  return send(url, token, init);
}

/** Извлекает код и описание ошибки JSON, учитывая подсказки для конкретной операции. */
async function responseError(
  response: Response,
  fallback?: string | ((status: number) => string),
): Promise<ApiError> {
  if (typeof fallback === 'function') return new ApiError(response.status, fallback(response.status));
  try {
    const data = await response.json();
    return new ApiError(
      response.status,
      typeof data?.error === 'string' ? data.error : fallback,
      typeof data?.code === 'string' ? data.code : undefined,
    );
  } catch {
    // A proxy can return an HTML error page. Do not copy its contents into the UI.
    return new ApiError(response.status, fallback);
  }
}

/** A successful delete can have no response body. */
export async function request<T>(url: string, options: JsonOptions): Promise<T> {
  const response = await jsonResponse(url, options);
  if (!response.ok) throw await responseError(response);
  const text = await response.text();
  return (text.trim() ? JSON.parse(text) : null) as T;
}

/** Возвращает понятное описание при ошибке запроса с неизвестным типом исключения. */
export function messageOf(error: unknown) {
  return error instanceof Error ? error.message : 'Не удалось выполнить запрос';
}
