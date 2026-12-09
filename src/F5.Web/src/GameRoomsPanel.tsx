import {useState} from 'react';
import {writeAdmin} from './api';
import {useResource,date} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {useMutation,Feedback,StationPicker} from './AdminUi';
type Game='cs2'|'minecraft'|'dota2';
type Cs={mode:string;maps:string[];rounds:number;money:number;armor:number;bots:number;restart:boolean;rotate:boolean};
type Mc={world:string;mode:string;worldType:string;difficulty:string;cheats:boolean};
type Dota={lobby:string;mode:string;fillBots:boolean;botDifficulty:string};
type Preset={cs2?:Cs;minecraft?:Mc;dota?:Dota};
interface Plan{id:string;hostId:string;game:Game;name:string;port:number;durationMinutes:number;targetIds:string[];expires:string;preset:Preset}
interface Room{hostId:string;hostName:string;game:Game;name:string;expires:string;members?:{station:string;state:string}[]}
interface Control{stations:Station[];rooms:Room[];preparations:{plan:Plan;state:string;invited:number}[]}
const games:Record<Game,string>={cs2:'Counter-Strike 2',minecraft:'Minecraft Java',dota2:'Dota 2'};
const modes:Record<string,string>={pending:'Ожидает хост',published:'Опубликована',closed:'Закрыта',cancelled:'Отменено',expired:'Истекло'};
const maps=['de_mirage','de_dust2','de_inferno','de_nuke','de_ancient','de_anubis','de_overpass','de_vertigo'];
const csDefault:Cs={mode:'competitive',maps:['de_mirage','de_dust2'],rounds:24,money:800,armor:0,bots:0,restart:true,rotate:true};
const mcDefault:Mc={world:'Мой мир',mode:'survival',worldType:'normal',difficulty:'normal',cheats:false};
const dotaDefault:Dota={lobby:'Матч F5',mode:'all_pick',fillBots:false,botDifficulty:'medium'};
function Choice({label,value,options,change}:{label:string;value:string;options:string[];change:(v:string)=>void}){return <label>{label}<select value={value} onChange={e=>change(e.target.value)}>{options.map(x=><option key={x}>{x}</option>)}</select></label>;}
function Num({label,value,min,max,change}:{label:string;value:number;min:number;max:number;change:(v:number)=>void}){return <label>{label}<input type="number" required min={min} max={max} value={value} onChange={e=>change(Number(e.target.value))}/></label>;}
function Flag({label,value,change}:{label:string;value:boolean;change:(v:boolean)=>void}){return <label className="check-label"><input type="checkbox" checked={value} onChange={e=>change(e.target.checked)}/>{label}</label>;}
export function GameRoomsPanel(props:PageProps){
 const control=useResource<Control>('/game-rooms/control',props,5000),m=useMutation(props);
 const [game,setGame]=useState<Game>('cs2'),[host,setHost]=useState(''),[name,setName]=useState('Матч F5'),[port,setPort]=useState(27015),[duration,setDuration]=useState(60),[targets,setTargets]=useState<string[]>([]),[cs,setCs]=useState(csDefault),[mc,setMc]=useState(mcDefault),[dota,setDota]=useState(dotaDefault);
 const [inviteHost,setInviteHost]=useState(''),[inviteIds,setInviteIds]=useState<string[]>([]);
 const data=control.data,stations=data?.stations||[],rooms=data?.rooms||[],plans=data?.preparations||[],selected=stations.find(s=>s.id===host);
 const eligible=stations.filter(s=>s.id!==host&&s.club===selected?.club),busy=m.busy||!!control.error||!data;
 const changeGame=(g:Game)=>{setGame(g);setPort(g==='minecraft'?25565:27015);};
 async function prepare(){
  if(!selected||!targets.every(id=>eligible.some(s=>s.id===id))||!name.trim()||game==='cs2'&&!cs.maps.length)return;
  if(!window.confirm('Подготовить комнату на '+selected.name+' и пригласить '+targets.length+' ПК после подтверждения хоста?'))return;
  const preset:Preset=game==='cs2'?{cs2:cs}:game==='minecraft'?{minecraft:mc}:{dota};
  await m.run(async()=>{await writeAdmin('/game-rooms/prepare',props.session,{hostId:host,game,name:name.trim(),port,durationMinutes:duration,preset,targetIds:targets,confirmed:true});setTargets([]);control.refresh();m.setNotice('Задание отправлено. Ожидается готовность хоста.');});
 }
 async function action(hostId:string,action:string,planId?:string){
  if(!window.confirm(action==='close'?'Закрыть комнату в каталоге F5? Игра останется запущенной.':'Отменить подготовку?'))return;
  await m.run(async()=>{await writeAdmin('/game-rooms/control-action',props.session,{hostId,action,planId,confirmed:true});control.refresh();});
 }
 async function invite(){
  if(!inviteHost||!inviteIds.length||!window.confirm('Отправить приглашения выбранным ПК?'))return;
  await m.run(async()=>{await writeAdmin('/game-rooms/invite',props.session,{hostId:inviteHost,targetIds:inviteIds,confirmed:true});setInviteIds([]);control.refresh();m.setNotice('Приглашения отправлены.');});
 }
 return <div className="settings-stack"><section className="fleet-hero"><div><span className="eyebrow">F5 / LAN PLAY</span><h2>Игровые комнаты</h2><p>{rooms.length} комнат · {stations.length} доступных ПК</p></div><button className="secondary" disabled={m.busy} onClick={control.refresh}>Обновить</button></section>
 <Feedback error={control.error||m.error} notice={m.notice}/>
 <form className="panel settings-form" onSubmit={e=>{e.preventDefault();void prepare();}}><h2>Создать комнату на ПК</h2><p>Хост получит готовые настройки. После подтверждения запуска остальные ПК получат приглашения автоматически.</p>
 <div className="room-game-cards">{(Object.keys(games) as Game[]).map(g=><button type="button" className="studio-template" aria-pressed={game===g} key={g} onClick={()=>changeGame(g)}><strong>{games[g]}</strong><small>{g==='cs2'?'Карты, раунды, деньги и боты':g==='minecraft'?'Мир, режим и сложность':'Лобби, режим и боты'}</small></button>)}</div>
 <label>Хост<select aria-label="Хост комнаты" required value={host} onChange={e=>{setHost(e.target.value);setTargets([]);}}><option value="">Выберите компьютер</option>{stations.map(s=><option key={s.id} value={s.id} disabled={rooms.some(r=>r.hostId===s.id)||plans.some(p=>p.plan.hostId===s.id&&p.state==='pending')}>{s.name}</option>)}</select></label>
 <div className="form-grid"><label>Название комнаты<input required maxLength={48} value={name} onChange={e=>setName(e.target.value)}/></label><Num label="Порт" value={port} min={game==='minecraft'?1024:27015} max={game==='minecraft'?65535:27050} change={setPort}/><Choice label="Срок, минут" value={String(duration)} options={['15','30','60','120']} change={v=>setDuration(Number(v))}/></div>
 {game==='cs2'?<section className="settings-card"><h3>Настройки CS2</h3><div className="toolbar"><button type="button" className="secondary" onClick={()=>setCs(csDefault)}>Обычный матч</button><button type="button" className="secondary" onClick={()=>setCs({...csDefault,mode:'wingman',maps:['de_inferno'],rounds:16,rotate:false})}>2 × 2</button><button type="button" className="secondary" onClick={()=>setCs({...csDefault,mode:'casual',rounds:16,armor:2})}>С друзьями</button></div><Choice label="Режим" value={cs.mode} options={['competitive','casual','deathmatch','wingman']} change={v=>setCs({...cs,mode:v})}/><div className="station-options">{maps.map(map=><Flag key={map} label={map} value={cs.maps.includes(map)} change={v=>setCs({...cs,maps:v?[...cs.maps,map]:cs.maps.filter(x=>x!==map)})}/>)}</div><div className="form-grid"><Num label="Раунды" value={cs.rounds} min={2} max={60} change={v=>setCs({...cs,rounds:v})}/><Num label="Стартовые деньги" value={cs.money} min={0} max={16000} change={v=>setCs({...cs,money:v})}/><Num label="Броня (0–2)" value={cs.armor} min={0} max={2} change={v=>setCs({...cs,armor:v})}/><Num label="Боты" value={cs.bots} min={0} max={10} change={v=>setCs({...cs,bots:v})}/></div><Flag label="Перезапуск после настройки" value={cs.restart} change={v=>setCs({...cs,restart:v})}/><Flag label="Чередование карт вручную" value={cs.rotate} change={v=>setCs({...cs,rotate:v})}/></section>:game==='minecraft'?<section className="settings-card"><h3>Настройки Minecraft</h3><label>Мир<input required maxLength={48} value={mc.world} onChange={e=>setMc({...mc,world:e.target.value})}/></label><Choice label="Режим" value={mc.mode} options={['survival','creative','adventure']} change={v=>setMc({...mc,mode:v})}/><Choice label="Генерация" value={mc.worldType} options={['normal','flat','large_biomes','amplified']} change={v=>setMc({...mc,worldType:v})}/><Choice label="Сложность" value={mc.difficulty} options={['peaceful','easy','normal','hard']} change={v=>setMc({...mc,difficulty:v})}/><Flag label="Разрешить команды" value={mc.cheats} change={v=>setMc({...mc,cheats:v})}/><p>Хост укажет фактический LAN-порт после запуска мира.</p></section>:<section className="settings-card"><h3>Настройки Dota 2</h3><label>Лобби<input required maxLength={48} value={dota.lobby} onChange={e=>setDota({...dota,lobby:e.target.value})}/></label><Choice label="Режим" value={dota.mode} options={['all_pick','captains_mode','turbo','random_draft']} change={v=>setDota({...dota,mode:v})}/><Flag label="Заполнить свободные места ботами" value={dota.fillBots} change={v=>setDota({...dota,fillBots:v})}/><Choice label="Сложность ботов" value={dota.botDifficulty} options={['passive','easy','medium','hard','unfair']} change={v=>setDota({...dota,botDifficulty:v})}/></section>}
 <h3>Участники</h3><StationPicker stations={eligible} selected={targets} onChange={setTargets} max={20} disabled={busy||!selected}/><button disabled={busy||!selected||game==='cs2'&&!cs.maps.length}>Отправить задание хосту</button></form>
 <section className="panel"><h2>Подготовка комнат</h2>{plans.length===0?<p>Нет заданий.</p>:plans.map(p=><article className="settings-card" key={p.plan.id}><h3>{p.plan.name} · {games[p.plan.game]}</h3><p>{stations.find(s=>s.id===p.plan.hostId)?.name||p.plan.hostId} · {modes[p.state]||p.state}</p><p>Приглашения: {p.invited} / {p.plan.targetIds.length} · подготовка до {date(p.plan.expires)}</p>{p.state==='pending'&&<button className="secondary" disabled={busy} onClick={()=>void action(p.plan.hostId,'cancel',p.plan.id)}>Отменить подготовку</button>}</article>)}</section>
 <section className="panel"><h2>Открытые комнаты</h2>{rooms.length===0?<p>Нет опубликованных комнат.</p>:rooms.map(r=><article className="settings-card" key={r.hostId}><h3>{r.name} · {games[r.game]}</h3><p>{r.hostName} · до {date(r.expires)}</p>{r.members?.map((v,i)=><p key={i}>{v.station} · {v.state==='reported'?'Подтвердил вход':'Адрес получен'}</p>)}<div className="toolbar"><button disabled={busy} onClick={()=>{setInviteHost(r.hostId);setInviteIds([]);}}>Добавить участников</button><button className="secondary" disabled={busy} onClick={()=>void action(r.hostId,'close')}>Закрыть в каталоге</button></div>{inviteHost===r.hostId&&<><StationPicker stations={stations.filter(s=>s.id!==r.hostId&&s.club===stations.find(x=>x.id===r.hostId)?.club)} selected={inviteIds} onChange={setInviteIds} max={20} disabled={busy}/><button disabled={busy||!inviteIds.length} onClick={()=>void invite()}>Отправить приглашения</button></>}</article>)}</section>
 </div>;
}
