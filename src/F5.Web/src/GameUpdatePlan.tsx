import {useState} from 'react';
import {writeAdmin} from './api';
import {useMutation,Feedback} from './AdminUi';
import {date,bytes,number} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';

interface PlanRow {id:string;name:string;club:string;state:string;reasons:string[];wave:number|null;productId?:string|null;buildVersion?:string|null;buildComparison?:string;installDrive?:string|null;freeBytes?:number|null;storageState?:string}
interface Plan {at:string;game:string;waveCapacity:number;budgetMbps:number;perStationMbps:number;eligible:number;blocked:number;stations:PlanRow[];executionSupported:boolean;referenceStationId?:string|null;referenceBuild?:string|null;minFreeGiB?:number|null;availableBudgetMbps?:number|null;networkLoad?:{stationCount:number;freshCount:number;observedDownloadMbps?:number|null;observedUploadMbps?:number|null}|null}
const reasons:Record<string,string>={'offline':'Agent или Service не в сети','active-job':'Активное задание','review-pending':'Не подтверждён прошлый итог','release-applying':'Применяется релиз F5','disk-mode':'Не подтверждён обычный диск','maintenance-window':'Нет действующего окна обслуживания','game-observed':'Обнаружена запущенная игра','activity-unknown':'Нет свежей телеметрии игр','inventory-unknown':'Нет свежей инвентаризации','manifest-unconfirmed':'Манифест нужной игры не подтверждён','reference-unknown':'Эталонная сборка не определена','build-unknown':'Локальная сборка не определена','identity-mismatch':'Разные идентификаторы продукта','matches-reference':'Уже соответствует выбранному эталону','storage-unknown':'Нет однозначного свежего измерения диска игры','storage-insufficient':'Недостаточно места по заданному порогу','network-unknown':'Неполная телеметрия сети клуба','network-budget':'Недостаточный расчётный бюджет'};
export function GameUpdatePlan({stations,...props}:PageProps&{stations:Station[]}){
 const m=useMutation(props),[game,setGame]=useState('pubg'),[reference,setReference]=useState(''),[parallel,setParallel]=useState('2'),[budget,setBudget]=useState('200'),[perStation,setPerStation]=useState('100'),[minFree,setMinFree]=useState(''),[observed,setObserved]=useState(false),[result,setResult]=useState<{key:string;plan:Plan}|null>(null);
 const ids=stations.map(s=>s.id).sort(),referenceStationId=ids.includes(reference)?reference:null,key=JSON.stringify([ids,game,parallel,budget,perStation,referenceStationId,minFree,observed]),plan=result?.key===key?result.plan:null;
 const maxParallel=Number(parallel),budgetMbps=Number(budget),perStationMbps=Number(perStation);
 const valid=ids.length>=1&&ids.length<=100&&new Set(stations.map(s=>s.club)).size===1&&Number.isInteger(maxParallel)&&maxParallel>=1&&maxParallel<=10&&Number.isInteger(budgetMbps)&&budgetMbps>=1&&budgetMbps<=10000&&Number.isInteger(perStationMbps)&&perStationMbps>=1&&perStationMbps<=budgetMbps&&(!minFree||Number.isInteger(Number(minFree))&&Number(minFree)>=1&&Number(minFree)<=4096);
 async function calculate(){if(!valid||m.busy)return;setResult(null);await m.run(async()=>{
  const plan=await writeAdmin<Plan>('/game-updates/plan',props.session,{game,agentIds:ids,maxParallel,budgetMbps,perStationMbps,...(referenceStationId?{referenceStationId}:{}),...(minFree?{minFreeGiB:Number(minFree)}:{}),...(observed?{useObservedLoad:true}:{})});
  setResult({key,plan});m.setNotice('Предварительный план рассчитан. Никаких заданий не создано.');
 });}
 return <section className="panel settings-stack"><h3>Планирование обновлений игр</h3><p>Предварительное распределение выбранных ПК по волнам. Бюджет — расчётное допущение, а не измерение свободного канала или установленный лимит.</p>
 <p>Выбрано станций: {ids.length}. {stations.length>0&&stations.map(s=>s.name).join(' · ')}</p>
 <div className="toolbar"><label>Игра<select value={game} onChange={e=>setGame(e.target.value)}><option value="pubg">PUBG · Steam</option><option value="phasmophobia">Phasmophobia · Steam</option><option value="fortnite">Fortnite · Epic Games</option></select></label>
 <label>Эталонная станция<select value={referenceStationId||""} onChange={e=>setReference(e.target.value)}><option value="">Не сравнивать</option>{stations.map(s=><option key={s.id} value={s.id}>{s.name}</option>)}</select></label>
 <label>Одновременно, ПК<input type="number" min={1} max={10} value={parallel} onChange={e=>setParallel(e.target.value)}/></label>
 <label>Бюджет, Мбит/с<input type="number" min={1} max={10000} value={budget} onChange={e=>setBudget(e.target.value)}/></label>
 <label>На ПК, Мбит/с<input type="number" min={1} max={10000} value={perStation} onChange={e=>setPerStation(e.target.value)}/></label>
 <label>Минимум свободного места, ГиБ<input type="number" min={1} max={4096} placeholder="Не задан" value={minFree} onChange={e=>setMinFree(e.target.value)}/></label>
 <label><input type="checkbox" checked={observed} onChange={e=>setObserved(e.target.checked)}/> Вычесть измеренный входящий трафик клуба</label>
 <button type="button" disabled={!valid||m.busy} onClick={()=>void calculate()}>Рассчитать план обновлений</button></div>
 <Feedback error={m.error} notice={m.notice}/>{plan&&<><p>Снимок: {date(plan.at)} · кандидатов {plan.eligible} · исключено {plan.blocked} · до {plan.waveCapacity} ПК в волне.</p>
 {plan.networkLoad&&<p>Телеметрия сети: {plan.networkLoad.freshCount} из {plan.networkLoad.stationCount} ПК · входящий {number(plan.networkLoad.observedDownloadMbps," Мбит/с")} · исходящий {number(plan.networkLoad.observedUploadMbps," Мбит/с")} · расчётный остаток {number(plan.availableBudgetMbps," Мбит/с")}. Включает LAN; не измерение свободного WAN.</p>}
 <div className="table-scroll"><table><thead><tr><th>ПК</th><th>Сборка</th><th>Сравнение</th><th>Диск / свободно</th><th>Волна</th><th>Предварительное состояние</th></tr></thead><tbody>{plan.stations.map(s=><tr key={s.id}><td>{s.name}</td><td>{s.buildVersion||'Не определена'}</td><td>{s.buildComparison==='matches-reference'?'Совпадает':s.buildComparison==='differs-reference'?'Отличается':s.buildComparison==='identity-mismatch'?'Другой продукт':'Не определено'}</td><td>{s.installDrive||'—'} · {bytes(s.freeBytes)}</td><td>{s.wave??'—'}</td><td>{s.state==='candidate'?'Кандидат; свободную станцию подтверждает сотрудник':s.reasons.map(x=>reasons[x]||x).join(' · ')}</td></tr>)}</tbody></table></div>
 <p>Эталон: {plan.referenceBuild||'не определён'}. Отличие сборок не доказывает наличие новой версии; эталон может быть старее.</p><p>Порог диска задаётся сотрудником, а не размером патча. План не резервирует канал и не запускает обновление. Перед каждой волной нужна повторная проверка станций, версии игры, места на диске и фактической занятости. Автоматический запуск недоступен.</p></>}
 </section>;
}
