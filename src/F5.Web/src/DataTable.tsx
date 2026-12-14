import {Children,cloneElement,isValidElement,useState,type ReactNode} from 'react';
import {LayoutGrid,List} from 'lucide-react';
import {StationModel} from './StationModel';

export function useListView(key:string){
 const [cards,setCards]=useState(()=>{
  try{return localStorage.getItem(key)==='cards';}catch{return false;}
 });
 function change(next:boolean){
  setCards(next);
  try{localStorage.setItem(key,next?'cards':'list');}catch{/* Storage is optional. */}
 }
 return [cards,change] as const;
}

export function ViewSwitch({cards,change,label}:{cards:boolean;change:(cards:boolean)=>void;label:string}){
 return <div className="view-switch" role="group" aria-label={label}>
  <button type="button" className="secondary" aria-pressed={!cards} onClick={()=>change(false)}><List size={16}/>Список</button>
  <button type="button" className="secondary" aria-pressed={cards} onClick={()=>change(true)}><LayoutGrid size={15}/>Карточки</button>
 </div>;
}

// Both layouts retain the same cells, event handlers, row keys and selection state.
export function DataTable({columns,children}:{columns:string[];children:ReactNode}){
 const [cards,change]=useListView('f5.table.'+columns.join('|'));
 const count=Children.count(children);
 const station=['ПК','Станция','ПК / снимок'].includes(columns[0]);
 return <div className="records">
  {count>0&&<div className="records-head"><span>Записей · {count}</span>
   <ViewSwitch cards={cards} change={change} label={'Вид таблицы · '+columns.slice(0,2).join(' / ')}/>
  </div>}
  <div className={'table-scroll record-table'+(cards?' record-grid':'')}>
   <table><thead><tr>{columns.map((label,i)=><th key={i} scope="col">{label}</th>)}</tr></thead>
    <tbody>{!cards?children:Children.map(children,row=>{
     if(!isValidElement<{children:ReactNode}>(row))return row;
     return cloneElement(row,{},Children.map(row.props.children,(cell,i)=>{
      if(!isValidElement<{children:ReactNode}>(cell))return cell;
      return cloneElement(cell,{},<>
       {i===0&&station?<StationModel/>:<span className="record-label" aria-hidden="true">{columns[i]}</span>}
       <div className="record-value">{cell.props.children}</div>
      </>);
     }));
    })}</tbody>
   </table>
  </div>
 </div>;
}
