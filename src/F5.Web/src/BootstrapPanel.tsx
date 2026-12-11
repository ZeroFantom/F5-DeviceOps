import {useResource} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
import {Feedback,useMutation} from './AdminUi';
import {writeAdmin,ApiError} from './api';
interface Bootstrap {automaticReady:boolean;automaticSshReady?:boolean;origin:string|null;defaults:unknown;sshSetup:{client:string;identity:string;hostTrust:string;reason?:string}}
export function BootstrapPanel(props:PageProps&{club:string}){
 const data=useResource<Bootstrap>('/bootstrap',props,3000),m=useMutation(props),b=data.data,setup=b?.sshSetup;
 async function download(){
  await m.run(async()=>{
   const r=await fetch('/api/v1/admin/bootstrap/bundle',{method:'POST',credentials:'same-origin',cache:'no-store',headers:{Authorization:'Bearer '+props.session.token}});
   if(!r.ok){let detail='Не удалось подготовить Updater';try{const error=await r.json();if(typeof error.error==='string')detail=error.error;}catch{}throw new ApiError(r.status,detail);}
   const url=URL.createObjectURL(await r.blob()),a=document.createElement('a');a.href=url;a.download='F5-Club-Updater.zip';a.click();window.setTimeout(()=>URL.revokeObjectURL(url),2000);
   m.setNotice('Комплект готов. Распакуйте и запустите F5.Updater.exe на игровых ПК.');
  });
 }
 return <section className="panel wizard-panel"><div className="section-heading"><div><h2>Первое подключение через Updater</h2><p>Автоматическая регистрация и установка без кодов и одобрений.</p></div><span className={b?.automaticReady?'online':'muted'}>{b?.automaticReady?'● Готов к подключению':'Подготовка сервера'}</span></div>
 <Feedback error={data.error||m.error} notice={m.notice}/>
 <div className="readiness-grid"><article><small>Клуб</small><strong>{props.club||'Не выбран'}</strong></article><article><small>Локальный HTTPS · автоматически</small><strong className={b?.origin?'online':'muted'}>{b?.origin?'Готов':'Не настроен'}</strong></article><article><small>SSH ключ F5</small><strong className={setup?.identity==='available'?'online':'muted'}>{setup?.identity==='available'?'Готов':setup?.client==='ready'?'Автоподготовка':'SSH Client недоступен'}</strong></article><article><small>Регистрация</small><strong className={b?.automaticReady?'online':'muted'}>{b?.automaticReady?'Автоматическая':'Ожидание'}</strong></article></div>
 {!b?.origin&&<p className="feedback">F5 автоматически готовит локальный HTTPS при запуске. Если адрес пока недоступен, проверьте подключение сервера к сети клуба. Публичный IP не нужен.</p>}
 <div className="settings-card settings-form"><h3>Подключить игровые ПК</h3><p>Скачайте один комплект клуба, распакуйте на игровых ПК и запустите F5.Updater.exe от администратора. Сервер зарегистрирует ПК, Updater скачает актуальный агент и службу, проверит комплект и запустит их. Используется обычный вошедший пользователь Windows.</p><button disabled={m.busy||!b?.automaticReady} onClick={()=>void download()}>{m.busy?'Подготовка комплекта…':'Скачать Updater клуба'}</button><small>Комплект действует 24 часа, до 100 уникальных ПК; перезапуск сервера отзывает разрешение. Не передавайте архив за пределы клуба.</small><button className="secondary" disabled={m.busy} onClick={()=>{if(window.confirm('Отозвать все ранее скачанные комплекты? Уже подключённые станции сохранятся.'))void m.run(async()=>{await writeAdmin('/bootstrap/bundle/revoke',props.session);m.setNotice('Разрешения отозваны.');});}}>Отозвать выданные комплекты</button></div>
 <div className="wizard-next"><h3>Политика сервера</h3><p>F5 самостоятельно готовит собственный ключ SSH. Чужие ключи не изменяются. Ключ подписи обновлений используется из действующей конфигурации, если имеется; он не препятствует первичной установке. SSH нужен только для удалённого управления по этому каналу.</p><p>{b?.automaticSshReady?'Политика SSH готова: при первичной установке Updater передаст публичный ключ клуба.':'Политика SSH не готова: установка агента возможна, но SSH не будет автоматически подготовлен.'}</p></div></section>;
}
