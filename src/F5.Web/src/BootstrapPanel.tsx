import {useState} from 'react';
import {useResource} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
import {BlockReason,Feedback,useMutation} from './AdminUi';
import {writeAdmin,ApiError} from './api';
interface Bootstrap {automaticReady:boolean;automaticSshReady?:boolean;origin:string|null;defaults?:{agentUser:string;releasePublicKey?:string|null;ssh:{adminUser:string;publicKey:string;allowPreviewMsi?:boolean}}|null;suggestions?:{agentUser?:string;adminUser?:string|null;releasePublicKey?:string|null;sshPublicKey?:string|null}|null;sshPublicKey?:string|null;sshSetup:{client:string;identity:string;hostTrust:string;reason?:string}}
export function BootstrapPanel(props:PageProps&{club:string}){
 const data=useResource<Bootstrap>('/bootstrap',props,3000),m=useMutation(props),b=data.data,setup=b?.sshSetup;
 const [editing,setEditing]=useState(false),[agentUser,setAgentUser]=useState(''),[sshAdmin,setSshAdmin]=useState(''),[releaseKey,setReleaseKey]=useState('');
 const publicKey=b?.sshPublicKey||b?.suggestions?.sshPublicKey||'';
 const username=/^[A-Za-z0-9][A-Za-z0-9_.-]{0,19}$/;
 const policyReason=m.busy?'Выполняется запрос.':data.error?'Не удалось получить актуальные настройки.':!props.club?'Сначала выберите клуб.':!publicKey?'Подготовьте публичный SSH-ключ сервера.':!username.test(agentUser.trim())?'Обычный пользователь: 1–20 символов, латинские буквы, цифры, точка, дефис или подчёркивание; первый символ — буква или цифра.':!username.test(sshAdmin.trim())?'Администратор SSH: 1–20 символов, латинские буквы, цифры, точка, дефис или подчёркивание; первый символ — буква или цифра.':agentUser.trim().toLowerCase()===sshAdmin.trim().toLowerCase()?'Обычный пользователь и администратор SSH должны быть разными.':null;
 function edit(){setAgentUser(b?.defaults?.agentUser||b?.suggestions?.agentUser||'USER');setSshAdmin(b?.defaults?.ssh.adminUser||b?.suggestions?.adminUser||'');setReleaseKey(b?.defaults?.releasePublicKey||b?.suggestions?.releasePublicKey||'');setEditing(true);}
 async function savePolicy(){
  if(policyReason){m.setError(policyReason);return;}
  if(!window.confirm('Сохранить политику SSH для новых станций? Ключ будет установлен только для указанной отдельной административной учётной записи Windows.'))return;
  await m.run(async()=>{await writeAdmin('/bootstrap/defaults',props.session,{club:props.club,agentUser:agentUser.trim(),releasePublicKey:releaseKey.trim()||null,ssh:{adminUser:sshAdmin.trim(),publicKey,allowPreviewMsi:b?.defaults?.ssh.allowPreviewMsi??false}});setEditing(false);data.refresh();m.setNotice('Политика SSH сохранена. Уже зарегистрированные ПК не переустанавливаются.');});
 }
 async function download(){
  await m.run(async()=>{
   const r=await fetch('/api/v1/admin/bootstrap/bundle',{method:'POST',credentials:'same-origin',cache:'no-store',headers:{Authorization:'Bearer '+props.session.token}});
   if(!r.ok){let detail='Не удалось подготовить Updater';try{const error=await r.json();if(typeof error.error==='string')detail=error.error;}catch{}throw new ApiError(r.status,detail);}
   const url=URL.createObjectURL(await r.blob()),a=document.createElement('a');a.href=url;a.download='F5-Club-Updater.zip';a.click();window.setTimeout(()=>URL.revokeObjectURL(url),2000);
   m.setNotice('Комплект готов. Распакуйте архив и запустите EXE рядом с F5-enrollment.json.');
  });
 }
 return <section className="panel wizard-panel"><div className="section-heading"><div><h2>Первое подключение через Updater</h2><p>Автоматическая регистрация и установка без кодов и одобрений.</p></div><span className={b?.automaticReady?'online':'muted'}>{b?.automaticReady?'● Готов к подключению':'Подготовка сервера'}</span></div>
 <Feedback error={data.error||m.error} notice={m.notice}/>
 <div className="readiness-grid"><article><small>Клуб</small><strong>{props.club||'Не выбран'}</strong></article><article><small>Локальный HTTPS · автоматически</small><strong className={b?.origin?'online':'muted'}>{b?.origin?'Готов':'Не настроен'}</strong></article><article><small>SSH ключ F5</small><strong className={setup?.identity==='available'?'online':'muted'}>{setup?.identity==='available'?'Готов':setup?.client==='ready'?'Автоподготовка':'SSH Client недоступен'}</strong></article><article><small>Политика SSH для ПК</small><strong className={b?.automaticSshReady?'online':'muted'}>{b?.automaticSshReady?'Готова':'Не задана'}</strong></article><article><small>Регистрация</small><strong className={b?.automaticReady?'online':'muted'}>{b?.automaticReady?'Автоматическая':'Ожидание'}</strong></article></div>
 {!b?.origin&&<p className="feedback">F5 автоматически готовит локальный HTTPS при запуске. Если адрес пока недоступен, проверьте подключение сервера к сети клуба. Публичный IP не нужен.</p>}
 <div className="settings-card settings-form"><h3>Политика SSH игровых ПК</h3>
 <p>{b?.automaticSshReady?'Политика задана.':'Одного ключа сервера недостаточно: укажите существующие разные локальные учётные записи Windows на игровых ПК.'} SSH не требуется для регистрации и связи Agent/Service.</p>
 {setup?.identity!=='available'&&<button type="button" className="secondary" disabled={m.busy||setup?.client!=='ready'} onClick={()=>{if(window.confirm('Подготовить собственный SSH ключ F5 на сервере?'))void m.run(async()=>{await writeAdmin('/bootstrap/ssh-identity',props.session,{confirm:true});data.refresh();});}}>Подготовить ключ SSH</button>}
 {!editing?<button type="button" className="secondary" disabled={!publicKey||!props.club||m.busy} onClick={edit}>{b?.defaults?'Изменить политику SSH':'Настроить политику SSH'}</button>:<form className="settings-form" onSubmit={e=>{e.preventDefault();void savePolicy();}}>
 <div className="form-grid"><label>Обычный пользователь агента<input required value={agentUser} onChange={e=>setAgentUser(e.target.value)} autoComplete="off" maxLength={20}/></label><label>Отдельный администратор SSH<input required value={sshAdmin} onChange={e=>setSshAdmin(e.target.value)} autoComplete="off" maxLength={20}/></label></div>
 <label>Публичный ключ SSH сервера<textarea readOnly rows={2} value={publicKey}/></label><label>Публичный RSA ключ подписанных обновлений (необязательно)<textarea rows={3} value={releaseKey} onChange={e=>setReleaseKey(e.target.value)} maxLength={4096}/></label>
 <small>Без доверенного ключа выпуска SSH и регистрация работают отдельно, подписанные обновления не настраиваются. Пустое поле сохраняет имеющийся ключ. Не вставляйте закрытые ключи.</small>
 <BlockReason reason={policyReason}/><div className="toolbar"><button disabled={!!policyReason}>Сохранить политику</button><button type="button" className="secondary" onClick={()=>setEditing(false)}>Отмена</button></div></form>}</div>
 <div className="settings-card settings-form"><h3>Подключить игровые ПК</h3><p>Распакуйте комплект и запустите EXE рядом с F5-enrollment.json от администратора. На новом ПК он выполнит регистрацию. На подключённом ПК установщик текущей версии откроет обновление Agent и Service. Используется обычный вошедший пользователь Windows.</p><button disabled={m.busy||!b?.automaticReady} onClick={()=>void download()}>{m.busy?'Подготовка комплекта…':'Скачать Updater клуба'}</button><BlockReason reason={m.busy?'Выполняется запрос.':data.error?'Настройки сервера недоступны.':!b?.automaticReady?(!props.club?'Сначала выберите клуб.':!b?.origin?'Ожидается локальный HTTPS сервера.':'Сервер ещё не подтвердил готовность регистрационного комплекта. Проверьте состояние подготовки.'):null}/><small>До 100 ПК за 24 часа. Новый комплект заменяет предыдущий. Подключённые ПК сохранят регистрацию.</small></div>
 <div className="wizard-next"><h3>Политика сервера</h3><p>F5 самостоятельно готовит собственный ключ SSH. Чужие ключи не изменяются. Ключ подписи обновлений используется из действующей конфигурации, если имеется; он не препятствует первичной установке. SSH нужен только для удалённого управления по этому каналу.</p><p>{b?.automaticSshReady?'Политика SSH готова: при первичной установке Updater передаст публичный ключ клуба.':'Политика SSH не готова: установка агента возможна, но SSH не будет автоматически подготовлен.'}</p></div></section>;
}
