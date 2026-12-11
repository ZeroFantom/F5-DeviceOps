import {useState} from 'react';
export function readTelegramProxy(data:FormData){
 const mode=String(data.get('proxyMode')||'');
 return mode?{mode,address:String(data.get('proxyAddress')||'').trim(),user:String(data.get('proxyUser')||''),password:String(data.get('proxyPassword')||'')}:undefined;
}
export function TelegramProxyFields({existing=false,busy=false}:{existing?:boolean;busy?:boolean}){
 const [mode,setMode]=useState(existing?'':'system');
 const custom=mode!==''&&mode!=='system'&&mode!=='direct';
 return <><label>Подключение к Telegram<select name="proxyMode" value={mode} disabled={busy} onChange={e=>setMode(e.target.value)}>
 {existing&&<option value="">Оставить сохранённое подключение</option>}
 <option value="system">Системный прокси Windows</option><option value="direct">Напрямую (без прокси)</option>
 <option value="http">HTTP</option><option value="https">HTTPS</option><option value="socks5">SOCKS5</option><option value="socks4">SOCKS4</option><option value="socks4a">SOCKS4a</option>
 </select></label>{custom&&<><label>Адрес прокси<input key={mode} name="proxyAddress" required maxLength={512} placeholder={mode+'://127.0.0.1:1080'} disabled={busy}/></label>
 <label>Логин прокси (необязательно)<input name="proxyUser" maxLength={256} autoComplete="off" disabled={busy}/></label>
 {mode!=='socks4'&&mode!=='socks4a'&&<label>Пароль прокси (необязательно)<input name="proxyPassword" type="password" maxLength={256} autoComplete="new-password" disabled={busy}/></label>}</>}
 <p>Прокси применяется только к Telegram. Используйте доверенный сервер; TLS остаётся включён.</p></>;
}
