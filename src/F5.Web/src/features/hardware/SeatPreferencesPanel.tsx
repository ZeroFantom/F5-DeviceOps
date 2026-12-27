import { useState } from 'react';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { type Groups } from '../../shared/stations/types';
import { timing } from '../../config/runtime';
import { ApiError, messageOf, writeAdmin } from '../../shared/api/api';
import { emptyPreferences, matchLabels, type Seat, type Preferences, type Lookup, type Candidate } from './seatMatch';
import { date } from '../../shared/stations/TelemetryUi';
import './seat-preferences.css';
import { activityState, adjacentGroup, clubGroup, combinedMatch } from './seatSelection';
import { useSeatEvidence } from './useSeatEvidence';
import { activityReasons } from '../analytics/activityEvidence';
import { gameEvidenceLabel } from '../stations/software/GameInventoryLabels';
import type { Layout } from '../stations/fleet/ClubMapPanel';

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
export function SeatPreferencesPanel(props:PageProps & { openStation?:(id:string)=>void; active?:boolean }) {
  const [localExpanded,setExpanded]=useState(false);
  const expanded=props.active??localExpanded;
  const [preferences,setPreferences]=useState<Preferences>(emptyPreferences);
  const [query,setQuery]=useState(''),[edit,setEdit]=useState<Seat|null>(null);
  const [gameInput,setGameInput]=useState(''),[game,setGame]=useState(''),[count,setCount]=useState(1),[nearby,setNearby]=useState(false),[preferIdle,setPreferIdle]=useState(false),[epoch,setEpoch]=useState(0);
  const evidence=useSeatEvidence(expanded,game,props,epoch);
  const map=useResource<Layout>(expanded&&nearby?'/club-map':null,props);
  const seats=useResource<Seat[]>(expanded?'/hardware/seat-preferences':null,props,timing.poll.fleet);
  const groups=useResource<Groups>(expanded?'/station-groups':null,props,timing.poll.fleet);
  const zone=(id:string)=>groups.data?.groups.find(g=>g.agentIds.includes(id));
  const rows=(seats.data??[]).filter(s=>[s.name,s.club,s.model,zone(s.id)?.name,zone(s.id)?.tariffZone].some(v=>v?.toLowerCase().includes(query.trim().toLowerCase()))).map(s=>{
    const games=evidence.games?.rows.filter(x=>x.id===s.id)??[];
    const activity=evidence.activity?.rows.find(x=>x.observation.id===s.id);
    const hint=activityState(activity,evidence.now);
    const hintReason=hint==='unknown'&&activity?.observation.state!=='unknown'?'Нет свежей оценки':activityReasons[activity?.observation.reason??'']??'Нет данных';
    return {seat:s,games,hint,hintReason,activityAt:activity?.observation.usageAt,...combinedMatch(s,preferences,game,games,evidence.gameValid)};
  }).sort((a,b)=>a.rank-b.rank||(preferIdle?Number(b.hint==='likely-idle')-Number(a.hint==='likely-idle'):0)||a.seat.name.localeCompare(b.seat.name,'ru',{numeric:true}));
  const matches=rows.filter(r=>r.rank===0).map(r=>r.seat);
  const suggested=nearby?(map.error?[]:adjacentGroup(matches,map.data?.seats??[],count)):clubGroup(matches,count);
  const change=(key:keyof Preferences)=>(value:string)=>setPreferences(p=>({...p,[key]:value}));
  return <section className="seat-picker" aria-label="Подбор места">
    {props.active===undefined&&<div className="section-heading"><h2>Подбор места</h2><button className="secondary" aria-expanded={expanded} onClick={()=>{setExpanded(!expanded);setEdit(null);}}>{expanded?'Свернуть':'Подобрать ПК'}</button></div>}
    {expanded&&<>
      <p>Уточните пожелания гостя (все поля необязательны). Список не подтверждает наличие свободного места или бронирование.</p>
      <form className="seat-search" onSubmit={e=>{e.preventDefault();setGame(gameInput.trim());setEpoch(x=>x+1);}}>
        <label>Игра (необязательно)<input value={gameInput} onChange={e=>setGameInput(e.target.value)} maxLength={120} placeholder="Например, CS2 или 730" /></label>
        <button type="submit" className="secondary">Проверить опись</button>
      </form>
      <div className="seat-filters">
        <label>Количество мест<select value={count} onChange={e=>setCount(Number(e.target.value))}>{Array.from({length:20},(_,i)=><option key={i+1}>{i+1}</option>)}</select></label>
        <label>ПК, зона или модель<input type="search" value={query} onChange={e=>setQuery(e.target.value)} maxLength={128} placeholder="Поиск по клубу" /></label>
        <Choice label="Диагональ" value={preferences.diagonal} change={change('diagonal')} options={ [['24','Около 24″ (вкл. 24,5″)'],['27','Около 27″'],['32','Около 32″'],['other','Другая']] } />
        <Choice label="Разрешение сейчас" value={preferences.resolution} change={change('resolution')} options={ [['1920×1080','Full HD 1920×1080'],['2560×1440','QHD / 2K 2560×1440'],['3840×2160','4K 3840×2160']] } />
        <Choice label="Минимум Гц сейчас" value={preferences.hertz} change={change('hertz')} options={ [60,120,144,165,180,240,280,360,480].map(n=>[String(n),n+' Гц']) } />
        <Choice label="Форма" value={preferences.curvature} change={change('curvature')} options={ [['flat','Плоский'],['curved','Изогнутый']] } />
        <Choice label="Минимум ОЗУ" value={preferences.ram} change={change('ram')} options={ [8,16,32,64].map(n=>[String(n),n+' ГиБ']) } />
      </div>
      <div className="seat-options"><label><input type="checkbox" checked={nearby} onChange={e=>setNearby(e.target.checked)} /> Рядом по схеме зала</label><label><input type="checkbox" checked={preferIdle} onChange={e=>setPreferIdle(e.target.checked)} /> Сначала вероятно простаивающие</label></div>
      <div className="toolbar"><button className="secondary" onClick={()=>{setPreferences(emptyPreferences);setQuery('');setGame('');setGameInput('');setCount(1);setNearby(false);setPreferIdle(false);}}>Сбросить</button><button className="secondary" onClick={()=>{seats.refresh();groups.refresh();map.refresh();setEpoch(x=>x+1);}}>Обновить</button></div>
      {game&&<p role="status">Игра: {game} · {!evidence.games?'Чтение описи…':evidence.games.error?'Не удалось получить опись':!evidence.games.complete?'Частичная выдача, не все записи просмотрены':`${evidence.games.rows.length} наблюдений`}. Нет записи не означает, что игра отсутствует.</p>}
      {evidence.activity?.error&&<p role="status">Оценка активности недоступна.</p>}
      {evidence.activity&&!evidence.activity.complete&&!evidence.activity.error&&<p role="status">Оценка активности частичная.</p>}
      <p>Оценка активности вероятностная, не LANGAME и не подтверждение свободного места. Устаревшие оценки становятся неизвестными. Проверьте каждое место лично.</p>
      {seats.data&&!seats.error&&<div className="seat-recommendation" role="status"><strong>Кандидаты: {matches.length} по заданным параметрам · нужно {count}</strong><span>{suggested.length===count?suggested.map(s=>s.name).join(' · '):nearby?'Нет подтверждённой связной группы такого размера на схеме.':'Недостаточно совпадений в одном клубе; проверьте неизвестные варианты.'}</span>{nearby&&<small>Только соседние клетки существующей схемы в одном клубе, не проверка фактической расстановки.</small>}</div>}

      <p>Режим Windows — текущий, не максимально поддерживаемый. Размер по EDID приблизительный, 24″ и 24,5″ не различаются надёжно. Форма — только подтверждённый паспорт. Неизвестные данные остаются в списке.</p>
      {seats.error ? <p role="alert">{seats.error}</p> : seats.loading&&!seats.data ? <p>Загрузка…</p> : !rows.length ? <p>Нет результатов.</p> :
        <div className="seat-results" role="region" aria-label="Результаты подбора" tabIndex={0}><table><thead><tr><th>ПК / зона</th><th>Монитор</th><th>Текущий режим</th><th>Игра / активность</th><th>Соответствие</th></tr></thead><tbody>
          {rows.map(({seat:s,rank,hardware,game:gameMatch,games,hint,hintReason,activityAt})=><tr key={s.id}><td data-label="ПК / зона">{props.openStation?<button type="button" className="secondary" onClick={()=>props.openStation?.(s.id)}>{s.name}</button>:<strong>{s.name}</strong>}<small>{s.club} · {zone(s.id)?.name??'Зона не задана'}</small><small>{s.online?'В сети':'Не в сети'}</small></td>
          <td data-label="Монитор">{s.model??'Не определён'}<small>{s.widthCm&&s.heightCm?'EDID ≈ '+(Math.hypot(s.widthCm,s.heightCm)/2.54).toFixed(1)+'″ · '+date(s.detailAt):'EDID: размер неизвестен'}</small>
          {s.passport&&<small>Паспорт: {s.passport.diagonal??'—'}″ · {s.passport.curvature==='flat'?'плоский':s.passport.curvature==='curved'?'изогнутый':'форма неизвестна'} · {s.passport.nativeWidth??'—'}×{s.passport.nativeHeight??'—'} · до {s.passport.maxHz??'—'} Гц · {date(s.passport.checkedAt)}</small>}
          {s.passport?.sourceUrl&&<small>Источник: {s.passport.sourceUrl}</small>}
          {!props.openStation&&s.model&&s.code&&<button className="secondary" onClick={()=>setEdit(s)}>Паспорт модели</button>}</td>
          <td data-label="Текущий режим">{s.width&&s.height?s.width+'×'+s.height:'—'} / {s.hertz??'—'} Гц<small>{s.modeAt?date(s.modeAt):'Нет свежих данных'}</small><small>{s.ramBytes?Math.round(s.ramBytes/1024**3)+' ГиБ ОЗУ':'ОЗУ неизвестна'}</small></td>
          <td data-label="Игра / активность"><strong>{gameMatch.label}</strong>{games.map((g,i)=><small key={i}>{g.game.name} · {g.game.launcher} · {gameEvidenceLabel(g.game.evidence)} · {date(g.at)}</small>)}<small>{hint==='likely-idle'?'Вероятно простаивает':hint==='likely-occupied'?'Вероятно занят':'Активность неизвестна'}</small><small>{hintReason}{activityAt?' · '+date(activityAt):''}</small></td>
          <td data-label="Соответствие"><strong className={'seat-rank-'+rank}>{matchLabels[rank]}</strong>{hardware.reasons.map(r=><small key={r}>{r}</small>)}</td></tr>)}
        </tbody></table></div>}
      {!props.openStation&&edit&&<PassportEditor key={edit.id+':'+edit.passport?.revision} seat={edit} props={props} close={()=>setEdit(null)} refresh={seats.refresh} />}
    </>}
  </section>;
}
