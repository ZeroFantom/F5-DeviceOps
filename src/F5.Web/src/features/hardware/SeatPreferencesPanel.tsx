import { useState } from 'react';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { type Groups } from '../../shared/stations/types';
import { timing } from '../../config/runtime';
import { ApiError, messageOf, writeAdmin } from '../../shared/api/api';
import { emptyPreferences, seatMatch, matchLabels, type Seat, type Preferences, type Lookup, type Candidate } from './seatMatch';
import { date } from '../../shared/stations/TelemetryUi';
import './seat-preferences.css';

function Choice({ label, value, options, change }: {label:string; value:string; options: [string,string][]; change:(v:string)=>void}) {
  return <label>{label}<select value={value} onChange={e=>change(e.target.value)}><option value="">Не важно</option>{options.map(([v,t])=><option key={v} value={v}>{t}</option>)}</select></label>;
}
function PassportEditor({ seat, props, close, refresh }: {seat:Seat; props:PageProps; close:()=>void; refresh:()=>void}) {
  const p=seat.passport;
  const [diagonal,setDiagonal]=useState(String(p?.diagonal??'')),[curvature,setCurvature]=useState(p?.curvature??''),
    [width,setWidth]=useState(String(p?.nativeWidth??'')),[height,setHeight]=useState(String(p?.nativeHeight??'')),
    [hz,setHz]=useState(String(p?.maxHz??'')),[source,setSource]=useState(p?.sourceUrl??''),[busy,setBusy]=useState(false),[error,setError]=useState(''),[lookups,setLookups]=useState<Lookup[]>(seat.lookups??[]),[official,setOfficial]=useState('');
  async function lookup(sourceUrl:string|null,refreshSource:boolean) {
    setBusy(true);setError('');
    try {const result=await writeAdmin<Lookup>('/agents/'+encodeURIComponent(seat.id)+'/hardware/monitor-lookup',props.session,{model:seat.model,code:seat.code,sourceUrl,refresh:refreshSource});setLookups(items=>[...items.filter(x=>x.source!==result.source),result]);refresh();}
    catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setError(messageOf(e));}finally{setBusy(false);}
  }
  function useCandidate(c:Candidate) {setDiagonal(String(c.diagonal??''));setCurvature(c.curvature??'');setWidth(String(c.nativeWidth??''));setHeight(String(c.nativeHeight??''));setHz(String(c.maxHz??''));setSource(c.source);}
  async function save(e:React.FormEvent) {
    e.preventDefault();setBusy(true);setError('');
    try {
      await writeAdmin('/agents/'+encodeURIComponent(seat.id)+'/hardware/monitor-passport',props.session,{confirm:true,model:seat.model,code:seat.code,diagonal:diagonal?Number(diagonal):null,curvature:curvature||null,nativeWidth:width?Number(width):null,nativeHeight:height?Number(height):null,maxHz:hz?Number(hz):null,sourceUrl:source.trim()||null,revision:p?.revision??0});
      close();refresh();
    } catch(e) {if(e instanceof ApiError&&e.status===401)props.onExpire();else setError(messageOf(e));}
    finally{setBusy(false);}
  }
  return <form className="seat-passport" onSubmit={save}>
    <strong>Подтвердить паспорт модели {seat.model}</strong>
    <p>Один паспорт для модели и кода {seat.code}. Применяется ко всем ПК с точно такой же свежей моделью. Источник можно указать после проверки официальной спецификации. Это не меняет параметры Windows.</p>
    <div className="seat-sources">
      <p>Поиск передаёт только отображаемое название модели. ENERGY STAR возвращает сертифицированные модели; официальные страницы поддерживаются при наличии структурированных характеристик точной модели. Результаты не заменяют паспорт автоматически.</p>
      <div className="toolbar"><button type="button" className="secondary" disabled={busy} onClick={()=>lookup(null,false)}>Найти в ENERGY STAR</button><button type="button" className="secondary" disabled={busy} onClick={()=>lookup(null,true)}>Перепроверить ENERGY STAR</button></div>
      <label>Страница модели на официальном сайте (ASUS, MSI, AOC, Samsung, LG, Acer, BenQ/Zowie и другие поддерживаемые)<input type="url" maxLength={1024} value={official} onChange={e=>setOfficial(e.target.value)} placeholder="https://www.asus.com/…" /></label>
      <div className="toolbar"><button type="button" className="secondary" disabled={!official.trim()||busy} onClick={()=>lookup(official.trim(),false)}>Прочитать характеристики</button><button type="button" className="secondary" disabled={!official.trim()||busy} onClick={()=>lookup(official.trim(),true)}>Перепроверить страницу</button></div>
      {lookups.map(l=><div key={l.source}><small>{l.source} · проверено {date(l.checkedAt)}</small>{l.limited&&<p>Выдача ограничена, проверьте точную модель.</p>}
        {!l.candidates.length?<p>Нет точного совпадения или поддерживаемых структурированных данных. Укажите вручную.</p>:l.candidates.map((c,i)=><div key={i} className="toolbar"><small>{c.brand??''} {c.model} · {c.diagonal??'—'}″ · {c.nativeWidth??'—'}×{c.nativeHeight??'—'} · до {c.maxHz??'—'} Гц · {c.curvature==='curved'?'изогнутый':c.curvature==='flat'?'плоский':'форма неизвестна'}</small><button type="button" className="secondary" onClick={()=>useCandidate(c)}>Перенести в черновик</button></div>)}
      </div>)}
    </div>
    <div className="seat-filters">
      <label>Диагональ, ″<input type="number" min="10" max="65" step="0.1" value={diagonal} onChange={e=>setDiagonal(e.target.value)} /></label>
      <Choice label="Форма" value={curvature} options={ [['flat','Плоский'],['curved','Изогнутый']] } change={v=>setCurvature(v as ''|'flat'|'curved')} />
      <label>Родное разрешение (ширина)<input type="number" min="640" max="16384" value={width} onChange={e=>setWidth(e.target.value)} /></label>
      <label>Высота<input type="number" min="480" max="16384" value={height} onChange={e=>setHeight(e.target.value)} /></label>
      <label>Максимальная частота, Гц<input type="number" min="30" max="1000" value={hz} onChange={e=>setHz(e.target.value)} /></label>
      <label>Источник (HTTPS)<input type="url" maxLength={1024} value={source} onChange={e=>setSource(e.target.value)} /></label>
    </div>
    <div className="toolbar"><button type="submit" disabled={busy}>Подтвердить для модели</button><button type="button" className="secondary" onClick={close}>Отмена</button></div>
    {error&&<p role="alert">{error}</p>}
  </form>;
}
export function SeatPreferencesPanel(props:PageProps) {
  const [expanded,setExpanded]=useState(false);
  const [preferences,setPreferences]=useState<Preferences>(emptyPreferences);
  const [query,setQuery]=useState(''),[edit,setEdit]=useState<Seat|null>(null);
  const seats=useResource<Seat[]>(expanded?'/hardware/seat-preferences':null,props,timing.poll.fleet);
  const groups=useResource<Groups>(expanded?'/station-groups':null,props,timing.poll.fleet);
  const zone=(id:string)=>groups.data?.groups.find(g=>g.agentIds.includes(id));
  const rows=(seats.data??[]).filter(s=>[s.name,s.club,s.model,zone(s.id)?.name,zone(s.id)?.tariffZone].some(v=>v?.toLowerCase().includes(query.trim().toLowerCase()))).map(s=>({seat:s,...seatMatch(s,preferences)})).sort((a,b)=>a.rank-b.rank||a.seat.name.localeCompare(b.seat.name,'ru',{numeric:true}));
  const change=(key:keyof Preferences)=>(value:string)=>setPreferences(p=>({...p,[key]:value}));
  return <section className="panel seat-picker">
    <div className="section-heading"><h2>Подбор места</h2><button className="secondary" aria-expanded={expanded} onClick={()=>{setExpanded(!expanded);setEdit(null);}}>{expanded?'Свернуть':'Подобрать ПК'}</button></div>
    {expanded&&<>
      <p>Уточните пожелания гостя (все поля необязательны). Список не подтверждает наличие свободного места или бронирование.</p>
      <div className="seat-filters">
        <label>ПК, зона или модель<input type="search" value={query} onChange={e=>setQuery(e.target.value)} maxLength={128} placeholder="Поиск по клубу" /></label>
        <Choice label="Диагональ" value={preferences.diagonal} change={change('diagonal')} options={ [['24','Около 24″ (вкл. 24,5″)'],['27','Около 27″'],['32','Около 32″'],['other','Другая']] } />
        <Choice label="Разрешение сейчас" value={preferences.resolution} change={change('resolution')} options={ [['1920×1080','Full HD 1920×1080'],['2560×1440','QHD / 2K 2560×1440'],['3840×2160','4K 3840×2160']] } />
        <Choice label="Минимум Гц сейчас" value={preferences.hertz} change={change('hertz')} options={ [60,120,144,165,180,240,280,360,480].map(n=>[String(n),n+' Гц']) } />
        <Choice label="Форма" value={preferences.curvature} change={change('curvature')} options={ [['flat','Плоский'],['curved','Изогнутый']] } />
        <Choice label="Минимум ОЗУ" value={preferences.ram} change={change('ram')} options={ [8,16,32,64].map(n=>[String(n),n+' ГиБ']) } />
      </div>
      <div className="toolbar"><button className="secondary" onClick={()=>{setPreferences(emptyPreferences);setQuery('');}}>Сбросить</button><button className="secondary" onClick={()=>{seats.refresh();groups.refresh();}}>Обновить</button></div>
      <p>Режим Windows — текущий, не максимально поддерживаемый. Размер по EDID приблизительный, 24″ и 24,5″ не различаются надёжно. Форма — только подтверждённый паспорт. Неизвестные данные остаются в списке.</p>
      {seats.error ? <p role="alert">{seats.error}</p> : seats.loading&&!seats.data ? <p>Загрузка…</p> : !rows.length ? <p>Нет результатов.</p> :
        <div className="seat-results"><table><thead><tr><th>ПК / зона</th><th>Монитор</th><th>Текущий режим</th><th>Соответствие</th></tr></thead><tbody>
          {rows.map(({seat:s,rank,reasons})=><tr key={s.id}><td><strong>{s.name}</strong><small>{s.club} · {zone(s.id)?.name??'Зона не задана'}</small><small>{s.online?'В сети':'Не в сети'}</small></td>
          <td>{s.model??'Не определён'}<small>{s.widthCm&&s.heightCm?'EDID ≈ '+(Math.hypot(s.widthCm,s.heightCm)/2.54).toFixed(1)+'″ · '+date(s.detailAt):'EDID: размер неизвестен'}</small>
          {s.passport&&<small>Паспорт: {s.passport.diagonal??'—'}″ · {s.passport.curvature==='flat'?'плоский':s.passport.curvature==='curved'?'изогнутый':'форма неизвестна'} · {s.passport.nativeWidth??'—'}×{s.passport.nativeHeight??'—'} · до {s.passport.maxHz??'—'} Гц · {date(s.passport.checkedAt)}</small>}
          {s.passport?.sourceUrl&&<small>Источник: {s.passport.sourceUrl}</small>}
          {s.model&&s.code&&<button className="secondary" onClick={()=>setEdit(s)}>Паспорт модели</button>}</td>
          <td>{s.width&&s.height?s.width+'×'+s.height:'—'} / {s.hertz??'—'} Гц<small>{s.modeAt?date(s.modeAt):'Нет свежих данных'}</small><small>{s.ramBytes?Math.round(s.ramBytes/1024**3)+' ГиБ ОЗУ':'ОЗУ неизвестна'}</small></td>
          <td><strong className={'seat-rank-'+rank}>{matchLabels[rank]}</strong>{reasons.map(r=><small key={r}>{r}</small>)}</td></tr>)}
        </tbody></table></div>}
      {edit&&<PassportEditor key={edit.id+':'+edit.passport?.revision} seat={edit} props={props} close={()=>setEdit(null)} refresh={seats.refresh} />}
    </>}
  </section>;
}
