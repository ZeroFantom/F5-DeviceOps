import {useEffect,useState} from 'react';
type Entry=readonly [string,string];
const categories=[
 ['all','Все команды','M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z'],
 ['basic','Основное','M4 4h16v12H4z M8 20h8 M12 16v4'],
 ['health','Диагностика','M3 12h4l3-7 4 14 3-7h4'],
 ['windows','Windows','M3 5l8-2v8H3z M13 3l8-2v10h-8z M3 13h8v8l-8-2z M13 13h8v10l-8-2z'],
 ['network','Сеть и игры','M3 9a14 14 0 0 1 18 0 M6 13a9 9 0 0 1 12 0 M9 17a4 4 0 0 1 6 0 M12 21h.01'],
 ['software','Обновления','M12 3v12 M7 10l5 5 5-5 M4 17v4h16v-4'],
 ['browser','Браузер','M3 4h18v16H3z M3 8h18 M6 6h.01 M9 6h.01'],
 ['rgb','Подсветка','M12 2v3 M12 19v3 M2 12h3 M19 12h3 M5 5l2 2 M17 17l2 2 M5 19l2-2 M17 7l2-2 M12 8a4 4 0 1 0 0 8 4 4 0 0 0 0-8'],
 ['power','Питание','M12 2v10 M6 5a9 9 0 1 0 12 0']
] as const;
type Category=typeof categories[number][0];
function category(key:string):Category {
 if(key.startsWith('rgb-'))return 'rgb';
 if(key.startsWith('restart-'))return 'power';
 if(key.startsWith('update-'))return 'software';
 if(key.startsWith('browser-')||key==='fix-browser-privacy')return 'browser';
 if(key.includes('apex')||key.includes('network'))return 'network';
 if(key.startsWith('fix-windows-')&&key!=='fix-windows-diagnose')return 'windows';
 if(key.startsWith('fix-')||key==='preparation-recheck')return 'health';
 return 'basic';
}
function description(key:string){
 if(key.startsWith('rgb-'))return 'Выбрать цвет и применить к выбранным ПК';
 if(key==='restart-firmware')return 'Нужен физический доступ для выхода из UEFI';
 if(key==='restart-pc')return 'Только свободные ПК';
 if(key.includes('repair')||key.includes('restore'))return 'Восстановление системы · окно обслуживания';
 if(key.startsWith('fix-windows-')&&key!=='fix-windows-diagnose')return 'Один ПК · обслуживание Windows';
 if(key.startsWith('update-')&&!key.endsWith('check')&&!key.endsWith('scan'))return 'Установка обновления';
 if(key.startsWith('fix-apex-')&&!key.endsWith('diagnose'))return 'Изменение сетевого профиля';
 if(key.includes('diagnose')||key.includes('health')||key.includes('check')||key.includes('scan'))return 'Проверка состояния';
 if(key==='preparation-recheck')return 'Только чтение · SSH, BIOS и Wake-on-LAN одной станции';
 if(key==='device-test-local')return 'Один свободный ПК · требуется PIN в Agent';
 if(key==='fix-network-stage-zapret')return 'Проверка пакета без применения профиля';
 if(key==='inventory')return 'Обновить информацию об оборудовании';
 if(key==='device-test')return 'Проверить подключённые устройства';
 if(key==='agent-fullscreen')return 'Показать локальный интерфейс F5';
 if(key.startsWith('browser-')||key==='fix-browser-privacy')return 'Управление режимом и приватностью';
 return 'Выполняется на выбранных станциях';
}
function Glyph({path}:{path:string}){return <svg aria-hidden="true" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round"><path d={path}/></svg>;}
export function CommandPicker({entries,value,onChange,disabled=false}:{entries:readonly Entry[];value:string;onChange:(key:string)=>void;disabled?:boolean}){
 const [group,setGroup]=useState<Category>(()=>category(value)),[query,setQuery]=useState('');
 useEffect(()=>{setGroup(old=>old==='all'||old===category(value)?old:category(value));},[value]);
 const q=query.trim().toLowerCase();
 const terms=q.split(/\s+/);
 const found=entries.filter(([label,key])=>(q||group==='all'||category(key)===group)&&(!q||terms.every(term=>(label+' '+key+' '+description(key)).toLowerCase().includes(term))));
 const [expanded,setExpanded]=useState(false);
 const shown=expanded||q?found:found.slice(0,6);
 const current=entries.find(x=>x[1]===value);
 return <div className="command-picker">
  <div className="command-picker-header"><div><span className="eyebrow">КАТАЛОГ ДЕЙСТВИЙ</span><h3>Что выполнить?</h3></div><input aria-label="Поиск команды" type="search" placeholder="Найти действие…" disabled={disabled} onKeyDown={e=>{
    if(e.key==='Escape')setQuery('');
    if(e.key==='Enter'&&!e.nativeEvent.isComposing){e.preventDefault();if(found.length===1){onChange(found[0][1]);setQuery('');}}
   }} value={query} onChange={e=>setQuery(e.target.value)}/></div>
  <div className="command-categories" role="group" aria-label="Категории команд">{categories.map(([id,label,path])=><button type="button" className="command-category" key={id} aria-pressed={!q&&group===id} disabled={disabled} onClick={()=>{setGroup(id);setExpanded(false);setQuery('');}}><Glyph path={path}/><span>{label}</span></button>)}</div>
  {q&&<small>Найдено: {found.length}</small>}
  <div className="command-grid" role="group" aria-label="Выбор команды">{shown.map(([label,key])=><button type="button" key={key} className="command-card" aria-label={label} aria-pressed={key===value} disabled={disabled} onClick={()=>onChange(key)}><span className="command-glyph"><Glyph path={categories.find(x=>x[0]===category(key))![2]}/></span><span className="command-text"><strong>{label}</strong>{key===value&&<small className="command-description">{description(key)}</small>}</span><span className="command-check" aria-hidden="true">{value===key?'✓':''}</span></button>)}</div>
  {!q&&found.length>6&&<button type="button" className="secondary" onClick={()=>setExpanded(v=>!v)}>{expanded?'Свернуть':'Все действия · '+found.length}</button>}
  {!found.length&&<p>Ничего не найдено. Попробуйте другое название команды.</p>}
  <div className="command-selection"><small>Выбранное действие</small><strong>{current?.[0]||'Выберите команду'}</strong></div>
 </div>;
}
const presets=['#FFFFFF','#FF405F','#FF8A35','#F9DF48','#45E8A2','#38D6FF','#587CFF','#AC9BFF','#E45DFF','#FF91C4','#000000'];
export function CommandColorPicker({value,onChange,disabled=false,label='Цвет подсветки'}:{value:string;onChange:(color:string)=>void;disabled?:boolean;label?:string}){
 const [hex,setHex]=useState(value.toUpperCase());useEffect(()=>setHex(value.toUpperCase()),[value]);
 const valid=/^#[0-9A-Fa-f]{6}$/.test(hex);
 function select(next:string){setHex(next.toUpperCase());onChange(next.toLowerCase());}
 return <div className="rgb-picker" role="group" aria-label={label}>
  <div className="rgb-main"><label className="rgb-native"><span>{label}</span><input type="color" aria-label={label} value={value} disabled={disabled} onChange={e=>select(e.target.value)}/></label>
  <label className="rgb-hex"><span>HEX</span><input aria-label="HEX цвета" spellCheck={false} autoComplete="off" maxLength={7} value={hex} disabled={disabled} aria-invalid={!valid} onChange={e=>{const v=e.target.value.toUpperCase();setHex(v);if(/^#[0-9A-F]{6}$/.test(v))onChange(v.toLowerCase());}} onBlur={()=>{if(!valid)setHex(value.toUpperCase());}}/></label>
  <div className="rgb-preview"><svg aria-label={'Предпросмотр '+value.toUpperCase()} role="img" viewBox="0 0 70 40" width="70" height="40"><rect x="1" y="1" width="68" height="38" rx="10" fill={value} stroke="currentColor" strokeOpacity=".2"/></svg><small>Предпросмотр</small></div></div>
  <div className="rgb-presets" role="group" aria-label="Готовые цвета">{presets.map(c=><button type="button" className="rgb-swatch" key={c} aria-label={'Цвет '+c} aria-pressed={value.toUpperCase()===c} disabled={disabled} onClick={()=>select(c)}><svg width="26" height="26" viewBox="0 0 26 26" aria-hidden="true"><rect x="1" y="1" width="24" height="24" rx="7" fill={c} stroke="currentColor" strokeOpacity=".23"/></svg></button>)}</div>
 </div>;
}
