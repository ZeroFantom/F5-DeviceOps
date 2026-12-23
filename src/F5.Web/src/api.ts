type Layout='overview'|'hall'|'duty';
export interface WorkspacePreferences {layout:Layout;simpleLayout:Layout;simple:boolean;cards:boolean;order:string[]}
export interface Session { token: string; role: 'admin'; expiresAt: string|null; name?: string; accountId?:string|null; workspace?:WorkspacePreferences|null }
interface RequestOptions { method?: string; token?: string; body?: unknown; signal?: AbortSignal; headers?: Record<string,string> }
export class ApiError extends Error {
  constructor(public readonly status: number, message?: string, public readonly code?: string) {
    super(message || (status===401?'Сессия истекла. Войдите снова.':'Ошибка HTTP '+status));
  }
}
async function request<T>(path: string, {method='GET',token,body,signal,headers={}}: RequestOptions={}): Promise<T> {
  const response=await fetch(path,{method,signal,credentials:'same-origin',cache:'no-store',
    headers:{...headers,...(token?{Authorization:'Bearer '+token}:{}),...(body!==undefined?{'Content-Type':'application/json'}:{})},
    ...(body!==undefined?{body:JSON.stringify(body)}:{})});
  if(!response.ok){let message: string|undefined,code:string|undefined;try{const data=await response.json();if(typeof data.error==='string')message=data.error;if(typeof data.code==='string')code=data.code;}catch{}throw new ApiError(response.status,message,code);}
  const content=await response.text();return (content.trim()?JSON.parse(content):null) as T;
}
function validate(value: Session|null): Session {
  if(!value||typeof value.token!=='string'||!value.token.startsWith('f5-session:')||value.role!=='admin'||value.expiresAt!=null&&(!Number.isFinite(Date.parse(value.expiresAt))||Date.parse(value.expiresAt)<=Date.now()))throw new Error('Некорректная сессия сервера');
  return value;
}
export async function restore(signal: AbortSignal): Promise<Session|null>{
  try{const s=await request<Session|null>('/api/v1/admin/session',{headers:{'X-F5-Session':'restore'},signal});return s?validate(s):null;}
  catch(e){if(e instanceof ApiError&&e.status===401)return null;throw e;}
}
export async function login(name: string,secret: string): Promise<Session>{
  return validate(await request<Session> (name?'/api/v1/auth/session':'/api/v1/admin/session',name?{method:'POST',body:{login:name,password:secret}}:{method:'POST',token:secret.trim()}));
}
export function logout(session: Session){return request<null>('/api/v1/admin/session',{method:'DELETE',token:session.token});}
export function readAdmin<T>(path: string,session: Session,signal?: AbortSignal){return request<T>('/api/v1/admin'+path,{token:session.token,signal});}
export function writeAdmin<T>(path: string,session: Session,body?: unknown,signal?: AbortSignal){return request<T>('/api/v1/admin'+path,{method:'POST',token:session.token,body,signal});}
export function messageOf(error: unknown){return error instanceof Error?error.message:'Не удалось выполнить запрос';}

export function deleteAdmin(path:string,session:Session){return request<null>('/api/v1/admin'+path,{method:'DELETE',token:session.token});}
