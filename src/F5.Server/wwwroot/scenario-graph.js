'use strict';
(()=>{
const by=id=>document.getElementById(id), modal=by('graphStudio'), viewport=by('graphViewport'), canvas=by('graphCanvas'), nodesRoot=by('graphNodes'), paths=by('graphPaths'), mini=by('graphMini'), props=by('graphProperties'), palette=by('graphPalette'), dialog=by('graphDialog'), name=by('graphName'), desc=by('graphDescription'), status=by('graphStatus'), saveState=by('graphSaveState'), saved=by('graphSaved'), simRoot=by('graphSimulation'), ns='http://www.w3.org/2000/svg';
const W=1600,H=1100,NW=220,NH=146,route='/guest-scenario-graph-drafts';
const outDefs={next:['Успех','#65d8b7'],onFailure:['Ошибка','#f293a2'],onTimeout:['Таймаут','#e6bb76'],whenTrue:['Да','#65d8b7'],whenFalse:['Нет','#f293a2']};
const outputs=n=>n.kind==='action'?['next','onFailure','onTimeout']:n.kind==='condition'?['whenTrue','whenFalse']:[];
let catalog=null,list=[],nodes=[],positions={},entry=null,selected=null,armed=null,scale=1,docKey=null,rev=0,generation=0,edit=0,confirmed='',timer=null,saving=null,busy=false,switching=false,verified=null,simulation=null,observations=[],drag=null,paletteKind=null,libraryEpoch=0;
const el=(tag,text,cls)=>{const n=document.createElement(tag);if(text!=null)n.textContent=text;if(cls)n.className=cls;return n};
const svg=(tag,a)=>{const n=document.createElementNS(ns,tag);for(const [k,v] of Object.entries(a))n.setAttribute(k,String(v));return n};
const button=(text,fn,disabled=false)=>{const b=el('button',text);b.type='button';b.disabled=disabled;b.onclick=fn;return b};
const find=id=>nodes.find(n=>n.id===id);
const uuid=()=>Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');
const live=(g,k)=>modal.open&&authenticated&&g===generation&&k===key;
const current=()=>catalog?.dialogs.find(d=>d.id===dialog.value);
function options(){const d=current();return d?[...d.tabs.map(name=>({kind:'tab',name})),...d.buttons.map(name=>({kind:'button',name}))]:[];}
function metadata(){const scope=dialog.value==='sound'?'Звук':'Мышь',first=nodes.find(n=>n.kind==='action')?.element?.name;return {name:scope+' · граф'+(first?' · '+first:''),description:'Граф системного окна: '+nodes.filter(n=>n.kind==='action').length+' действий, '+nodes.filter(n=>n.kind==='condition').length+' условий, '+nodes.filter(n=>n.kind==='end').length+' завершений. Только проектирование и симуляция.'};}
function message(text){status.textContent=text;}
function saveMessage(text,state=''){saveState.textContent=text;saveState.dataset.state=state;}
function snapshot(){return {key:docKey,name:name.value.trim()||null,description:desc.value.trim()||null,dialog:dialog.value,entry,nodes:nodes.map(n=>({...n})),positions:nodes.map(n=>({nodeId:n.id,...positions[n.id]}))};}
function graph(){return {schema:2,id:'graph-'+docKey,name:name.value.trim()||metadata().name,dialog:dialog.value,entry,nodes};}
function clearSimulation(){verified=null;simulation=null;observations=[];by('graphPreview').textContent='';}
function dirty(logic=true){edit++;if(logic)clearSimulation();if(!docKey)docKey=uuid();saveMessage('Есть изменения');clearTimeout(timer);timer=setTimeout(()=>void flush(),650);sync();}
async function flush(){
 clearTimeout(timer);
 if(!modal.open||!authenticated||!docKey)return true;
 if(saving){await saving;return JSON.stringify(snapshot())===confirmed;}
 const g=generation,k=key;
 let ok=true;
 saving=(async()=>{
  while(live(g,k)){
   const body=snapshot(),fp=JSON.stringify(body);if(fp===confirmed)return;
   saveMessage('Сохраняем…');
   try{
    const row=await api(route,'POST',{...body,revision:rev});
    if(!live(g,k))return;
    if(row.key!==docKey||!Number.isInteger(row.revision)||row.revision<rev)throw Error('Сохранение не подтверждено.');
    rev=row.revision;confirmed=fp;list=[row,...list.filter(x=>x.key!==row.key)];renderList();saveMessage('Сохранено · v'+rev,'ok');
   }catch(e){if(live(g,k))saveMessage(e.message,'error');ok=false;return;}
  }
 })();
 try{await saving;}finally{if(g===generation)saving=null;}
 return ok&&live(g,k)&&JSON.stringify(snapshot())===confirmed;
}
function renderList(){const old=saved.value;saved.replaceChildren(new Option('Выберите граф',''),...list.map(x=>new Option(x.name+' · v'+x.revision,x.key)));if(list.some(x=>x.key===old))saved.value=old;}
async function reload(){const e=++libraryEpoch,g=generation,k=key;try{const rows=await api(route);if(e===libraryEpoch&&live(g,k)){list=rows;renderList();}}catch(e){if(live(g,k))message(e.message);}}
function reset(){clearTimeout(timer);generation++;edit++;docKey=null;rev=0;confirmed='';saving=null;nodes=[];positions={};entry=null;selected=null;armed=null;drag=null;name.value='';desc.value='';clearSimulation();saveMessage('Новый граф');render();}
function sync(){const m=metadata();name.placeholder=m.name;desc.placeholder=m.description;name.disabled=desc.disabled=dialog.disabled=busy||!catalog;by('graphValidate').disabled=busy||!docKey||!nodes.length;by('graphExport').disabled=busy||!verified;by('graphSimStart').disabled=busy||!verified;by('graphPersist').disabled=!docKey||busy;by('graphCount').textContent=nodes.length+' / 12 узлов';by('graphConnectHint').textContent=armed?'Выберите вход: '+outDefs[armed.port][0]:'Выберите выход и вход';}
function layout(){nodes.forEach((n,i)=>positions[n.id]={x:40+(i%5)*290,y:35+Math.floor(i/5)*230});if(nodes.length){dirty(false);render();}}
function zoom(x){scale=Math.max(.35,Math.min(1.5,x));canvas.style.transform='scale('+scale+')';by('graphSizer').style.width=W*scale+'px';by('graphSizer').style.height=H*scale+'px';by('graphZoom').textContent=Math.round(scale*100)+'%';}
function fit(){zoom(Math.min(1,Math.max(.35,(viewport.clientWidth-16)/W),Math.max(.35,(viewport.clientHeight-16)/H)));viewport.scrollTop=viewport.scrollLeft=0;}
function point(e){const r=canvas.getBoundingClientRect();return {x:Math.round((e.clientX-r.left)/scale),y:Math.round((e.clientY-r.top)/scale)};}
function clamp(p){return {x:Math.max(0,Math.min(1380,Math.round(p.x))),y:Math.max(0,Math.min(930,Math.round(p.y)))};}
function add(kind,p){if(busy||nodes.length>=12||!current())return;const id='node-'+uuid().slice(0,16),o=options()[0];if(kind!=='end'&&!o)return;
 const n=kind==='end'?{id,kind,result:'success'}:kind==='condition'?{id,kind,element:o,whenTrue:null,whenFalse:null}:{id,kind,element:o,timeoutMs:5000,next:null,onFailure:null,onTimeout:null};
 positions[id]=clamp(p||{x:40+(nodes.length%5)*290,y:35+Math.floor(nodes.length/5)*230});nodes.push(n);selected=id;if(!entry&&kind!=='end')entry=id;dirty();render();
}
function renderPalette(){palette.replaceChildren();for(const [kind,label,glyph] of [['action','Действие','↗'],['condition','Условие','◇'],['end','Завершение','✓']]){const b=button('',()=>add(kind),busy||!catalog||nodes.length>=12);b.className='studio-library-item';b.dataset.kind=kind;b.append(el('span',glyph,'studio-glyph'),el('span',label));b.draggable=!b.disabled;b.ondragstart=e=>{paletteKind=kind;e.dataTransfer.setData('text/plain','F5GraphNode');};b.ondragend=()=>paletteKind=null;palette.append(b);}}
function draw(){paths.replaceChildren();mini.replaceChildren();for(const n of nodes){const a=positions[n.id];for(const [i,port] of outputs(n).entries()){const to=find(n[port]);if(!to)continue;const b=positions[to.id],ax=a.x+10+(i+.5)*(200/outputs(n).length),ay=a.y+NH-10,bx=b.x+NW-24,byy=b.y+24,curve=Math.max(50,Math.abs(byy-ay)*.65),color=outDefs[port][1];const d='M '+ax+' '+ay+' C '+ax+' '+(ay+curve)+' '+bx+' '+(byy-curve)+' '+bx+' '+byy;
 const path=svg('path',{d,stroke:color,'data-from':n.id,'data-port':port,'data-to':to.id});paths.append(path);mini.append(svg('path',{d,fill:'none',stroke:color,'stroke-width':9}));}
 mini.append(svg('rect',{x:a.x,y:a.y,width:NW,height:NH,rx:16,fill:n.id===selected?'#ca90f2':n.kind==='end'?'#50b8a2':'#6856a4',stroke:'#d6c6ff','stroke-width':3}));}}
function connect(target){if(!armed||busy)return;const from=find(armed.id),dest=find(target);if(!from||!dest||from===dest){message('Нельзя соединить узел с самим собой.');return;}from[armed.port]=target;armed=null;dirty();render();}
function beginDrag(e,n,card){if(busy||e.button!==0||drag)return;e.preventDefault();const p=point(e),origin={...positions[n.id]};selected=n.id;drag={id:n.id,p,origin};const handle=e.currentTarget;handle.setPointerCapture(e.pointerId);handle.onpointermove=ev=>{if(!drag)return;const q=point(ev);positions[n.id]=clamp({x:origin.x+q.x-p.x,y:origin.y+q.y-p.y});card.style.left=positions[n.id].x+'px';card.style.top=positions[n.id].y+'px';draw();};const end=ev=>{if(!drag)return;drag=null;if(ev.type==='pointercancel')positions[n.id]=origin;else if(origin.x!==positions[n.id].x||origin.y!==positions[n.id].y)dirty(false);render();};handle.onpointerup=end;handle.onpointercancel=end;handle.onlostpointercapture=end;}
function renderCards(){nodesRoot.replaceChildren();for(const n of nodes){const p=positions[n.id],card=el('article',null,'graph-card');card.dataset.id=n.id;card.dataset.kind=n.kind;card.dataset.selected=String(n.id===selected);card.dataset.active=String(n.id===simulation?.waitingFor);card.dataset.visited=String(!!simulation?.trace?.some(t=>t.nodeId===n.id));card.style.left=p.x+'px';card.style.top=p.y+'px';
 const head=el('div',null,'graph-head');head.append(el('span','⠿','studio-grip'),el('strong',n.kind==='end'?(n.result==='success'?'Завершение ✓':'Остановка'):n.kind==='condition'?'Условие':'Действие'));
 const input=button('',()=>{if(armed)connect(n.id);else{selected=n.id;render();}},busy);input.className='graph-in';input.setAttribute('aria-label','Вход '+n.id);head.append(input);head.onpointerdown=e=>{if(e.target!==input)beginDrag(e,n,card);};card.append(head,el('small',(n.id===entry?'СТАРТ · ':'')+(n.element?.name||n.result)));
 const ports=el('div',null,'graph-ports');for(const port of outputs(n)){const wrap=el('div',null,'graph-port'),b=button('',()=>{armed={id:n.id,port};render();},busy);b.className='graph-out';b.dataset.port=port;b.dataset.armed=String(armed?.id===n.id&&armed?.port===port);b.style.borderColor=outDefs[port][1];b.setAttribute('aria-label',outDefs[port][0]+' '+n.id);wrap.append(el('small',outDefs[port][0]),b);ports.append(wrap);}card.append(ports);nodesRoot.append(card);}
 draw();}
function renderProps(){props.replaceChildren();const n=find(selected);if(!n){props.append(el('p','Выберите карточку.'));return;}
 props.append(el('strong',n.element?.name||'Завершение'));
 function field(label,control){const wrap=el('label',label);wrap.append(control);props.append(wrap);}
 if(n.kind!=='end'){
  const select=el('select');const opts=options();opts.forEach((o,i)=>select.append(new Option((o.kind==='tab'?'Вкладка: ':'Кнопка: ')+o.name,String(i))));select.value=String(opts.findIndex(o=>o.kind===n.element.kind&&o.name===n.element.name));select.disabled=busy;select.onchange=()=>{n.element=opts[Number(select.value)];dirty();render();};field('Элемент',select);
  if(n.kind==='action'){const timeout=el('select');for(const ms of [1000,3000,5000,10000,15000])timeout.append(new Option(ms/1000+' сек.',String(ms)));if(![1000,3000,5000,10000,15000].includes(n.timeoutMs))timeout.append(new Option(n.timeoutMs+' мс',String(n.timeoutMs)));timeout.value=String(n.timeoutMs);timeout.disabled=busy;timeout.onchange=()=>{n.timeoutMs=Number(timeout.value);dirty();render();};field('Таймаут',timeout);}
  props.append(button('Сделать входным узлом',()=>{entry=n.id;dirty();render();},busy||entry===n.id));
 }else{const select=el('select');select.append(new Option('Успех','success'),new Option('Ошибка','failure'));select.value=n.result;select.disabled=busy;select.onchange=()=>{n.result=select.value;dirty();render();};field('Результат',select);}
 for(const port of outputs(n)){const select=el('select');select.append(new Option('Не подключён',''));for(const dest of nodes.filter(x=>x.id!==n.id))select.append(new Option((dest.element?.name||dest.result)+' · '+dest.id.slice(-5),dest.id));select.value=n[port]||'';select.disabled=busy;select.onchange=()=>{n[port]=select.value||null;dirty();render();};field(outDefs[port][0],select);}
 props.append(button('Удалить узел',()=>{nodes=nodes.filter(x=>x.id!==n.id);delete positions[n.id];for(const x of nodes)for(const p of outputs(x))if(x[p]===n.id)x[p]=null;if(entry===n.id)entry=nodes.find(x=>x.kind!=='end')?.id||null;selected=null;armed=null;dirty();render();},busy));
}
function renderSim(){simRoot.replaceChildren();if(!simulation)return;for(const t of simulation.trace||[]){simRoot.append(el('div',(find(t.nodeId)?.element?.name||t.nodeId)+' · '+t.outcome,'graph-trace'));}const n=find(simulation.waitingFor);if(!n){simRoot.append(el('strong',simulation.state==='success'?'Симуляция: успех':'Симуляция: остановка'));return;}simRoot.append(el('p','Задайте наблюдение для '+(n.element?.name||n.id)));for(const [value,label] of n.kind==='condition'?[['true','Да'],['false','Нет']]:[['success','Успех'],['failure','Ошибка'],['timeout','Таймаут']])simRoot.append(button(label,()=>runSim({nodeId:n.id,outcome:value}),busy));}
function render(){renderPalette();renderCards();renderProps();renderSim();sync();}
async function validate(){if(busy||!docKey)return;const g=generation,k=key,e=edit;busy=true;clearSimulation();render();try{const payload=graph(),r=await api('/guest-scenario-graph/validate','POST',payload);if(!live(g,k)||e!==edit)return;if(!r.valid)throw Error(r.error||'Граф невалиден');verified=JSON.parse(JSON.stringify(payload));by('graphPreview').textContent=JSON.stringify(verified,null,2);message('Граф проверен · '+r.longestActions+' действий · '+r.longestTimeoutMs/1000+' сек.');}catch(e){if(live(g,k))message(e.message);}finally{if(live(g,k)){busy=false;render();}}}
async function runSim(observation){if(busy||!verified)return;const g=generation,k=key,e=edit,proposed=observation?[...observations,observation]:[];busy=true;render();try{const result=await api('/guest-scenario-graph/simulate','POST',{graph:verified,observations:proposed});if(!live(g,k)||e!==edit)return;observations=proposed;simulation=result;message('Симуляция · '+result.actionCount+' действий');}catch(e){if(live(g,k))message(e.message);}finally{if(live(g,k)){busy=false;render();}}}
async function transition(work){if(switching||busy)return;switching=true;try{if(await flush()||confirm('Сохранение не подтверждено. Продолжить без изменений?'))await work();}finally{switching=false;}}
async function open(){if(!authenticated||modal.open)return;modal.showModal();const g=generation,k=key;busy=true;render();try{const nextCatalog=await api('/guest-scenario-catalog');if(!live(g,k))return;catalog=nextCatalog;const old=dialog.value;dialog.replaceChildren(...catalog.dialogs.map(d=>new Option(d.name,d.id)));if(catalog.dialogs.some(d=>d.id===old))dialog.value=old;dialog.dataset.previous=dialog.value;await reload();}catch(e){if(live(g,k))message(e.message);}finally{if(live(g,k)){busy=false;render();fit();}}}
document.addEventListener('f5-open-graph-studio',open);
by('graphClose').onclick=()=>transition(()=>modal.close());modal.addEventListener('cancel',e=>{e.preventDefault();void transition(()=>modal.close());});
by('graphNew').onclick=()=>transition(reset);
by('graphPersist').onclick=flush;by('graphReload').onclick=reload;
by('graphOpenSaved').onclick=()=>{const chosen=saved.value;if(!chosen)return;void transition(async()=>{await reload();const row=list.find(x=>x.key===chosen);if(!row||!modal.open||!authenticated)return;reset();docKey=row.key;rev=row.revision;dialog.value=row.dialog;dialog.dataset.previous=row.dialog;nodes=row.nodes;positions=Object.fromEntries(row.positions.map(p=>[p.nodeId,{x:p.x,y:p.y}]));entry=row.entry;name.value=row.autoName?'':row.name;desc.value=row.autoDescription?'':row.description;confirmed=JSON.stringify(snapshot());saveMessage('Сохранено · v'+rev,'ok');message('Граф открыт.');render();});};
by('graphCopy').onclick=async()=>{if(!docKey||busy||switching||!confirm('Создать независимую копию графа?'))return;switching=true;try{clearTimeout(timer);if(saving)await saving;if(!modal.open||!authenticated)return;generation++;docKey=uuid();rev=0;confirmed='';clearSimulation();dirty();render();await flush();}finally{switching=false;}};
dialog.onchange=()=>{if(nodes.length&&!confirm('Смена окна очистит узлы текущего графа. Продолжить?')){dialog.value=dialog.dataset.previous||'sound';return;}nodes=[];positions={};entry=selected=armed=null;dialog.dataset.previous=dialog.value;dirty();render();};
name.oninput=desc.oninput=()=>dirty();
by('graphZoomOut').onclick=()=>zoom(scale-.1);by('graphZoomIn').onclick=()=>zoom(scale+.1);by('graphFit').onclick=fit;by('graphLayout').onclick=()=>{if(!busy)layout();};
viewport.ondragover=e=>{if(paletteKind&&!busy)e.preventDefault();};viewport.ondrop=e=>{if(!paletteKind)return;e.preventDefault();const kind=paletteKind;paletteKind=null;add(kind,point(e));};
by('graphValidate').onclick=validate;by('graphSimStart').onclick=()=>runSim(null);
by('graphExport').onclick=()=>{if(!verified||busy||!authenticated)return;const url=URL.createObjectURL(new Blob([JSON.stringify(verified,null,2)],{type:'application/json'})),a=el('a');a.href=url;a.download=verified.id+'.graph.json';document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),1000);};
document.addEventListener('f5-admin-session-ended',()=>{if(modal.open)modal.close();libraryEpoch++;catalog=null;list=[];renderList();busy=false;dialog.replaceChildren();reset();});
})();
