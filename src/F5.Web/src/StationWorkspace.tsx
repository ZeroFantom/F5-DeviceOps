import {useState} from 'react';
import {useResource,Metrics,Trend,number,bytes,date} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {useMutation,Feedback} from './AdminUi';
import {writeAdmin} from './api';

export const stationFromHash=()=>new URLSearchParams(location.hash.split('?')[1]||'').get('pc')||'';
interface StationDetails extends Station {lastSeen?:string|null;serviceLastSeen?:string|null;serviceVersion?:string|null}
interface Hardware {
 latest:{at:string;sample:{cpu:string|null;cpuLoad:number|null;cpuTemperature:number|null;ramTotal:number|null;ramFree:number|null;gpus:{name:string;load:number|null;temperature:number|null;usedMiB:number|null;totalMiB:number|null}[];volumes:{name:string;free:number;total:number}[]}}|null;
 history:{at:string;cpuLoad:number|null;ramLoad:number|null;gpuLoad:number|null;cpuTemperature:number|null;gpuTemperature:number|null;healthScore:number|null}[];
}
interface Traffic {latest:{at:string;sample:{downloadMbps:number|null;uploadMbps:number|null;localIps:string[]}}|null;history:{at:string;downloadMbps:number|null;uploadMbps:number|null}[]}
const latestNumber=(values:(number|null|undefined)[])=>{const v=values.filter((x):x is number=>typeof x==='number'&&Number.isFinite(x));return v.length?Math.max(...v):null;};
export function StationOverview({pc,...props}:PageProps&{pc:StationDetails}){
 const hardware=useResource<Hardware>('/agents/'+encodeURIComponent(pc.id)+'/hardware',props,5000),traffic=useResource<Traffic>('/network-traffic/'+encodeURIComponent(pc.id),props,5000);
 const h=hardware.data,t=traffic.data,s=h?.latest?.sample;
 const recent=(at:string|undefined)=>{const age=Date.now()-Date.parse(at||'');return Number.isFinite(age)&&age>=-30000&&age<=180000;};
 const hardwareFresh=!hardware.error&&recent(h?.latest?.at),networkFresh=!traffic.error&&recent(t?.latest?.at);
 const current=hardwareFresh?s:undefined,network=networkFresh?t?.latest?.sample:undefined;
 const ram=current?.ramTotal&&current.ramFree!=null?100*(current.ramTotal-current.ramFree)/current.ramTotal:null;
 const [period,setPeriod]=useState(60);
 const cutoff=Date.now()-period*60000,history=(h?.history||[]).filter(p=>Date.parse(p.at)>=cutoff),net=(t?.history||[]).filter(p=>Date.parse(p.at)>=cutoff);
 return <div className="settings-stack"><div className="station-connection-grid">
 <article className="connection-card"><small>СЛУЖБА WINDOWS · метрики и системные команды</small><strong className={pc.serviceOnline?'online':'muted'}>{pc.serviceOnline?'● На связи':'● Не подключена'}</strong><p>Последняя связь: {date(pc.serviceLastSeen)}</p></article>
 <article className="connection-card"><small>НАСТОЛЬНЫЙ АГЕНТ · RGB, виджет и интерактивные команды</small><strong className={pc.online?'online':'muted'}>{pc.online?'● На связи':'● Нет связи с рабочим столом'}</strong><p>Последняя связь: {date(pc.lastSeen)}</p></article></div>
 {!pc.online&&pc.serviceOnline&&<div className="station-advice"><strong>ПК подключён частично</strong><p>Служба передаёт телеметрию, но настольный агент ещё не подтвердил heartbeat. Системные команды доступны по готовности службы; интерактивные команды требуют агента в сеансе Windows.</p></div>}
 <Feedback error={hardware.error||traffic.error}/>
 <div className="telemetry-freshness"><span>Оборудование: {hardwareFresh?'Свежий замер':h?.latest?'Последний замер устарел или недоступен':'Нет замера'} · {date(h?.latest?.at)}</span><span>Сеть: {networkFresh?'Свежий замер':t?.latest?'Последний замер устарел или недоступен':'Нет замера'} · {date(t?.latest?.at)}</span></div>
 <Metrics items={[{label:'CPU',value:number(current?.cpuLoad,'%'),detail:number(current?.cpuTemperature,' °C')},{label:'RAM',value:number(ram,'%'),detail:bytes(current?.ramTotal)},{label:'GPU',value:number(latestNumber(current?.gpus.map(g=>g.load)||[]),'%'),detail:number(latestNumber(current?.gpus.map(g=>g.temperature)||[]),' °C')},{label:'Сеть',value:number(network?.downloadMbps,' Мбит/с'),detail:'Отдача '+number(network?.uploadMbps,' Мбит/с')}]}/>
 <div className="section-heading"><div><h3>История измерений</h3><p>Последняя телеметрия: {date(h?.latest?.at)}</p></div><div className="toolbar" role="group" aria-label="Период графиков">{[[15,'15 мин'],[60,'1 час'],[360,'6 часов'],[1440,'24 часа']].map(([n,l])=><button type="button" className={'secondary '+(period===n?'period-active':'')} key={n} aria-pressed={period===n} onClick={()=>setPeriod(Number(n))}>{l}</button>)}</div></div>
 <div className="station-charts"><Trend title="Процессор · загрузка, %" points={history} max={100} series={[{label:'CPU',read:p=>p.cpuLoad}]}/><Trend title="Оперативная память · %" points={history} max={100} series={[{label:'RAM',read:p=>p.ramLoad}]}/><Trend title="Видеокарта · загрузка, %" points={history} max={100} series={[{label:'GPU',read:p=>p.gpuLoad}]}/><Trend title="Температуры · °C" points={history} series={[{label:'CPU',read:p=>p.cpuTemperature},{label:'GPU',read:p=>p.gpuTemperature}]}/><Trend title="Сеть · Мбит/с" points={net} series={[{label:'Приём',read:p=>p.downloadMbps},{label:'Отдача',read:p=>p.uploadMbps}]}/><Trend title="Оценка состояния · %" points={history} max={100} series={[{label:'Состояние',read:p=>p.healthScore}]}/></div>
 <div className="settings-columns"><article className="settings-card"><h3>Комплектующие</h3>{s&&!hardwareFresh&&<small>Последний известный снимок, не текущие измерения.</small>}<p>{s?.cpu||'CPU: нет данных'}</p>{s?.gpus.map((g,i)=><p key={i}>{g.name} · VRAM {number(g.usedMiB)} / {number(g.totalMiB)} МиБ</p>)}<a className="action" href={'#hardware?pc='+encodeURIComponent(pc.id)}>Подробный мониторинг ПК</a></article><article className="settings-card"><h3>Накопители и сеть</h3>{(!hardwareFresh||!networkFresh)&&<small>Сохранённые данные могут быть устаревшими.</small>}{s?.volumes.map(v=><div key={v.name} className="rank-row"><div><strong>{v.name}</strong><span>{bytes(v.free)} свободно</span></div>{v.total>0&&<progress value={Math.max(0,Math.min(v.total,v.total-v.free))} max={v.total}/>}</div>)}<p>IP: {t?.latest?.sample.localIps.join(' · ')||'—'}</p><a className="action" href={'#traffic?pc='+encodeURIComponent(pc.id)}>Детальная статистика сети</a></article></div>
 </div>;
}
interface GuestConfig {enabled:boolean;networkTools:boolean;uiAutomation:boolean;displayChanges:boolean;peripheralChanges:boolean;windowExploration:boolean}
interface Profile {key:string;model:string;context:number;input:number;output:number}
interface AiView {state:{profile:Profile;automatic:boolean;autoDownload:boolean};recommendation:{profile:Profile|null;reason:string;samples:number};runtime:{at:string;state:string;profile?:string;last?:{durationMs:number;completionTokens:number|null}}|null;history?:{at:string;durationMs:number;completionTokens:number|null}[]}
const features:ReadonlyArray<readonly [keyof GuestConfig,string,string,string,(keyof GuestConfig)?]>=[
 ['enabled','config','AI-чат и виджет','По умолчанию выключено. После включения администратором и входа гостя Agent может подготовить LM Studio и локальную модель. Выключение отменяет подготовку.'],
 ['networkTools','network','Сетевые инструменты гостя','Разрешает предусмотренные диагностические сетевые функции.','enabled'],
 ['uiAutomation','ui-automation','Гостевые сценарии','Разрешает проверенные сценарии управления окнами.','enabled'],
 ['displayChanges','display-changes','Настройки экрана','Разрешает предусмотренные сценарии дисплея.','uiAutomation'],
 ['peripheralChanges','peripheral-changes','Настройки периферии','Разрешает предусмотренные сценарии устройств.','uiAutomation'],
 ['windowExploration','window-exploration','Исследование окон','Разрешает предусмотренное чтение структуры окон.','uiAutomation']
];
export function StationFeatures({pc,...props}:PageProps&{pc:StationDetails}){
 const path='/guest-support/'+encodeURIComponent(pc.id);
 const guest=useResource<GuestConfig>(path,props),ai=useResource<AiView>(path+'/ai-profile',props,10000),m=useMutation(props),g=guest.data,a=ai.data;
 async function change(endpoint:string,enabled:boolean,title:string){if(!window.confirm((enabled?'Включить':'Выключить')+' «'+title+'» на '+pc.name+'?'))return;
  await m.run(async()=>{await writeAdmin('/guest-support/'+endpoint,props.session,{agentIds:[pc.id],enabled,confirmed:true});guest.refresh();m.setNotice('Настройка сохранена. Агент получит её при следующем подключении.');});
 }
 async function aiChange(body:object){await m.run(async()=>{await writeAdmin(path+'/ai-profile',props.session,{confirm:true,...body});ai.refresh();m.setNotice('Профиль AI сохранён.');});}
 return <div className="settings-stack"><div className="section-heading"><div><h3>Возможности рабочего стола</h3><p>Управление функциями только для {pc.name}. {pc.online?'Агент на связи.':'Изменения вступят в силу после подключения агента.'}</p></div></div>
 <Feedback error={guest.error||ai.error||m.error} notice={m.notice}/>
 {g?<div className="feature-grid">{features.map(([field,endpoint,title,description,parent])=><article className="feature-card" key={field}><div className="feature-text"><strong>{title}</strong><p>{description}</p>{parent&&!g[parent]&&<small>Сначала включите {parent==='enabled'?'AI-виджет':'гостевые сценарии'}.</small>}</div><button className="feature-switch" type="button" role="switch" aria-label={title} aria-checked={g[field]} disabled={m.busy||!!parent&&!g[parent]} onClick={()=>void change(endpoint,!g[field],title)}><span/></button></article>)}</div>:<p>{guest.loading?'Чтение настроек…':'Настройки недоступны.'}</p>}
 {a&&<section className="settings-card ai-profile-card"><div className="section-heading"><div><h3>Ресурсы и модель AI</h3><p>{a.state.profile.model} · профиль {a.state.profile.key}</p></div><span className={a.runtime?'online':'muted'}>{a.runtime?'AI: '+a.runtime.state:'Нет свежего отчёта AI'}</span></div><Metrics items={[{label:'Контекст',value:String(a.state.profile.context)},{label:'Вход',value:String(a.state.profile.input)},{label:'Ответ',value:String(a.state.profile.output)},{label:'Последний ответ',value:number(a.runtime?.last?.durationMs!=null?a.runtime.last.durationMs/1000:null,' с')}]}/><div className="feature-grid"><article className="feature-card"><div className="feature-text"><strong>Автоподбор профиля</strong><p>Учитывает доступную RAM, VRAM и историю нагрузки.</p></div><button role="switch" aria-label="Автоподбор профиля" aria-checked={a.state.automatic} className="feature-switch" disabled={m.busy} onClick={()=>void aiChange({automatic:!a.state.automatic})}><span/></button></article><article className="feature-card"><div className="feature-text"><strong>Автозагрузка расширенной модели</strong><p>Только при включённом гостевом помощнике и подходящем профиле.</p></div><button role="switch" aria-label="Автозагрузка модели" aria-checked={a.state.autoDownload} className="feature-switch" disabled={m.busy||!g?.enabled} onClick={()=>void aiChange({autoDownload:!a.state.autoDownload})}><span/></button></article></div><p>{a.recommendation.reason}</p>{a.recommendation.profile&&a.recommendation.profile.key!==a.state.profile.key&&<button className="secondary" disabled={m.busy} onClick={()=>void aiChange({expected:a.recommendation.profile!.key})}>Применить рекомендованный профиль {a.recommendation.profile.key}</button>}<Trend title="Время ответа AI · секунды" points={a.history||[]} series={[{label:'Время',read:p=>p.durationMs/1000}]}/></section>}
 </div>;
}
