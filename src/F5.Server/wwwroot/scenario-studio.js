'use strict';
(()=>{
const by=id=>document.getElementById(id), modal=by('scenarioStudio'), viewport=by('studioViewport'), graph=by('studioGraph'), sizer=by('studioSizer'), nodes=by('studioNodes'), paths=by('studioPaths'), mini=by('studioMini'), palette=by('studioPalette'), props=by('studioProperties'), dialog=by('studioDialog'), search=by('studioSearch'), id=by('studioId'), name=by('studioName'), days=by('studioDays'), status=by('studioStatus'), preview=by('studioPreview'), check=by('studioValidate'), save=by('studioExport'), ns='http://www.w3.org/2000/svg';
const W=760,H=780,NW=270,NH=76,dy=110;
const aiGoal=by('studioAiGoal'),aiSuggest=by('studioAiSuggest'),aiInfo=by('studioAiInfo');
const description=by('studioDescription'),savedSelect=by('studioSaved'),savedInfo=by('studioSavedInfo'),saveState=by('studioSaveState'),persistButton=by('studioPersist');
let draftKey=null,draftRevision=0,draftGeneration=0,lastSaved='',saveTimer=null,saving=null,savedRows=[],libraryEpoch=0;
let catalog=null,steps=[],serial=0,selectedId=null,verified=null,revision=0,busy=false,scale=1,drag=null,fromPalette=null;
const el=(tag,text,cls)=>{const n=document.createElement(tag);if(text!=null)n.textContent=text;if(cls)n.className=cls;return n};
const svg=(tag,attrs)=>{const n=document.createElementNS(ns,tag);for(const [k,v] of Object.entries(attrs))n.setAttribute(k,String(v));return n};
const live=(r,k)=>modal.open&&authenticated&&key===k&&revision===r;
const current=()=>catalog?.dialogs.find(d=>d.id===dialog.value);
const stepData=()=>steps.map(({kind,name})=>({kind,name}));
function message(text,state=''){status.textContent=text;status.dataset.state=state;}
function invalidate(){revision++;verified=null;preview.textContent='';message('Есть непроверенные изменения.');sync();queueSave();}
function options(){const d=current();return d?[...d.tabs.map(name=>({kind:'tab',name})),...d.buttons.map(name=>({kind:'button',name}))]:[];}
function legal(xs){return !!current()&&xs.length<=Math.min(4,catalog.maxSteps)&&new Set(xs.map(x=>x.kind+':'+x.name)).size===xs.length&&xs.every((x,i)=>options().some(o=>o.kind===x.kind&&o.name===x.name)&&(x.kind!=='button'||i===xs.length-1));}
function makeKey(){return Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');}
function meta(){const scope=dialog.value==='sound'?'Звук':'Мышь';return {name:steps.length?scope+' · '+steps[0].name+(steps.length>1?' и ещё '+(steps.length-1):''):scope+' · новый сценарий',description:steps.length?'Открывает '+(dialog.value==='sound'?'окно звука':'окно мыши')+'. '+steps.map(s=>(s.kind==='tab'?'Вкладка: ':'Кнопка: ')+s.name).join(' → ')+'. Каждый шаг требует подтверждения гостя.':'Черновик навигации по системному окну. Добавьте действия.'};}
function effectiveId(){return id.value.trim()||'draft-'+draftKey;}
function effectiveName(){return name.value.trim()||meta().name;}
function snapshot(){return {key:draftKey,scenarioId:id.value.trim()||null,name:name.value.trim()||null,description:description.value.trim()||null,dialog:dialog.value,days:Number(days.value),steps:stepData()};}
function setSave(text,state=''){saveState.textContent=text;saveState.dataset.state=state;}
function canStore(){return !!catalog&&legal(steps)&&Number.isInteger(Number(days.value))&&Number(days.value)>=1&&Number(days.value)<=90&&(!id.value.trim()||/^[a-z0-9][a-z0-9-]{2,47}$/.test(id.value.trim()));}
function queueSave(){clearTimeout(saveTimer);if(!modal.open||!authenticated||!catalog||(!steps.length&&!draftKey))return;if(!draftKey)draftKey=makeKey();sync();if(JSON.stringify(snapshot())===lastSaved)return;setSave('Несохранённые изменения');if(canStore())saveTimer=setTimeout(()=>{void flushDraft();},650);}
async function flushDraft(){
 clearTimeout(saveTimer);
 if(!modal.open||!authenticated||!catalog||(!steps.length&&!draftKey))return true;
 if(!draftKey)draftKey=makeKey();
 if(!canStore()){setSave('Черновик не сохранён: проверьте поля','error');return false;}
 if(saving){const generation=draftGeneration;await saving;return generation===draftGeneration&&JSON.stringify(snapshot())===lastSaved;}
 const generation=draftGeneration,k=key;
 let success=true;
 saving=(async()=>{
  while(generation===draftGeneration&&modal.open&&authenticated&&k===key){
   if(!canStore()){setSave('Черновик не сохранён: проверьте поля','error');success=false;return;}
   const body=snapshot(),fingerprint=JSON.stringify(body);if(fingerprint===lastSaved)return;
   setSave('Сохраняем на сервере…');
   try{
    const result=await api('/guest-scenario-drafts','POST',{...body,revision:draftRevision});
    if(generation!==draftGeneration||!modal.open||!authenticated||k!==key)return;
    if(result.key!==draftKey||!Number.isInteger(result.revision)||result.revision<draftRevision)throw Error('Сервер не подтвердил сохранение.');
    draftRevision=result.revision;lastSaved=fingerprint;
    setSave('Сохранено · версия '+draftRevision,'ok');
    savedRows=[result,...savedRows.filter(x=>x.key!==result.key)];renderSaved();
   }catch(e){if(generation===draftGeneration&&k===key)setSave(e.message,'error');success=false;return;}
  }
 })();
 try{await saving;}finally{if(generation===draftGeneration)saving=null;}
 return success&&generation===draftGeneration&&JSON.stringify(snapshot())===lastSaved;
}
function renderSaved(){const previous=savedSelect.value;savedSelect.replaceChildren(new Option('Выберите черновик',''),...savedRows.map(x=>new Option(x.name+' · v'+x.revision,x.key)));if(savedRows.some(x=>x.key===previous))savedSelect.value=previous;savedInfo.textContent=savedRows.length+' сохранённых сценариев';}
async function refreshSaved(){const e=++libraryEpoch,k=key;try{const rows=await api('/guest-scenario-drafts');if(e!==libraryEpoch||k!==key||!authenticated||!modal.open)return;savedRows=rows;renderSaved();}catch(err){if(e===libraryEpoch&&k===key&&modal.open)savedInfo.textContent=err.message;}}
function resetStorage(){clearTimeout(saveTimer);draftGeneration++;draftKey=null;draftRevision=0;lastSaved='';saving=null;description.value='';setSave('Новый черновик');}
function sync(){const generated=meta();name.placeholder=generated.name;description.placeholder=generated.description;id.placeholder=draftKey?'draft-'+draftKey:'Будет создан автоматически';persistButton.disabled=busy||!catalog||(!steps.length&&!draftKey);description.disabled=busy;aiGoal.disabled=busy||!catalog?.aiEnabled;aiSuggest.disabled=aiGoal.disabled||aiGoal.value.trim().length<3;aiInfo.textContent=catalog?.aiEnabled?'Только черновик. Задача передаётся локальной модели сервера.':'Локальная модель не настроена на сервере.';check.disabled=busy||!steps.length||!legal(steps);save.disabled=busy||!verified;dialog.disabled=busy||!catalog;for(const e of [id,name,days,by('studioNew'),by('studioImport')])e.disabled=busy;by('studioCount').textContent=steps.length+' / '+(catalog?.maxSteps||4)+' действия';}
function at(index){return {x:Math.min(W-NW-30,44+index*67),y:24+index*dy};}
function insertIndex(step,y){const proposed=steps.slice();let i=y==null?proposed.length:Math.max(0,Math.min(proposed.length,Math.round((y-24)/dy)-2));if(step.kind==='button')i=proposed.length;else if(proposed.at(-1)?.kind==='button')i=Math.min(i,proposed.length-1);return i;}
function add(step,y){if(busy||!modal.open||!authenticated)return;const next=steps.slice(),v={uid:++serial,...step};next.splice(insertIndex(step,y),0,v);if(!legal(next)){message('Действие уже есть, достигнут лимит или нарушен порядок.','error');return;}steps=next;selectedId=v.uid;invalidate();render();}
function paletteRender(){palette.replaceChildren();let visible=0;for(const kind of ['tab','button']){const values=options().filter(o=>o.kind===kind&&o.name.toLocaleLowerCase('ru').includes(search.value.trim().toLocaleLowerCase('ru')));if(!values.length)continue;palette.append(el('div',kind==='tab'?'Вкладки':'Кнопки','studio-category'));for(const o of values){const b=el('button',null,'studio-library-item');b.type='button';b.dataset.kind=o.kind;b.dataset.name=o.name;b.append(el('span',kind==='tab'?'▱':'↗','studio-glyph'),el('span',o.name));const next=steps.slice();next.splice(insertIndex(o),0,o);b.disabled=busy||!legal(next);b.draggable=!b.disabled;b.onclick=()=>add(o);b.ondragstart=e=>{if(b.disabled){e.preventDefault();return;}fromPalette=o;e.dataTransfer.setData('text/plain','F5StudioAction');e.dataTransfer.effectAllowed='copy';};b.ondragend=()=>{fromPalette=null;viewport.classList.remove('studio-drop');};palette.append(b);visible++;}}if(!visible)palette.append(el('p',catalog?'Нет совпадений.':'Загрузка каталога…'));}
function cards(){return [{uid:'start',name:'Старт',kind:'anchor',hint:'Начало сценария',glyph:'▷'},{uid:'window',name:current()?.name||'Системное окно',kind:'window',hint:'Открытие · встроено',glyph:'▣'},...steps.map((s,i)=>({...s,hint:(i+1)+' · '+(s.kind==='tab'?'Выбор вкладки':'Открытие свойств'),glyph:s.kind==='tab'?'▱':'↗'})),{uid:'finish',name:'Завершение',kind:'anchor',hint:'Проверка результата · встроено',glyph:'✓'}];}
function positions(){return cards().map((s,i)=>({...s,...(drag?.uid===s.uid?{x:drag.x,y:drag.y}:at(i))}));}
function drawEdges(){const p=positions();paths.replaceChildren();mini.replaceChildren();for(let i=1;i<p.length;i++){const a=p[i-1],b=p[i],ax=a.x+NW/2,ay=a.y+NH,bx=b.x+NW/2,byy=b.y,curve=Math.max(24,Math.abs(byy-ay)*.65);const d='M '+ax+' '+ay+' C '+ax+' '+(ay+curve)+' '+bx+' '+(byy-curve)+' '+bx+' '+byy;paths.append(svg('path',{d}));mini.append(svg('path',{d,fill:'none',stroke:'#9ba4e0','stroke-width':9}));}for(const n of p)mini.append(svg('rect',{x:n.x,y:n.y,width:NW,height:NH,rx:16,fill:n.uid===selectedId?'#dc8efa':n.kind==='anchor'?'#50b8a2':'#6856a4',stroke:'#d6c6ff','stroke-width':3}));}
function renderGraph(){nodes.replaceChildren();for(const n of positions()){const fixed=typeof n.uid==='string',b=el(fixed?'div':'button',null,'studio-node'+(fixed?' studio-'+(n.kind==='window'?'window':'anchor'):''));if(!fixed){b.type='button';b.dataset.uid=n.uid;b.setAttribute('aria-pressed',String(n.uid===selectedId));b.setAttribute('aria-label',n.hint+' '+n.name);b.append(el('span','⠿','studio-grip'));b.onclick=()=>{if(drag)return;selectedId=n.uid;selection();};b.onpointerdown=e=>beginDrag(e,n,b);}b.append(el('span',n.glyph,'studio-glyph'));const copy=el('span',null,'studio-node-copy');copy.append(el('strong',n.name),el('small',n.hint));b.append(copy);b.style.transform='translate('+n.x+'px,'+n.y+'px)';nodes.append(b);}drawEdges();}
function selection(){for(const b of nodes.querySelectorAll('button[data-uid]'))b.setAttribute('aria-pressed',String(Number(b.dataset.uid)===selectedId));properties();drawEdges();}
function move(uid,to){const i=steps.findIndex(s=>s.uid===uid);if(i<0||to<0||to>=steps.length||i===to||busy)return false;const next=steps.slice();next.splice(to,0,next.splice(i,1)[0]);if(!legal(next)){message('Кнопка может быть только последним действием.','error');return false;}steps=next;invalidate();return true;}
function properties(){props.replaceChildren();const i=steps.findIndex(s=>s.uid===selectedId);if(i<0){props.append(el('p','Выберите карточку на холсте.'));return;}const s=steps[i];props.append(el('strong',s.name),el('p',s.kind==='tab'?'Тип: выбор вкладки':'Тип: открытие дочернего окна'),el('p','Шаг '+(i+1)+' из '+steps.length+' · требуется подтверждение гостя'));const row=el('div',null,'studio-properties-actions');for(const [text,delta] of [['↑ Выше',-1],['↓ Ниже',1],['Удалить',0]]){const b=el('button',text);b.type='button';b.disabled=busy||(delta!==0&&(i+delta<0||i+delta>=steps.length||(s.kind==='button'&&delta<0)||(steps[i+delta]?.kind==='button'&&delta>0)));b.onclick=()=>{if(delta){if(move(s.uid,i+delta))render();}else{steps=steps.filter(x=>x.uid!==s.uid);selectedId=null;invalidate();render();}};row.append(b);}props.append(row);}
function beginDrag(e,n,b){if(busy||e.button!==0||drag)return;e.preventDefault();selectedId=n.uid;selection();const start=at(steps.findIndex(s=>s.uid===n.uid)+2);drag={uid:n.uid,x:start.x,y:start.y,sx:e.clientX,sy:e.clientY,start,moved:false,pointer:e.pointerId};b.setPointerCapture(e.pointerId);b.classList.add('studio-dragging');b.onpointermove=ev=>{if(!drag||ev.pointerId!==drag.pointer)return;const dx=(ev.clientX-drag.sx)/scale,ddy=(ev.clientY-drag.sy)/scale;drag.moved=drag.moved||Math.abs(dx)+Math.abs(ddy)>4;drag.x=Math.max(8,Math.min(W-NW-8,start.x+dx));drag.y=Math.max(24,Math.min(H-NH-12,start.y+ddy));b.style.transform='translate('+drag.x+'px,'+drag.y+'px)';drawEdges();};const end=ev=>{if(!drag||ev.pointerId!==drag.pointer)return;const currentDrag=drag;drag=null;b.classList.remove('studio-dragging');if(ev.type==='pointerup'&&currentDrag.moved){const to=Math.max(0,Math.min(steps.length-1,Math.round((currentDrag.y-24)/dy)-2));move(n.uid,to);}render();};b.onpointerup=end;b.onpointercancel=end;b.onlostpointercapture=end;}
function render(){renderGraph();paletteRender();properties();sync();}
function zoom(value){scale=Math.max(.35,Math.min(1.6,value));graph.style.transform='scale('+scale+')';sizer.style.width=W*scale+'px';sizer.style.height=H*scale+'px';by('studioZoom').textContent=Math.round(scale*100)+'%';}
function fit(){zoom(Math.min(1,(viewport.clientWidth-16)/W,(viewport.clientHeight-12)/H));viewport.scrollTop=0;viewport.scrollLeft=0;}
function resetDraft(){resetStorage();aiGoal.value='';steps=[];selectedId=null;id.value='';name.value='';days.value='7';search.value='';invalidate();render();}
async function open(){if(!authenticated||modal.open)return;modal.showModal();if(catalog){render();fit();void refreshSaved();return;}const r=++revision,k=key;busy=true;message('Загружаем разрешённые действия…');render();try{const next=await api('/guest-scenario-catalog');if(!live(r,k))return;catalog=next;dialog.replaceChildren(...next.dialogs.map(d=>new Option(d.name,d.id)));message('Добавьте действия в сценарий.');}catch(e){if(live(r,k))message(e.message,'error');}finally{if(live(r,k)){busy=false;render();fit();void refreshSaved();}}}
function close(){clearTimeout(saveTimer);if(modal.open)modal.close();revision++;busy=false;drag=null;fromPalette=null;viewport.classList.remove('studio-drop');}
document.querySelectorAll('[data-open-studio]').forEach(b=>b.onclick=open);
async function finishCurrent(){if(busy)return false;const ok=await flushDraft();return ok||confirm('Сервер не подтвердил сохранение. Продолжить без несохранённых изменений?');}
let switching=false;
async function switchDraft(work){if(switching||busy)return;switching=true;try{if(await finishCurrent())await work();}finally{switching=false;}}
by('studioClose').onclick=()=>switchDraft(()=>close());modal.addEventListener('cancel',e=>{e.preventDefault();void switchDraft(()=>close());});
by('studioNew').onclick=()=>switchDraft(()=>resetDraft());
by('openGraphStudio').onclick=()=>switchDraft(()=>document.dispatchEvent(new Event('f5-open-graph-studio')));
persistButton.onclick=()=>flushDraft();
by('studioReloadSaved').onclick=refreshSaved;
by('studioOpenSaved').onclick=()=>{const chosen=savedSelect.value;if(!chosen)return;void switchDraft(async()=>{
 await refreshSaved();const row=savedRows.find(x=>x.key===chosen);if(!row||!catalog.dialogs.some(x=>x.id===row.dialog))return;
 resetStorage();dialog.value=row.dialog;steps=row.steps.map(s=>({uid:++serial,kind:s.kind,name:s.name}));selectedId=steps[0]?.uid??null;
 draftKey=row.key;draftRevision=row.revision;id.value=row.scenarioId==='draft-'+row.key?'':row.scenarioId;name.value=row.autoName?'':row.name;description.value=row.autoDescription?'':row.description;days.value=row.days;
 revision++;verified=null;preview.textContent='';lastSaved=JSON.stringify(snapshot());setSave('Сохранено · версия '+draftRevision,'ok');message('Открыт сохранённый черновик.');render();
});};
by('studioSaveCopy').onclick=async()=>{if(busy||switching||!steps.length||!confirm('Создать независимую копию текущего сценария?'))return;switching=true;try{clearTimeout(saveTimer);if(saving)await saving;draftGeneration++;draftKey=makeKey();draftRevision=0;lastSaved='';id.value='';revision++;verified=null;preview.textContent='';render();await flushDraft();}finally{switching=false;}};
dialog.onchange=()=>{steps=[];selectedId=null;invalidate();render();};search.oninput=paletteRender;
for(const field of [id,name,days,description])field.oninput=invalidate;
by('studioZoomIn').onclick=()=>zoom(scale+.1);by('studioZoomOut').onclick=()=>zoom(scale-.1);by('studioFit').onclick=fit;
viewport.ondragover=e=>{if(fromPalette&&!busy){e.preventDefault();e.dataTransfer.dropEffect='copy';viewport.classList.add('studio-drop');}};
viewport.ondragleave=e=>{if(!viewport.contains(e.relatedTarget))viewport.classList.remove('studio-drop');};
viewport.ondrop=e=>{if(!fromPalette)return;e.preventDefault();const step=fromPalette;fromPalette=null;viewport.classList.remove('studio-drop');add(step,(e.clientY-graph.getBoundingClientRect().top)/scale);};
aiGoal.oninput=sync;
aiSuggest.onclick=async()=>{
 if(aiSuggest.disabled||busy||!authenticated)return;
 if(steps.length&&!confirm('Заменить текущие действия предложением AI?'))return;
 const r=++revision,k=key,target=dialog.value;busy=true;message('Локальная модель подбирает действия…');render();
 try{
  const result=await api('/guest-scenario-suggest','POST',{dialog:target,goal:aiGoal.value.trim()});
  if(!live(r,k))return;
  if(!Array.isArray(result.steps)||!legal(result.steps)){message('Предложение не прошло проверку. Сценарий не изменён.','error');return;}
  if(!result.steps.length){message('Для задачи не найдено разрешённых действий. Сценарий не изменён.');return;}
  steps=result.steps.map(s=>({uid:++serial,kind:s.kind,name:s.name}));selectedId=steps[0].uid;verified=null;preview.textContent='';
  queueSave();message('AI подготовил черновик. Проверьте действия и нажмите «Проверить».');
 }catch(e){if(live(r,k))message(e.message,'error');}
 finally{if(live(r,k)){busy=false;render();}}
};
check.onclick=async()=>{if(check.disabled||!authenticated)return;if(!draftKey)draftKey=makeKey();const r=++revision,k=key;verified=null;preview.textContent='';busy=true;message('Проверяем черновик на сервере…');render();try{const draft=await api('/guest-scenario-draft','POST',{id:effectiveId(),name:effectiveName(),dialog:dialog.value,days:Number(days.value),steps:stepData()});if(!live(r,k))return;verified=draft;preview.textContent=JSON.stringify(draft,null,2);message('Черновик проверен. Можно скачать для независимого подписания.','ok');}catch(e){if(live(r,k))message(e.message,'error');}finally{if(live(r,k)){busy=false;render();}}};
save.onclick=()=>{if(save.disabled||!verified||!authenticated)return;const url=URL.createObjectURL(new Blob([JSON.stringify(verified,null,2)],{type:'application/json'})),a=el('a');a.href=url;a.download=verified.id+'.draft.json';document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),1000);};
by('studioImport').onchange=async e=>{const file=e.target.files[0];e.target.value='';if(!file||busy||switching||!catalog||!authenticated)return;if(!await finishCurrent())return;if(file.size<1||file.size>16384){message('Допустим JSON до 16 КиБ.','error');return;}const r=++revision,k=key;busy=true;render();try{const raw=JSON.parse(await file.text());if(!live(r,k))return;const allowed=['schema','id','name','dialog','issuedAt','expiresAt','steps'];if(!raw||Array.isArray(raw)||Object.keys(raw).some(x=>!allowed.includes(x))||raw.schema!==1||typeof raw.id!=='string'||typeof raw.name!=='string'||!catalog.dialogs.some(x=>x.id===raw.dialog)||!Array.isArray(raw.steps)||raw.steps.length<1||raw.steps.length>4||raw.steps.some(s=>!s||Object.keys(s).length!==2||typeof s.kind!=='string'||typeof s.name!=='string'))throw Error('Нужен неподписанный черновик версии 1.');const duration=Math.ceil((Date.parse(raw.expiresAt)-Date.parse(raw.issuedAt))/86400000);if(!Number.isFinite(duration)||duration<1||duration>90)throw Error('Недопустимый срок.');const old=dialog.value;dialog.value=raw.dialog;if(!legal(raw.steps)){dialog.value=old;throw Error('Недопустимые действия или порядок.');}resetStorage();steps=raw.steps.map(s=>({uid:++serial,kind:s.kind,name:s.name}));id.value=raw.id;name.value=raw.name;days.value=duration;selectedId=null;verified=null;preview.textContent='';queueSave();message('Импортировано. Проверьте черновик на сервере.');}catch(e){if(live(r,k))message(e.message,'error');}finally{if(live(r,k)){busy=false;render();}}};
document.addEventListener('f5-admin-session-ended',()=>{libraryEpoch++;savedRows=[];renderSaved();close();catalog=null;verified=null;dialog.replaceChildren();resetDraft();});
})();
