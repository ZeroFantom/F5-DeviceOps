export class ApiError extends Error {
  constructor(status) { super(status === 401 ? 'Сессия истекла. Войдите снова.' : 'Ошибка HTTP ' + status); this.status = status; }
}
async function request(path, { method='GET', token, body, signal, headers={} }={}) {
  const response = await fetch(path, { method, signal, credentials:'same-origin', cache:'no-store',
    headers: {...headers,...(token?{Authorization:'Bearer '+token}:{}),...(body?{'Content-Type':'application/json'}:{})},
    ...(body?{body:JSON.stringify(body)}:{}) });
  if (!response.ok) throw new ApiError(response.status);
  return response.status===204?null:response.json();
}
function validate(session) {
  if (!session || typeof session.token!=='string' || !session.token.startsWith('f5-session:') ||
      session.role!=='admin' || !Number.isFinite(Date.parse(session.expiresAt)) || Date.parse(session.expiresAt)<=Date.now())
    throw new Error('Некорректная сессия сервера');
  return session;
}
export async function restore(signal) {
  try { const s=await request('/api/v1/admin/session',{headers:{'X-F5-Session':'restore'},signal});return s?validate(s):null; }
  catch(e) { if(e.status===401)return null;throw e; }
}
export async function login(name,secret) {
  return validate(await request(name?'/api/v1/auth/session':'/api/v1/admin/session',
    name?{method:'POST',body:{login:name,password:secret}}:{method:'POST',token:secret.trim()}));
}
export function logout(session) { return request('/api/v1/admin/session',{method:'DELETE',token:session.token}); }
export function readAdmin(path,session,signal) { return request('/api/v1/admin'+path,{token:session.token,signal}); }
