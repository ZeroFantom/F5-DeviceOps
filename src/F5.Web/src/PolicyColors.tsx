import {useId} from 'react';
import {Check,Link2,Unlink,Palette} from 'lucide-react';
import {FeatureSwitch} from './WorkspaceUi';

type Unit='pc'|'mouse';
type Color={enabled:boolean;value:string};
export type Lights=Record<Unit,Color>&{linked:boolean};
export const initialLights:Lights={pc:{enabled:false,value:'#B695FF'},mouse:{enabled:false,value:'#4EE2C2'},linked:false};
export const validColor=(value:string)=>/^#[0-9a-f]{6}$/i.test(value);
const swatches=['#FF666E','#FFA553','#FFDC65','#8BE466','#4EE2C2','#56BBFF','#777FFF','#B695FF','#F787CA','#FFFFFF','#000000'];

// Each device has its own gradients so the two previews also work with different colours.
export function Device({unit,color}:{unit:Unit;color:string}){
 const key=useId().replace(/[^a-z0-9]/gi,'');
 const paint=(name:string)=>'url(#'+key+name+')';
 return <svg className="policy-device" viewBox="0 0 124 120" aria-hidden="true">
  <defs>
   <radialGradient id={key+'glow'}><stop stopColor={color} stopOpacity=".33"/><stop offset="1" stopColor={color} stopOpacity="0"/></radialGradient>
   <linearGradient id={key+'side'} x2=".95" y2="1"><stop stopColor="#50576B"/><stop offset=".48" stopColor="#222839"/><stop offset="1" stopColor="#0d111b"/></linearGradient>
   <linearGradient id={key+'cap'} x2=".72" y2="1"><stop stopColor="#8790A8"/><stop offset=".42" stopColor="#3C4355"/><stop offset="1" stopColor="#282C39"/></linearGradient>
   <g id={key+'fan'}>
    <circle r="13" fill={paint('glow')}/><circle r="10.8" fill="#121621" stroke="#42495C"/>
    <circle r="9" stroke={color} strokeWidth="2" fill={paint('glow')}/>
    {Array.from({length:7},(_,i)=><path key={i} transform={'rotate('+i*360/7+')'} d="M0 0Q-7-1-4-7Q.3-7 0 0" fill={color} opacity=".42"/>)}
    <circle r="2.7" fill="#171c2a" stroke={color} strokeWidth=".8"/>
   </g>
  </defs>
  <ellipse cx="62" cy="94" rx="60" ry="25" fill={paint('glow')}/>
  {unit==='pc'?<>
   <path d="M15 22 49 12 108 23 73 35Z" fill={paint('cap')} stroke="#747e94"/>
   <path d="M15 22 73 35V107L15 89Z" fill={paint('side')} stroke="#646c80"/>
   <path d="M73 35 108 23V95L73 107Z" fill="#161925" stroke="#646c80"/>
   <path d="M19 27 68 39V88L19 74Z" fill="#111624" stroke="#596077"/>
   <g transform="matrix(.95 .26 0 1 32 45)">
    <use href={'#'+key+'fan'}/>
    <rect x="14" y="-3" width="17" height="15" rx="2" fill="#343a50" stroke="#717990"/>
    <rect x="17" y="0" width="11" height="9" rx="1" fill="#1e2435"/>
    <path d="M26-10V-6 M31-10V-6 M-10 18H27" stroke={color} strokeWidth="2"/>
    <path d="M-10 22H30V27H-10Z" fill="#464B63"/><path d="M-10 24H23" stroke={color}/>
   </g>
   <path d="M19 27 68 39V88L19 74Z" fill={paint('glow')} opacity=".55"/>
   <path d="M21 84 67 98" stroke={color} strokeWidth="1.7"/>
   <g transform="matrix(.94 -.32 0 1 90 48)"><use href={'#'+key+'fan'}/><use href={'#'+key+'fan'} y="22"/><use href={'#'+key+'fan'} y="44"/></g>
   <path d="M38 21 51 18 83 24 70 28Z" fill="#272f43"/><circle cx="92" cy="26" r="1.6" fill={color}/>
  </>:<g transform="rotate(24 62 61)">
   <ellipse cx="64" cy="66" rx="44" ry="59" fill={paint('glow')}/>
   <path d="M33 59C31 33 37 15 62 15S93 36 92 59C93 78 100 104 66 109Q25 109 33 59Z" fill="#0b1019" stroke="#646D80"/>
   <path d="M35 55C31 28 41 13 62 13C86 13 93 36 90 55Q64 68 35 55" fill={paint('cap')} stroke="#71798D"/>
   <path d="M35 57Q59 67 90 57C91 78 96 102 64 104C31 102 32 85 35 57" fill={paint('side')}/>
   <path d="M62 14V61M36 56Q61 66 90 56" stroke="#0a101b" strokeWidth="2" fill="none"/>
   <rect x="57" y="24" width="10" height="22" rx="5" fill="#0b101a"/>
   <rect x="60" y="26" width="4" height="17" rx="2" fill={color}/>
   <path d="M35 73Q30 105 64 105Q94 103 91 73" fill="none" stroke={color} strokeWidth="2.3"/>
   <path d="M56 77 63 71 70 77 63 84Z" stroke={color} strokeWidth="2" fill="none"/>
   <circle cx="63" cy="80" r="22" fill={paint('glow')}/>
   <path d="M38 42V32Q39 23 49 19" fill="none" stroke="#b3bbd1" strokeOpacity=".6"/>
  </g>}
 </svg>;
}

export function PolicyColors({lights,change}:{lights:Lights;change:(next:Lights)=>void}){
 function update(unit:Unit,next:Color){
  change(lights.linked?{pc:next,mouse:next,linked:true}:{...lights,[unit]:next});
 }
 function link(){
  const source=lights.pc.enabled?lights.pc:lights.mouse.enabled?lights.mouse:lights.pc;
  change(lights.linked?{...lights,linked:false}:{pc:{...source,enabled:true},mouse:{...source,enabled:true},linked:true});
 }
 return <section className="policy-block">
  <div className="policy-title"><h3><Palette size={18}/>Подсветка</h3>
   <button type="button" className="secondary policy-link" onClick={link} aria-pressed={lights.linked}>
    {lights.linked?<Link2 size={15}/>:<Unlink size={15}/>}Один цвет
   </button>
  </div>
  <small>Выберите плату, мышь или обе. Для платы откроется MSI Center. Память останется без изменений.</small>
  <div className="policy-lights">{(['pc','mouse'] as const).map(unit=>{
   const label=unit==='pc'?'Плата':'Мышь',name=unit==='pc'?'платы':'мыши',item=lights[unit];
   const valid=validColor(item.value),color=valid?item.value:initialLights[unit].value;
   function input(value:string){update(unit,{enabled:true,value:(value.startsWith('#')?'':'#')+value.toUpperCase()});}
   return <div key={unit} className="policy-light" data-on={item.enabled}>
    <Device unit={unit} color={color}/>
    <div className="policy-shade">
     <div className="policy-title"><strong>{label}</strong>
      <FeatureSwitch label={'Изменить цвет '+name} checked={item.enabled} onChange={enabled=>update(unit,{...item,enabled})}/>
     </div>
     <div className="policy-hex">
      <input type="color" aria-label={'Цвет '+name} value={color} onChange={e=>input(e.target.value)}/>
      <input aria-label={'HEX · '+label} value={item.value} maxLength={7} spellCheck={false} aria-invalid={!valid&&item.enabled} onChange={e=>input(e.target.value.trim())}/>
     </div>
     {item.enabled&&!valid&&<small role="alert">Формат #RRGGBB</small>}
    </div>
    <div className="policy-palette">{swatches.map(s=><button type="button" key={s} aria-label={label+' · '+s}
       aria-pressed={item.enabled&&s===item.value} onClick={()=>input(s)} title={s}>
     <svg viewBox="0 0 24 24" aria-hidden><circle cx="12" cy="12" r="10" fill={s} stroke="#ffffff30"/></svg>
     {s===item.value&&item.enabled&&<Check size={14} color={s==='#000000'?'white':'#141625'} strokeWidth={3}/>}
    </button>)}</div>
   </div>;
  })}</div>
 </section>;
}
