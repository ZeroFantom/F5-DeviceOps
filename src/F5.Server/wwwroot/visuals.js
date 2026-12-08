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
  for(const id of ['rows','pcMap','groupList','lanRows','lanApprovals','eventRows','storageRows','releaseTargets','scenarioList','fleetEquipmentRows','history','devices','endpoints','tgEmployeeRows','softwareRows','launcherRows','gameRows','processRows','hwInventory','hwStorage','hwFactors','gameDiagnosticRows','bootstrapRequests','desktopTasks'])paginate(id,{size:25,cards:cards.has(id)});
  for(const [id,target] of [['club','rows'],['groupFilter','rows'],['search','rows'],['healthSort','rows'],['equipmentFilter','fleetEquipmentRows'],['lanFilter','lanRows'],['lanTransport','lanRows'],['lanShowOther','lanRows'],['eventPc','eventRows'],['storageClub','storageRows'],['apiSearch','endpoints'],['apiVerb','endpoints']]){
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
 function topology(id,agents,choose,stationGroups=[],chooseGroup=()=>{},tile){
  const root=document.getElementById(id);if(!root)return;
  const clubs=new Map();for(const a of agents){if(!clubs.has(a.club))clubs.set(a.club,[]);clubs.get(a.club).push(a);}
  const rows=[...clubs.entries()].sort((a,b)=>a[0].localeCompare(b[0],'ru')),signature=JSON.stringify([agents.map(a=>[a.id,a.name,a.club,a.online,a.serviceOnline,a.health?.state,a.jobs?.at(-1)?.state]),stationGroups]);
  if(root.dataset.signature===signature)return;root.dataset.signature=signature;root._topologyResize?.disconnect();root.replaceChildren();
  if(!rows.length){root.append(make('p','Нет зарегистрированных станций.'));return;}
  const surface=make('div',null,'grouped-topology'),server=make('div',null,'topology-hub'),branches=make('div',null,'topology-branches');
  const edges=svg('svg',{class:'topology-connections','aria-hidden':true});surface.append(edges);
  server.append(make('strong','F5 Server'),make('small',agents.length+' зарегистрировано'));surface.append(server,branches);
  for(const [club,members] of rows){
   const connected=members.filter(a=>a.online||a.serviceOnline).length,node=make('section',null,'topology-club');node.dataset.connected=String(connected);
   const header=make('div',null,'toolbar'),info=make('div');info.append(make('strong',club),make('small',connected+' / '+members.length+' на связи'));const open=make('button','Открыть клуб','secondary');open.type='button';open.onclick=()=>choose(club);header.append(info,open);node.append(header);
   const groups=stationGroups.filter(g=>g.club===club).map(g=>({g,pcs:members.filter(a=>g.agentIds.includes(a.id))})).filter(x=>x.pcs.length);
   const used=new Set(groups.flatMap(x=>x.pcs.map(a=>a.id))),rest=members.filter(a=>!used.has(a.id));if(rest.length)groups.push({g:null,pcs:rest});
   for(const {g,pcs} of groups){const box=make('section',null,'pc-group'),head=make('div',null,'toolbar'),label=make('div');label.append(make('strong',g?.name||'Без группы'),make('small',pcs.filter(a=>a.online||a.serviceOnline).length+' / '+pcs.length+' на связи'));head.append(label);if(g){const pick=make('button','Выбрать группу','secondary');pick.type='button';pick.onclick=()=>chooseGroup(g.id);head.append(pick);}const grid=make('div',null,'pc-group-grid');for(const a of pcs)grid.append(tile?tile(a):make('span',a.name,'pc-tile'));box.append(head,grid);node.append(box);}
   branches.append(node);
  }
  root.append(surface);
  const draw=()=>{
   const r=surface.getBoundingClientRect(),h=server.getBoundingClientRect();
   if(!r.width||!r.height)return;
   edges.setAttribute('viewBox','0 0 '+r.width+' '+r.height);edges.replaceChildren();
   const x=h.right-r.left,y=h.top+h.height/2-r.top;
   for(const node of branches.children){const n=node.getBoundingClientRect(),tx=n.left-r.left,ty=n.top+n.height/2-r.top,mid=(x+tx)/2;
    edges.append(svg('path',{d:'M '+x+' '+y+' C '+mid+' '+y+' '+mid+' '+ty+' '+tx+' '+ty,fill:'none',stroke:Number(node.dataset.connected)?'#70cdb3':'#778296','stroke-width':1.8,'stroke-dasharray':Number(node.dataset.connected)?'none':'6 5'}));}
  };
  if(typeof ResizeObserver!=='undefined'){const observer=new ResizeObserver(draw);observer.observe(surface);observer.observe(branches);root._topologyResize=observer;}draw();
 }
 global.F5Visuals={smoothPath,segments,paginate,reset,init,donut,topology};
 if(typeof module!=='undefined'&&module.exports)module.exports=global.F5Visuals;
})(globalThis);
