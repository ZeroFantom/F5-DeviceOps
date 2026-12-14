import {AnalyticsOverview,hours} from './AnalyticsOverview';
import {ChartModeSwitch,GroupedCharts,useDepth} from './ChartMode';
import {RefreshCw} from 'lucide-react';
import {DataTable} from './DataTable';
import {gameLabel} from './GameLabels';
import {ChartDeck,Sections} from './Timeline';
import {SelectField,choices} from './WorkspaceUi';
import {useState} from 'react';
import {useResource,StationSelect,Metrics,Rank,Trend,number,bytes,date} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
interface Usage {name:string;runningSeconds:number;activeSeconds:number;observedStarts:number;stations:number}
interface Traffic {id:string;name:string;downloadBytes:number;uploadBytes:number;peakDownloadMbps:number;peakUploadMbps:number}
interface Activity {id:string;name:string;activeSeconds:number;gameSeconds:number}
interface GameStation {id:string;game:string;name:string;activeSeconds:number;runningSeconds:number;observedStarts:number}
interface DailyUsage {at:string;name:string;game:boolean;runningSeconds:number;activeSeconds:number;observedStarts:number}
interface Graphics {averageGpuPercent:number|null;peakGpuPercent:number|null;averageDedicatedBytes:number|null;peakDedicatedBytes:number|null;averageSharedBytes:number|null;peakSharedBytes:number|null;gpuSamples:number;dedicatedSamples:number;sharedSamples:number}
interface HourlyUsage {at:string;runningSeconds:number;activeSeconds:number;observedStarts:number;averageCpuPercent:number|null;peakCpuPercent:number|null;averageRamBytes:number|null;peakRamBytes:number|null;cpuSamples:number;ramSamples:number;graphics?:Graphics|null}
interface ResourceUsage {at:string;name:string;game:boolean;launcher:boolean;averageCpuPercent:number|null;peakCpuPercent:number|null;averageRamBytes:number|null;peakRamBytes:number|null;cpuSamples:number;ramSamples:number;graphics?:Graphics|null}
interface MapUsage {map:string;mode:string;loadedSeconds:number;liveSeconds:number;observedEntries:number;stations:number}
interface SessionMetric {average:number|null;peak:number|null;samples:number}
interface SessionRow {session:string;stationId:string;station:string;name:string;game:boolean;started:string;lastSeen:string;state:'observed'|'not-observed'|'gap';runningSeconds:number;activeSeconds:number;cpu:SessionMetric;ram:SessionMetric;gpu:SessionMetric;dedicated:SessionMetric;shared:SessionMetric;lastMap:string|null;lastMode:string|null}
interface SessionPage {rows:SessionRow[];hasMore:boolean;page:number}
interface DotaMatch {matchId:string;firstSeen:string;lastSeen:string;liveSeconds:number;observedSeconds:number;stations:number}
interface FramePoint {at:string;stationId:string;station:string;frames:number;fps:number;meanFrameMs:number;p99FrameMs:number;low1Fps:number;low01Fps:number|null}
interface PerformanceStation {id:string;name:string;samples:number;fps:number|null;low1Fps:number|null;low01Fps:number|null;meanFrameMs:number|null;meanP99Ms:number|null;recentSamples:number;baselineSamples:number;recentFps:number|null;baselineFps:number|null;recentLow1:number|null;baselineLow1:number|null;fpsChangePercent:number|null;low1ChangePercent:number|null;status:'insufficient'|'possible-drop'|'no-drop-detected'|'no-data'}
interface PerformanceComparison {from:string;recentFrom:string;to:string;minimumSamples:number;stations:PerformanceStation[]}
interface ActivityCell {weekday:number;hour:number;runningSeconds:number;activeSeconds:number;observedStarts:number;observedHours:number}
interface ActivityHeatmap {from:string;to:string;stations:number;utcOffsetMinutes:number;cells:ActivityCell[]}
export interface Report {days:number;from:string;to:string;stations:number;games:Usage[];applications:Usage[];traffic:Traffic[];activity:Activity[];gameStations:GameStation[];daily?:DailyUsage[];resources?:ResourceUsage[];cs2Maps?:MapUsage[];dotaMatches?:DotaMatch[];dotaUniqueMatches?:number}
function HourDistribution({cells,metric,format}:{cells:ActivityCell[];metric:'observedStarts'|'runningSeconds'|'activeSeconds';format:(value:number)=>string}){
 const depth=useDepth();
 const sums=Array<number|null>(24).fill(null);
 for(const cell of cells)sums[cell.hour]=(sums[cell.hour]??0)+cell[metric];
 const peak=Math.max(0,...sums.map(v=>v??0));
 const hour=(i:number)=>String(i).padStart(2,'0')+':00';
 const [at,setAt]=useState<number>();
 const selected=at??sums.indexOf(peak);
 const read=(i:number)=>hour(i)+' · '+(sums[i]==null?'нет замеров':format(sums[i]!));
 return <div className="hour-distribution">
  <div className="section-heading"><h3>Сумма по часам суток</h3>
   <span>{selected>=0&&(at===undefined&&peak>0?'Пик · ':'')}{selected>=0&&read(selected)}</span>
  </div>
  <div className="hour-bars" onMouseLeave={()=>setAt(undefined)}>{sums.map((v,i)=>{
   const height=peak&&v?88*v/peak:0,y=100-height;
   return <button type="button" key={i} aria-label={read(i)} aria-pressed={selected===i}
    onMouseEnter={()=>setAt(i)} onClick={()=>setAt(i)} onFocus={()=>setAt(i)} onBlur={()=>setAt(undefined)}>
    <svg viewBox="0 0 34 104" preserveAspectRatio="none" aria-hidden="true">
     {height>0?<><rect x="2" width="25" height={height} y={y} rx={depth?0:3} fill="currentColor"/>
      {depth&&<g><path d={'M2 '+y+'l5 -5h25l-5 5Z'} fill="#ddd4ff"/>
       <path d={'M27 '+y+'l5 -5v'+height+'l-5 5Z'} fill="currentColor" opacity=".52"/></g>}</>:
      <rect x="2" y="98" width="25" height="2" fill={v==null?'#34394b':'currentColor'}/>}
    </svg>
    <small>{hour(i).slice(0,2)}</small>
   </button>;
  })}</div>
 </div>;
}
export function AnalyticsPanel(props:PageProps){
 const fleet=useResource<Station[]>('/agents',props),[id,setId]=useState(''),[days,setDays]=useState(7),[detail,setDetail]=useState(''),[interval,setIntervalHours]=useState(24),[sessionPage,setSessionPage]=useState(0);
 const [section,setSection]=useState('Обзор');
 const data=useResource<Report>('/analytics?'+new URLSearchParams({days:String(days),...(id?{id}:{})}),props),d=data.data;
 const daily=d?.daily||[],resources=d?.resources||[];
 const subjects=[...new Set([...daily.filter(x=>x.game).map(x=>x.name),...resources.map(x=>x.name)])].sort(),subject=subjects.includes(detail)?detail:subjects[0]||'';
 const isGame=daily.some(x=>x.name===subject&&x.game)||resources.some(x=>x.name===subject&&x.game);
 const time=daily.filter(x=>x.name===subject&&x.game===isGame),load=resources.filter(x=>x.name===subject&&x.game===isGame);
 const hourly=useResource<HourlyUsage[]>(section==='По часам'&&subject?'/analytics/hourly?'+new URLSearchParams({name:subject,game:String(isGame),hours:String(interval),...(id?{id}:{})}):null,props,30000);
 const hourRows=hourly.data||[];
 const sessions=useResource<SessionPage>(section==='Сессии'&&subject?'/analytics/sessions?'+new URLSearchParams({name:subject,game:String(isGame),days:String(days),page:String(sessionPage),...(id?{id}:{})}):null,props,30000);
 const sessionRows=sessions.data?.rows||[];
 const frameData=useResource<FramePoint[]>(section==='FPS'&&subject&&isGame?'/analytics/frames?'+new URLSearchParams({name:subject,hours:String(interval),...(id?{id}:{})}):null,props,30000);
 const frameRows=frameData.data||[];
 const [heatScope,setHeatScope]=useState<'all'|'subject'>('all'),[heatDays,setHeatDays]=useState(7),[heatMetric,setHeatMetric]=useState<'activeSeconds'|'runningSeconds'|'observedStarts'>('activeSeconds');
 const [heatOffset,setHeatOffset]=useState(()=>Math.max(-720,Math.min(840,Math.round(-new Date().getTimezoneOffset()/60)*60)));
 const heatData=useResource<ActivityHeatmap>(section==='Активность'&&d?'/analytics/heatmap?'+new URLSearchParams({days:String(heatDays),offset:String(heatOffset),...(id?{id}:{}),...(heatScope==='subject'&&subject?{name:subject,game:String(isGame)}:{})}):null,props,30000);
 const heatCells=new Map((heatData.data?.cells||[]).map(x=>[x.weekday+':'+x.hour,x]));
 const heatMax=Math.max(1,...(heatData.data?.cells||[]).map(x=>x[heatMetric]));
 const weekdayNames=['Пн','Вт','Ср','Чт','Пт','Сб','Вс'];
 const heatFormat=(v:number)=>heatMetric==='observedStarts'?number(v):hours(v);
 const performance=useResource<PerformanceComparison>(section==='FPS'&&subject&&isGame?'/analytics/performance?'+new URLSearchParams({name:subject,hours:String(interval)}):null,props,30000);
 const comparison=performance.data,comparisonRows=comparison?.stations||[];
 const eligible=comparisonRows.filter(x=>x.samples>=(comparison?.minimumSamples??5));
 const ranked=eligible.filter(x=>x.fps!=null);
 const [onlyDrops,setOnlyDrops]=useState(false);
 const performanceStatus={'insufficient':'Мало данных','possible-drop':'Возможная просадка','no-drop-detected':'Просадка не выявлена','no-data':'Нет замеров'};
 const changePercent=(v:number|null)=>v==null?'—':(v>0?'+':'')+number(v,'%');
 const sessionStatus={observed:'Наблюдается','not-observed':'Перестала наблюдаться',gap:'Разрыв измерений'};
 function refresh(){
  data.refresh();fleet.refresh();
  if(section==='По часам')hourly.refresh();
  if(section==='Сессии')sessions.refresh();
  if(section==='Активность')heatData.refresh();
  if(section==='FPS'){frameData.refresh();performance.refresh();}
 }
 const showSubject=['По дням','По часам','FPS','Сессии','Активность'].includes(section);
 return <GroupedCharts.Provider value={true}><div className="settings-stack analytics">
 <div className="analytics-controls">
  <StationSelect history stations={fleet.data||[]} all value={id} onChange={v=>{setId(v);setSessionPage(0);}}/>
  {section==='Активность'?<SelectField label="Период" value={String(heatDays)} onChange={v=>setHeatDays(Number(v))} options={choices([['1','24 часовых интервала'],['7','7 дней'],['30','30 дней']])}/>:section==='По часам'||section==='FPS'?<SelectField label="Интервал" value={String(interval)} onChange={v=>setIntervalHours(Number(v))} options={choices([['24','24 часа'],['72','72 часа'],['168','7 дней']])}/>:<SelectField label="Период" value={String(days)} onChange={v=>{setDays(Number(v));setSessionPage(0);}} options={choices([['1','Сегодня (UTC)'],['7','7 дней'],['30','30 дней'],['90','90 дней']])}/>}
  {section==='Активность'?<SelectField label="Объект" value={heatScope==='all'?'':subject}
   onChange={v=>{setHeatScope(v?'subject':'all');if(v){setDetail(v);setSessionPage(0);}}}
   options={[{value:'',label:'Все игры'},...subjects.map(x=>({value:x,label:x}))]}/>:
   showSubject&&<SelectField label="Игра / лаунчер" value={subject} onChange={v=>{setDetail(v);setSessionPage(0);}} disabled={!subjects.length} options={subjects.map(x=>({value:x,label:x}))}/>}
  {d&&!showSubject&&<small>{d.stations} ПК · {d.from.slice(0,10)} — {d.to.slice(0,10)} UTC</small>}
  {section!=='Сессии'&&<ChartModeSwitch/>}
  <button className="secondary" aria-label="Обновить аналитику" title="Обновить аналитику" onClick={refresh} disabled={data.loading}><RefreshCw size={17}/></button>
 </div>
 {data.loading&&!d&&<p role="status">Загрузка…</p>}{fleet.error&&<p role="alert">{fleet.error}</p>}{data.error&&<p role="alert">{data.error}</p>}
 <Sections label="Разделы аналитики" items={['Обзор','По дням','По часам','Активность','FPS','Сессии','CS2','Dota 2']} value={section} onChange={setSection}/>
 {d&&<>
 {section==='Обзор'&&<AnalyticsOverview data={d} inspect={name=>{setDetail(name);setSessionPage(0);setSection('По дням');}}/>}
 {showSubject&&section!=='Активность'&&!subjects.length&&<p>Нет данных по играм и лаунчерам за период.</p>}
 {section==='По дням'&&<> <ChartDeck key={JSON.stringify([id,subject,days,interval])}><Trend title="Время работы и активности, ч" points={time} daily gapMs={90000000} series={[{label:'Работа',read:p=>p.runningSeconds/3600},{label:'Активность',read:p=>p.activeSeconds/3600}]}/><Trend title="Запуски за день" points={time} daily gapMs={90000000} series={[{label:'Наблюдаемые запуски',read:p=>p.observedStarts}]}/><Trend title="CPU, %" points={load} max={100} daily gapMs={90000000} series={[{label:'Среднее',read:p=>p.averageCpuPercent},{label:'Пик',read:p=>p.peakCpuPercent}]}/><Trend title="RAM, ГиБ" points={load} daily gapMs={90000000} series={[{label:'Среднее',read:p=>p.averageRamBytes==null?null:p.averageRamBytes/1073741824},{label:'Пик',read:p=>p.peakRamBytes==null?null:p.peakRamBytes/1073741824}]}/>
 <Trend title="GPU по дням, %" points={load} max={100} daily gapMs={90000000} series={[{label:'Среднее',read:p=>p.graphics?.averageGpuPercent},{label:'Пик',read:p=>p.graphics?.peakGpuPercent}]}/><Trend title="Видеопамять по дням, ГиБ" points={load} daily gapMs={90000000} series={[{label:'Выделенная',read:p=>p.graphics?.averageDedicatedBytes==null?null:p.graphics.averageDedicatedBytes/1073741824},{label:'Общая',read:p=>p.graphics?.averageSharedBytes==null?null:p.graphics.averageSharedBytes/1073741824}]}/><Trend title="Доля активного времени, %" points={time} daily gapMs={90000000} max={100} series={[{label:"Активность / работа",read:p=>p.runningSeconds>0?100*p.activeSeconds/p.runningSeconds:null}]}/></ChartDeck>
 <details className="chart-notes"><summary>Как считаются показатели</summary>Дни учитываются по UTC. CPU показывает долю вычислительной мощности ПК, RAM — сумму рабочих наборов процессов. GPU показывает наиболее загруженный движок игры. Видеопамять может включать разделяемые ресурсы. Доля активности — отношение активного времени к времени работы.</details>
 {!load.length?<section className="panel"><h3>Активность по дням</h3>
 {time.length>0&&<DataTable columns={['Дата UTC','Время работы','Активное время','Запуски']}>
  {time.slice().reverse().map(x=><tr key={x.at}><td>{x.at.slice(0,10)}</td><td>{hours(x.runningSeconds)}</td><td>{hours(x.activeSeconds)}</td><td>{x.observedStarts}</td></tr>)}
 </DataTable>}<p>Нет измерений ресурсов.</p></section>:
 <section className="panel"><h3>Ресурсы по дням</h3><DataTable columns={["Дата UTC", "Работа / активность", "Запуски", "CPU сред. / пик", "RAM сред. / пик", "GPU сред. / пик", "Выделенная VRAM сред. / пик", "Общая GPU-память сред. / пик", "Замеры CPU / RAM / GPU"]}>{[...new Set([...time,...load].map(x=>x.at))].sort().reverse().map(at=>{
 const x=load.find(r=>r.at===at),entry=time.find(r=>r.at===at);
 return <tr key={at}><td>{at.slice(0,10)}</td><td>{entry?hours(entry.runningSeconds)+' / '+hours(entry.activeSeconds):'—'}</td><td>{entry?.observedStarts??'—'}</td><td>{number(x?.averageCpuPercent,'%')} / {number(x?.peakCpuPercent,'%')}</td><td>{bytes(x?.averageRamBytes)} / {bytes(x?.peakRamBytes)}</td><td>{number(x?.graphics?.averageGpuPercent,"%")} / {number(x?.graphics?.peakGpuPercent,"%")}</td><td>{bytes(x?.graphics?.averageDedicatedBytes)} / {bytes(x?.graphics?.peakDedicatedBytes)}</td><td>{bytes(x?.graphics?.averageSharedBytes)} / {bytes(x?.graphics?.peakSharedBytes)}</td><td>{x?.cpuSamples??'—'} / {x?.ramSamples??'—'} / {x?.graphics?.gpuSamples??'—'}</td></tr>;})}</DataTable></section>}</>}
 {section==='По часам'&&<> <section className="panel"><div className="toolbar"><h3>Почасовая история</h3></div><p>Интервалы UTC; текущий час неполный. Время суммируется по выбранным ПК. Пропущенные измерения не считаются нулями. История появляется после обновления сервера.</p>{hourly.error&&<p role="alert">{hourly.error}</p>}{hourly.loading&&<p>Загрузка…</p>}{!hourly.loading&&!hourRows.length&&<p>Нет почасовых измерений.</p>}</section>
 <ChartDeck key={JSON.stringify([id,subject,days,interval])}><Trend title="Активность по часам, ч" points={hourRows} gapMs={3600001} series={[{label:'Работа',read:p=>p.runningSeconds/3600},{label:'Активность',read:p=>p.activeSeconds/3600}]}/><Trend title="CPU по часам, %" points={hourRows} max={100} gapMs={3600001} series={[{label:'Среднее',read:p=>p.averageCpuPercent},{label:'Пик',read:p=>p.peakCpuPercent}]}/><Trend title="RAM по часам, ГиБ" points={hourRows} gapMs={3600001} series={[{label:'Среднее',read:p=>p.averageRamBytes==null?null:p.averageRamBytes/1073741824},{label:'Пик',read:p=>p.peakRamBytes==null?null:p.peakRamBytes/1073741824}]}/><Trend title="Запуски по часам" points={hourRows} gapMs={3600001} series={[{label:'Запуски',read:p=>p.observedStarts}]}/>
 <Trend title="GPU по часам, %" points={hourRows} max={100} gapMs={3600001} series={[{label:'Среднее',read:p=>p.graphics?.averageGpuPercent},{label:'Пик',read:p=>p.graphics?.peakGpuPercent}]}/><Trend title="Видеопамять по часам, ГиБ" points={hourRows} gapMs={3600001} series={[{label:'Выделенная',read:p=>p.graphics?.averageDedicatedBytes==null?null:p.graphics.averageDedicatedBytes/1073741824},{label:'Общая',read:p=>p.graphics?.averageSharedBytes==null?null:p.graphics.averageSharedBytes/1073741824}]}/><Trend title="Доля активного времени, %" points={hourRows} gapMs={3600001} max={100} series={[{label:"Активность / работа",read:p=>p.runningSeconds>0?100*p.activeSeconds/p.runningSeconds:null}]}/></ChartDeck>
 <section className="panel"><h3>Таблица почасовых измерений</h3><DataTable columns={["Начало часа UTC", "Работа / активность", "Запуски", "CPU сред. / пик", "RAM сред. / пик", "GPU сред. / пик", "Выделенная VRAM сред. / пик", "Общая GPU-память сред. / пик", "Замеры CPU / RAM / GPU"]}>{hourRows.slice().reverse().map(x=><tr key={x.at}><td>{x.at.slice(0,16).replace('T',' ')}</td><td>{hours(x.runningSeconds)} / {hours(x.activeSeconds)}</td><td>{x.observedStarts}</td><td>{number(x.averageCpuPercent,'%')} / {number(x.peakCpuPercent,'%')}</td><td>{bytes(x.averageRamBytes)} / {bytes(x.peakRamBytes)}</td><td>{number(x.graphics?.averageGpuPercent,"%")} / {number(x.graphics?.peakGpuPercent,"%")}</td><td>{bytes(x.graphics?.averageDedicatedBytes)} / {bytes(x.graphics?.peakDedicatedBytes)}</td><td>{bytes(x.graphics?.averageSharedBytes)} / {bytes(x.graphics?.peakSharedBytes)}</td><td>{x.cpuSamples} / {x.ramSamples} / {x.graphics?.gpuSamples??0}</td></tr>)}</DataTable></section></>}
 {section==='Активность'&&<> <section className="panel"><div className="toolbar"><h3>Тепловая карта активности</h3></div>
 <div className="toolbar"><SelectField label="Показатель" value={heatMetric} onChange={v=>setHeatMetric(v as typeof heatMetric)} options={choices([['activeSeconds','Активное время'],['runningSeconds','Время работы'],['observedStarts','Наблюдаемые запуски']])}/><SelectField label="Смещение UTC" value={String(heatOffset)} onChange={v=>setHeatOffset(Number(v))} options={Array.from({length:27},(_,i)=>(i-12)*60).map(v=>({value:String(v),label:'UTC'+(v>=0?'+':'')+v/60}))}/></div>
 <p>Сумма по выбранным ПК и дням недели. Текущий час неполный. Прочерк означает отсутствие замеров. Смещение UTC фиксированное.</p>
 {heatData.error&&<p role="alert">{heatData.error}</p>}{heatData.loading&&<p>Загрузка…</p>}{heatData.data&&<><p>{date(heatData.data.from)} — {date(heatData.data.to)} · ПК: {heatData.data.stations}</p>
 {heatData.data.cells.length>0&&<HourDistribution cells={heatData.data.cells} metric={heatMetric} format={heatFormat}/>}
 <div className="table-scroll heat-grid"><table aria-label="Тепловая карта по дням недели и часам"><thead><tr><th>День</th>{Array.from({length:24},(_,h)=><th key={h}>{String(h).padStart(2,'0')}</th>)}</tr></thead><tbody>{weekdayNames.map((day,w)=><tr key={day}><th scope="row">{day}</th>{Array.from({length:24},(_,h)=>{const cell=heatCells.get(w+':'+h);const v=cell?.[heatMetric];const label=cell&&v!=null?heatFormat(v):'—';return <td key={h} title={day+' '+String(h).padStart(2,'0')+':00 · '+label+(cell?' · наблюдаемых часовых интервалов: '+cell.observedHours:'')} className={cell&&v!=null&&v>0?'heat-cell heat-'+Math.min(7,Math.max(1,Math.ceil(7*v/heatMax))):undefined}>{label}</td>;})}</tr>)}</tbody></table></div>
 <p>Интенсивность: от меньшего к большему значению. Максимум: {heatFormat(Math.max(0,...heatData.data.cells.map(x=>x[heatMetric])))}</p>{!heatData.data.cells.length&&<p>Нет почасовых наблюдений для выбранного объекта.</p>}</>}</section></>}
 {section==='FPS'&&<> <section className="panel"><div className="toolbar"><h3>FPS и Frame Time · {subject||'—'}</h3></div><p>До 500 последних коротких замеров выбранного интервала. FPS рассчитан по Present() основного swap chain, не равен частоте реально отображённых кадров. Low — обратная величина среднего времени самых медленных 1% / 0,1% кадров отдельного замера; для 0,1% нужно не менее 1000 кадров. Пропуски не заполняются. Для графика выберите один ПК.</p>{frameData.error&&<p role="alert">{frameData.error}</p>}{frameData.loading&&<p>Загрузка…</p>}{!frameData.loading&&!frameRows.length&&<p>Нет измерений. Нужен настроенный PresentMon на ПК.</p>}</section>
 {id&&<ChartDeck key={JSON.stringify([id,subject,days,interval])}><Trend title="FPS и Low" points={frameRows} gapMs={90000} series={[{label:'FPS',read:p=>p.fps},{label:'1% Low',read:p=>p.low1Fps},{label:'0,1% Low',read:p=>p.low01Fps}]}/><Trend title="Время кадра, мс" points={frameRows} gapMs={90000} series={[{label:'Среднее',read:p=>p.meanFrameMs},{label:'P99',read:p=>p.p99FrameMs}]}/></ChartDeck>}
 <section className="panel"><div className="toolbar"><h3>Сравнение производительности · {subject||'—'}</h3></div><p>Сравнение всех ПК клуба независимо от фильтра станции. Средние по отдельным замерам PresentMon за выбранный почасовой период; это не контролируемый бенчмарк. Возможная просадка: падение среднего FPS или 1% Low на 25% и более относительно предыдущих 75% периода, не менее 5 замеров в каждой части. Различия карт, настроек и нагрузки могут объяснять результат.</p>{comparison&&<p>Базовый период: {date(comparison.from)} — {date(comparison.recentFrom)}; недавний: {date(comparison.recentFrom)} — {date(comparison.to)}.</p>}{performance.error&&<p role="alert">{performance.error}</p>}{performance.loading&&<p>Загрузка…</p>}{comparison&&<><Metrics items={[{label:'ПК с измерениями',value:number(comparisonRows.filter(x=>x.samples>0).length)},{label:'ПК с 5+ замерами',value:number(eligible.length)},{label:'Возможные просадки',value:number(comparisonRows.filter(x=>x.status==='possible-drop').length)},{label:'Нет данных',value:number(comparisonRows.filter(x=>x.status==='no-data').length)}]}/><div className="settings-columns"><Rank title="Средний FPS по ПК" items={ranked.map(x=>({name:x.name,value:x.fps!}))}/><Rank title="Средний 1% Low по ПК" items={eligible.filter(x=>x.low1Fps!=null).map(x=>({name:x.name,value:x.low1Fps!}))}/></div>
 <label><input type="checkbox" checked={onlyDrops} onChange={e=>setOnlyDrops(e.target.checked)}/> Только возможные просадки</label>
 <DataTable columns={["ПК", "Замеры", "FPS", "1% Low", "0,1% Low", "Frame Time / P99, мс", "FPS до / недавно", "1% Low до / недавно", "Изменение FPS / Low", "Замеры до / недавно", "Статус"]}>{comparisonRows.filter(x=>!onlyDrops||x.status==='possible-drop').map(x=><tr key={x.id}><td>{x.name}</td><td>{x.samples}</td><td>{number(x.fps)}</td><td>{number(x.low1Fps)}</td><td>{number(x.low01Fps)}</td><td>{number(x.meanFrameMs)} / {number(x.meanP99Ms)}</td><td>{number(x.baselineFps)} / {number(x.recentFps)}</td><td>{number(x.baselineLow1)} / {number(x.recentLow1)}</td><td>{changePercent(x.fpsChangePercent)} / {changePercent(x.low1ChangePercent)}</td><td>{x.baselineSamples} / {x.recentSamples}</td><td>{performanceStatus[x.status]}</td></tr>)}</DataTable></>}</section>
 <section className="panel"><h3>Замеры кадров</h3><DataTable columns={["ПК", "Время", "FPS", "1% Low", "0,1% Low", "Frame Time сред. / P99, мс", "Кадров"]}>{frameRows.slice().reverse().map(x=><tr key={x.stationId+':'+x.at}><td>{x.station}</td><td>{date(x.at)}</td><td>{number(x.fps)}</td><td>{number(x.low1Fps)}</td><td>{number(x.low01Fps)}</td><td>{number(x.meanFrameMs)} / {number(x.p99FrameMs)}</td><td>{x.frames}</td></tr>)}</DataTable></section></>}
 {section==='Сессии'&&<> <section className="panel"><div className="toolbar"><h3>История сессий · {subject||'—'}</h3></div><p>Начало и конец наблюдения, а не точное время запуска/закрытия процесса. При обрыве связи длительность не увеличивается. Сессии, пересекающие выбранный период, показаны целиком. Последняя карта — последнее подтверждённое наблюдение.</p>
 {sessions.error&&<p role="alert">{sessions.error}</p>}{sessions.loading&&<p>Загрузка…</p>}{!sessions.loading&&!sessionRows.length&&<p>Нет наблюдаемых сессий.</p>}
 <DataTable columns={["ПК", "Первое / последнее наблюдение", "Статус", "Работа / активность", "CPU сред. / пик", "GPU сред. / пик", "RAM сред. / пик", "VRAM выделенная сред. / пик", "Общая GPU-память сред. / пик", "Последняя карта / режим"]}>{sessionRows.map(x=><tr key={x.session}><td>{x.station}</td><td>{date(x.started)} / {date(x.lastSeen)}</td><td>{sessionStatus[x.state]}</td><td>{hours(x.runningSeconds)} / {hours(x.activeSeconds)}</td><td>{number(x.cpu.average,'%')} / {number(x.cpu.peak,'%')}</td><td>{number(x.gpu.average,'%')} / {number(x.gpu.peak,'%')}</td><td>{bytes(x.ram.average)} / {bytes(x.ram.peak)}</td><td>{bytes(x.dedicated.average)} / {bytes(x.dedicated.peak)}</td><td>{bytes(x.shared.average)} / {bytes(x.shared.peak)}</td><td>{gameLabel(x.lastMap)} / {gameLabel(x.lastMode)}</td></tr>)}</DataTable>
 <div className="toolbar"><button className="secondary" disabled={sessionPage===0||sessions.loading} onClick={()=>setSessionPage(x=>Math.max(0,x-1))}>Назад</button><span>Страница {sessionPage+1}</span><button className="secondary" disabled={!sessions.data?.hasMore||sessions.loading} onClick={()=>setSessionPage(x=>Math.min(99,x+1))}>Далее</button></div></section></>}
 {section==='CS2'&&<> <section className="panel"><h3>CS2 · карты и режимы</h3><p>Только данные GSI от выбранных ПК за указанный период. Входы — наблюдаемые переходы на карту или возобновление измерений, не точное число матчей. Фаза live может включать наблюдение за игрой; перерывы в телеметрии не учитываются.</p>
 <div className="settings-columns"><Rank title="Карты · время live" items={(d.cs2Maps||[]).map(x=>({name:gameLabel(x.map)+' · '+gameLabel(x.mode),value:x.liveSeconds}))} format={hours}/><Rank title="Карты · наблюдаемые входы" items={(d.cs2Maps||[]).map(x=>({name:gameLabel(x.map)+' · '+gameLabel(x.mode),value:x.observedEntries}))}/></div>
 <DataTable columns={["Карта", "Режим", "Загружена", "Фаза live", "Входы", "ПК"]}>{(d.cs2Maps||[]).map(x=><tr key={x.map+':'+x.mode}><td>{gameLabel(x.map)}</td><td>{gameLabel(x.mode)}</td><td>{hours(x.loadedSeconds)}</td><td>{hours(x.liveSeconds)}</td><td>{x.observedEntries}</td><td>{x.stations}</td></tr>)}</DataTable>{!d.cs2Maps?.length&&<p>Нет наблюдений GSI. Требуется настройка CS2 на рабочих станциях.</p>}</section></>}
 {section==='Dota 2'&&<> <section className="panel"><h3>Dota 2 · наблюдаемые матчи</h3><p>Уникальные ненулевые идентификаторы матчей из локальной GSI. Время суммируется по ПК, может включать наблюдение; разрывы исключены. Показаны последние 500 матчей. ID может соответствовать публичной записи матча, но данные игроков не собираются.</p><Metrics items={[{label:'Уникальные матчи за период',value:number(d.dotaUniqueMatches)},{label:'Матчей в таблице',value:number(d.dotaMatches?.length)}]}/>
 <Rank title="Матчи · время live на ПК" items={(d.dotaMatches||[]).map(x=>({name:x.matchId,value:x.liveSeconds}))} format={hours}/>
 <DataTable columns={["ID матча", "Первое наблюдение", "Последнее наблюдение", "Наблюдаемое время", "Live", "ПК"]}>{(d.dotaMatches||[]).map(x=><tr key={x.matchId}><td>{x.matchId}</td><td>{date(x.firstSeen)}</td><td>{date(x.lastSeen)}</td><td>{hours(x.observedSeconds)}</td><td>{hours(x.liveSeconds)}</td><td>{x.stations}</td></tr>)}</DataTable>{!d.dotaMatches?.length&&<p>Нет наблюдений Dota 2 GSI.</p>}</section></>}
 </>}</div></GroupedCharts.Provider>;
}
