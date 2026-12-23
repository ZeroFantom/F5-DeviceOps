import {Activity,LayoutGrid,MonitorCheck,MonitorOff,Unplug} from 'lucide-react';

interface StatsProps {
 total:number;full:number;partial:number;offline:number;missing:number;
 fresh:boolean;filter:string;change:(filter:string)=>void;
}
export function SimpleStats({total,full,partial,offline,missing,fresh,filter,change}:StatsProps){
 const metrics=[
  ['all','Все ПК',total,LayoutGrid,'Все станции'],
  ['full','В сети',full,MonitorCheck,'Все компоненты на связи'],
  ['partial','Частично',partial,Activity,'Доступен только Agent или только Service'],
  ['offline','Офлайн',offline,MonitorOff,'Нет связи со станцией'],
  ['disconnected','Отключены устройства',missing,Unplug,'ПК с отключёнными устройствами']
 ] as const;
 return <div className="simple-stats" role="group" aria-label="Состояние парка">
  {metrics.map(([key,label,count,Icon,tip])=><button type="button" className="secondary" key={key} title={tip}
   data-metric={key} data-empty={!count} disabled={!fresh} aria-pressed={key===filter} onClick={()=>change(key===filter?'all':key)}>
    <Icon aria-hidden size={19}/><span>{label}</span><strong>{fresh?count:'—'}</strong>
  </button>)}
 </div>;
}
