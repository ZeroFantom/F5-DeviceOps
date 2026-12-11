import {useState,useEffect} from 'react';
import {writeAdmin,ApiError,messageOf} from './api';
import {useResource,date,number} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
interface Asset {tag:string;kind:string;model:string;revision:number;stationId:string|null;updatedAt:string;nominalPerSwitch:number|null;nominalSource:string|null;history:{at:string;fromStation:string|null;toStation:string|null}[]}
const labels:Record<string,string>={mouse:'Мышь',keyboard:'Клавиатура',headset:'Гарнитура'};
export function PeripheralAssetsPanel(props:PageProps&{stationId:string;stations:Station[]}){
 const [tag,setTag]=useState(''),[lookup,setLookup]=useState(''),[kind,setKind]=useState('mouse'),[model,setModel]=useState(''),[nominal,setNominal]=useState(''),[source,setSource]=useState(''),[busy,setBusy]=useState(false),[error,setError]=useState('');
 const list=useResource<Asset[]>(props.stationId?'/peripheral-assets?stationId='+encodeURIComponent(props.stationId):null,props,30000);
 const found=useResource<Asset[]>(lookup?'/peripheral-assets?tag='+encodeURIComponent(lookup):null,props),asset=found.data?.[0];
 const station=(id:string|null)=>id?props.stations.find(s=>s.id===id)?.name||id:'Не назначено';
 useEffect(()=>{if(asset){setKind(asset.kind);setModel(asset.model);setNominal(asset.nominalPerSwitch?.toString()||'');setSource(asset.nominalSource||'');}else if(found.data?.length===0){setKind('mouse');setModel('');setNominal('');setSource('');}},[found.data,asset]);
 const ready=!!lookup&&found.data!==null&&!found.loading&&!found.error&&lookup===tag.trim().toUpperCase();
 async function assign(detach=false){
  if(!ready||busy||(!detach&&!props.stationId)||detach&&!asset)return;
  const n=kind==='headset'||!nominal.trim()?null:Number(nominal);
  if(!model.trim()||n!==null&&(!Number.isSafeInteger(n)||n<1||n>1000000000||!source.trim())){setError('Проверьте модель, номинал одного свитча и источник.');return;}
  if(!window.confirm((detach?'Снять назначение':asset?'Переназначить / обновить':'Зарегистрировать')+' физическое устройство '+lookup+'? Проверьте наклейку на корпусе.'))return;
  setBusy(true);setError('');try{
   await writeAdmin<Asset>('/peripheral-assets/assign',props.session,{tag:lookup,kind,model:model.trim(),revision:asset?.revision||0,stationId:detach?null:props.stationId,nominalPerSwitch:n,nominalSource:n===null?null:source.trim(),confirmed:true});
   found.refresh();list.refresh();
  }catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setError(messageOf(e));found.refresh();}
  finally{setBusy(false);}
 }
 return <section className="panel"><h3>Паспорта физической периферии</h3><p>Ручная привязка по инвентарной наклейке F5. Это назначение, а не доказательство текущего USB-подключения. Одинаковые модели не объединяются.</p>
 {list.error&&<p role="alert">{list.error}</p>}{list.data?.map(x=><div className="diagnostic-row" key={x.tag}><strong>{x.tag} · {labels[x.kind]} · {x.model}</strong><p>Назначено: {date(x.updatedAt)} · ресурс свитча: {number(x.nominalPerSwitch)} · фактические нажатия: не измерены</p><button className="secondary" disabled={busy} onClick={()=>{setTag(x.tag);setLookup(x.tag);}}>Открыть паспорт</button></div>)}
 {!list.loading&&!list.data?.length&&<p>Нет назначенных паспортов.</p>}
 <div className="toolbar"><label>Инвентарный ID <input value={tag} maxLength={48} onChange={e=>setTag(e.target.value)}/></label><button className="secondary" disabled={busy||!/^[A-Z0-9][A-Z0-9_-]{0,47}$/.test(tag.trim().toUpperCase())} onClick={()=>{const k=tag.trim().toUpperCase();if(k===lookup)found.refresh();else setLookup(k);}}>Найти / зарегистрировать</button></div>
 {found.error&&<p role="alert">{found.error}</p>}{error&&<p role="alert">{error}</p>}
 {ready&&<><p>{asset?'Текущее назначение: '+station(asset.stationId):'Новый физический паспорт'}</p>
 <div className="toolbar"><label>Тип <select value={kind} disabled={!!asset||busy} onChange={e=>setKind(e.target.value)}>{Object.entries(labels).map(([k,v])=><option key={k} value={k}>{v}</option>)}</select></label><label>Модель <input value={model} disabled={!!asset||busy} maxLength={120} onChange={e=>setModel(e.target.value)}/></label></div>
 {kind!=='headset'&&<div className="toolbar"><label>Номинал одного свитча (необязательно) <input type="number" min={1} max={1000000000} value={nominal} onChange={e=>setNominal(e.target.value)}/></label><label>Источник номинала <input value={source} maxLength={160} onChange={e=>setSource(e.target.value)}/></label></div>}
 <p>Остаточный ресурс не вычисляется без подтверждённых счётчиков. Номинал не гарантирует срок службы.</p><div className="toolbar"><button disabled={busy||!props.stationId} onClick={()=>void assign()}>Назначить выбранному ПК</button>{asset?.stationId&&<button className="secondary" disabled={busy} onClick={()=>void assign(true)}>Снять назначение</button>}</div>
 {asset&&<details><summary>История перемещений ({asset.history.length})</summary>{asset.history.slice().reverse().map((h,i)=><p key={i}>{date(h.at)} · {station(h.fromStation)} → {station(h.toStation)}</p>)}</details>}</>}
 </section>;
}
