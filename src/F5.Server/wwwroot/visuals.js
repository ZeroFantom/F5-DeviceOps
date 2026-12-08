'use strict';
// Browser-only presentation: never modifies API payloads or selection.
// Geometry follows MysticEgo's monotone Hermite approach, with gaps kept separate.
(function(global){
 const ns='http://www.w3.org/2000/svg',states=new Map();
 const make=(tag,text,cls)=>{const n=document.createElement(tag);if(text!=null)n.textContent=text;if(cls)n.className=cls;return n};
 const svg=(tag,attrs,text)=>{const n=document.createElementNS(ns,tag);for(const [k,v] of Object.entries(attrs||{}))n.setAttribute(k,String(v));if(text!=null)n.textContent=text;return n};
 function smoothPath(points){
  if(!points.length)return '';
  const d=points.slice(1).map((p,i)=>(p.y-points[i].y)/Math.max(Number.EPSILON,p.x-points[i].x));
  const m=points.map((_,i)=>{if(!i||i===points.length-1)return 0;const a=d[i-1],b=d[i];return a*b<=0?0:Math.sign(a)*Math.min(2*Math.abs(a*b)/(Math.abs(a)+Math.abs(b)),3*Math.abs(a),3*Math.abs(b));});
  let path='M '+points[0].x+' '+points[0].y;
  for(let i=1;i<points.length;i++){const a=points[i-1],b=points[i],dx=(b.x-a.x)/3,lo=Math.min(a.y,b.y),hi=Math.max(a.y,b.y),clamp=v=>Math.max(lo,Math.min(hi,v));path+=' C '+[a.x+dx,clamp(a.y+dx*m[i-1]),b.x-dx,clamp(b.y-dx*m[i]),b.x,b.y].join(' ');}
  return path;
 }
 function segments(history,key,start,end,gap=180000){
  const unique=new Map();for(const p of history||[]){const t=Date.parse(p.at);if(Number.isFinite(t)&&t>=start&&t<=end)unique.set(t,p[key]);}
  const out=[];let last=null,current=null;
  for(const [t,value] of [...unique].sort((a,b)=>a[0]-b[0])){if(typeof value!=='number'||!Number.isFinite(value)||value<0){last=null;continue;}if(last===null||t-last>gap){current=[];out.push(current);}current.push({t,value});last=t;}
  return out;
 }
 function paginate(id,{size=25,cards=false}={}){
  const root=document.getElementById(id);if(!root||states.has(id))return;
  const table=root.tagName==='TBODY'?root.closest('table'):null,anchor=table?(table.closest('.tablewrap')||table):root;
  const bar=make('div',null,'list-tools'),info=make('span','','list-count'),sizeSelect=make('select'),prev=make('button','Назад','secondary'),next=make('button','Далее','secondary'),pageText=make('span','1 / 1','list-page');
  const state={root,page:0,size,bar,refresh:null};states.set(id,state);
  info.setAttribute('aria-live','polite');sizeSelect.setAttribute('aria-label','Строк на странице: '+id);
  for(const n of [10,25,50,100]){const opt=make('option',n+' / стр.');opt.value=String(n);sizeSelect.append(opt);}sizeSelect.value=String(size);
  prev.type=next.type='button';bar.append(info,sizeSelect,prev,pageText,next);anchor.after(bar);
  if(cards&&table){
   const tools=make('div',null,'list-view-tools'),label=make('span','Вид списка','list-count'),list=make('button','Таблица','secondary'),grid=make('button','Карточки','secondary');
   list.type=grid.type='button';tools.append(label,list,grid);anchor.before(tools);
   const setView=card=>{table.classList.toggle('table-card-view',card);list.setAttribute('aria-pressed',String(!card));grid.setAttribute('aria-pressed',String(card));};
   list.onclick=()=>setView(false);grid.onclick=()=>setView(true);setView(false);
  }
  const headers=table?[...table.querySelectorAll('thead th')].map(h=>h.textContent.trim()):[];
  let queued=false;
  state.refresh=()=>{
   const all=[...root.children],items=all.filter(n=>!n.hidden&&!(n.tagName==='P'&&!n.classList.contains('item'))&&!(n.tagName==='TR'&&n.querySelector('td[colspan]')));
   const count=items.length,pages=Math.max(1,Math.ceil(count/state.size));state.page=Math.max(0,Math.min(state.page,pages-1));
   const first=state.page*state.size,last=Math.min(count,first+state.size),shown=new Set(items.slice(first,last)),eligibleItems=new Set(items);
   for(const node of all){const eligible=eligibleItems.has(node);node.classList.toggle('page-off',eligible&&!shown.has(node));if(table&&eligible)for(const [i,cell] of [...node.cells].entries())cell.dataset.label=headers[i]||'Действие';}
   info.textContent=count?(first+1)+'–'+last+' из '+count:'0 записей';pageText.textContent=(state.page+1)+' / '+pages;prev.disabled=state.page===0;next.disabled=state.page>=pages-1;bar.hidden=count===0;
  };
  function schedule(){if(queued)return;queued=true;queueMicrotask(()=>{queued=false;state.refresh();});}
  sizeSelect.onchange=()=>{state.size=Number(sizeSelect.value);state.page=0;state.refresh();};
  prev.onclick=()=>{state.page--;state.refresh();};next.onclick=()=>{state.page++;state.refresh();};
  new MutationObserver(schedule).observe(root,{childList:true});
  // Filters may use hidden on direct children. Ignore class mutations produced by pagination itself.
  new MutationObserver(records=>{if(records.some(r=>r.target.parentNode===root))schedule();}).observe(root,{attributes:true,attributeFilter:['hidden'],subtree:true});
  state.refresh();
 }
 function reset(id){const s=states.get(id);if(s){s.page=0;s.refresh();}}
 function init(){
  const cards=new Set(['rows','lanRows','storageRows','eventRows','softwareRows','launcherRows','gameRows','processRows']);
  for(const id of ['rows','pcMap','lanRows','lanApprovals','eventRows','storageRows','releaseTargets','scenarioList','fleetEquipmentRows','history','devices','endpoints','tgEmployeeRows','softwareRows','launcherRows','gameRows','processRows','hwInventory','hwStorage','hwFactors','gameDiagnosticRows','bootstrapRequests','desktopTasks'])paginate(id,{size:25,cards:cards.has(id)});
  for(const [id,target] of [['club','rows'],['search','rows'],['healthSort','rows'],['equipmentFilter','fleetEquipmentRows'],['lanFilter','lanRows'],['lanTransport','lanRows'],['lanShowOther','lanRows'],['eventPc','eventRows'],['storageClub','storageRows'],['apiSearch','endpoints'],['apiVerb','endpoints']]){
   const control=document.getElementById(id);if(control)for(const ev of ['input','change'])control.addEventListener(ev,()=>{reset(target);if(target==='rows')reset('pcMap');});
  }
 }
 function donut(id,title,items){
  const root=document.getElementById(id);if(!root)return;
  const data=items.map(x=>({...x,value:Math.max(0,Number(x.value)||0)})),total=data.reduce((a,x)=>a+x.value,0),signature=JSON.stringify(data);
  if(root.dataset.signature===signature)return;root.dataset.signature=signature;root.replaceChildren();
  const heading=make('h3',title),wrap=make('div',null,'donut-layout'),chart=svg('svg',{viewBox:'0 0 128 128',role:'img','aria-label':title+': '+data.map(x=>x.label+' '+x.value).join(', ')});
  chart.append(svg('circle',{cx:64,cy:64,r:48,fill:'none',stroke:'#343d4b','stroke-width':13}));
  let offset=0;for(const x of data){if(!total||!x.value)continue;const portion=x.value/total*100;const arc=svg('circle',{cx:64,cy:64,r:48,fill:'none',stroke:x.color,'stroke-width':13,pathLength:100,'stroke-dasharray':portion+' '+(100-portion),'stroke-dashoffset':-offset,transform:'rotate(-90 64 64)'});arc.append(svg('title',{},x.label+': '+x.value));chart.append(arc);offset+=portion;}
  chart.append(svg('text',{x:64,y:63,'text-anchor':'middle',class:'donut-total'},String(total)),svg('text',{x:64,y:79,'text-anchor':'middle',class:'donut-caption'},'Всего'));
  const legend=make('div',null,'donut-legend');for(const x of data){const line=make('div'),dot=make('i'),name=make('span',x.label),value=make('strong',String(x.value));dot.style.background=x.color;line.append(dot,name,value);legend.append(line);}
  wrap.append(chart,legend);root.append(heading,wrap);
 }
 function topology(id,agents,choose){
  const root=document.getElementById(id);if(!root)return;
  const groups=new Map();for(const a of agents){const g=groups.get(a.club)||{club:a.club,total:0,connected:0};g.total++;if(a.online||a.serviceOnline)g.connected++;groups.set(a.club,g);}
  const rows=[...groups.values()].sort((a,b)=>a.club.localeCompare(b.club,'ru')),signature=JSON.stringify(rows);
  if(root.dataset.signature===signature)return;root.dataset.signature=signature;root.replaceChildren();
  if(!rows.length){root.append(make('p','Нет зарегистрированных станций.'));return;}
  const surface=make('div',null,'logical-graph-surface'),height=Math.max(190,rows.length*82+32);surface.style.height=height+'px';const edges=svg('svg',{viewBox:'0 0 640 '+height,width:640,height,'aria-hidden':true,class:'logical-edges'});
  const mid=height/2,server=make('div',null,'logical-node logical-server');server.style.top=(mid-31)+'px';server.append(make('strong','F5 Server'),make('small',agents.length+' зарегистрировано'));surface.append(edges,server);
  for(const [i,g] of rows.entries()){const y=16+i*82+31;edges.append(svg('path',{d:'M 212 '+mid+' C 290 '+mid+' 290 '+y+' 380 '+y,fill:'none',stroke:g.connected?'#70cdb3':'#778296','stroke-width':2,'stroke-dasharray':g.connected?'none':'6 5'}));const node=make('button',null,'logical-node logical-club');node.type='button';node.style.top=(y-31)+'px';node.append(make('strong',g.club),make('small',g.connected+' / '+g.total+' на связи'));node.title='Открыть станции клуба '+g.club;node.onclick=()=>choose(g.club);surface.append(node);}
  root.append(surface);
 }
 global.F5Visuals={smoothPath,segments,paginate,reset,init,donut,topology};
 if(typeof module!=='undefined'&&module.exports)module.exports=global.F5Visuals;
})(globalThis);
