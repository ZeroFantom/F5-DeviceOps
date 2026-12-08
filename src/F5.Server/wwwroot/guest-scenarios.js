'use strict';
(()=>{
const by=id=>document.getElementById(id),root=by('guestScenarioRows'),file=by('guestScenarioFile'),status=by('guestScenarioStatus'),publish=by('guestScenarioPublish');
let epoch=0,busy=false,library=null;
const active=(e,k)=>e===epoch&&k===key&&authenticated;
const node=(tag,text)=>{const x=document.createElement(tag);x.textContent=text;return x;};
function reset(){epoch++;library=null;busy=false;root.replaceChildren();file.value='';status.textContent='';by('guestScenarioKey').textContent='';publish.disabled=true;}
function sync(){publish.disabled=busy||!library?.keyId||!file.files.length||file.files[0].size<1||file.files[0].size>16384;}
function render(){
 root.replaceChildren();if(!library)return;
 by('guestScenarioKey').textContent=library.keyId?'Доверенный ключ SHA-256: '+library.keyId:'Доверенный ключ на сервере не настроен. Публикация недоступна.';
 for(const item of library.scenarios||[]){
  const row=node('article','');row.className='item';
  const s=item.scenario;row.append(node('strong',s.name),node('p',s.id+' · '+s.dialog+' · '+(item.revoked?'Отозван':item.verified?'Подпись проверена':'Не подтверждён')+' · до '+new Date(s.expiresAt).toLocaleString('ru-RU')));
  const steps=node('ol','');for(const step of s.steps||[])steps.append(node('li',step.kind+': '+step.name));row.append(steps);
  row.append(node('p','Назначено: '+(item.agentIds||[]).map(id=>agents.find(a=>a.id===id)?.name||'Недоступный ПК').join(', ')));
  const controls=node('div','');controls.className='inline';
  for(const [label,fn,disabled] of [
   ['Назначить выбранным ПК',()=>assign(item,false),!item.verified||item.revoked],
   ['Снять назначения',()=>assign(item,true),!item.verified||item.revoked],
   ['Отозвать навсегда',()=>revoke(item),item.revoked]]){
   const b=node('button',label);b.type='button';b.className='secondary';b.disabled=busy||disabled;b.onclick=fn;controls.append(b);
  }row.append(controls);root.append(row);
 }
 if(!library.scenarios?.length)root.append(node('p','Библиотека пока пуста.'));
 sync();
}
async function refresh(){if(!authenticated||busy)return;const e=++epoch,k=key;busy=true;sync();try{const next=await api('/guest-scenario-library');if(!active(e,k))return;library=next;status.textContent='Сценариев: '+next.scenarios.length+' / '+next.limit;}catch(err){if(active(e,k)){library=null;root.replaceChildren();status.textContent=err.message;}}finally{if(active(e,k)){busy=false;render();}}}
async function mutate(path,body,raw){
 if(!authenticated||busy)return;const e=epoch,k=key;busy=true;render();
 try{
  if(raw){const r=await fetch('/api/v1/admin'+path,{method:'POST',headers:{Authorization:'Bearer '+k,'Content-Type':'application/json'},body:raw});if(!r.ok){if(r.status===401&&active(e,k))expireAdminSession();let msg='HTTP '+r.status;try{msg=(await r.json()).error||msg}catch{}throw Error(msg);}}
  else await api(path,'POST',body);
  if(active(e,k)){busy=false;await refresh();}
 }catch(err){if(active(e,k)){busy=false;status.textContent=err.message;render();}}
}
function assign(item,clear){const ids=clear?[]:[...new Set(picked.size?[...picked]:selected?[selected]:[])];if(!clear&&(!ids.length||ids.length>100)){status.textContent='Выберите 1–100 ПК в парке.';return;}if(!confirm((clear?'Снять все назначения':'Заменить назначения выбранными ПК: '+ids.length)+'? Сценарий не запускается.'))return;void mutate('/guest-scenario-library/'+encodeURIComponent(item.scenario.id)+'/assign',{agentIds:ids,expected:item.agentIds||[],confirmed:true});}
function revoke(item){if(confirm('Отозвать сценарий «'+item.scenario.name+'» навсегда? Этот ID нельзя использовать повторно.'))void mutate('/guest-scenario-library/'+encodeURIComponent(item.scenario.id)+'/revoke',{confirmed:true});}
by('guestScenarioRefresh').onclick=refresh;file.onchange=sync;
publish.onclick=async()=>{if(busy||publish.disabled)return;const e=epoch,k=key,chosen=file.files[0];try{const raw=await chosen.text();if(!active(e,k)||file.files[0]!==chosen||busy)return;const parsed=JSON.parse(raw);if(!parsed?.scenario||typeof parsed.signature!=='string'||typeof parsed.keyId!=='string')throw Error('Выберите подписанный JSON, а не черновик.');if(!confirm('Опубликовать подписанный сценарий «'+String(parsed.scenario.name||'').slice(0,80)+'»?'))return;file.value='';await mutate('/guest-scenario-library',null,raw);}catch(err){if(active(e,k))status.textContent=err.message;}};
document.addEventListener('f5-admin-session-ended',reset);
})();

;(()=>{
const by=id=>document.getElementById(id),id=by('guestDraftId'),name=by('guestDraftName'),days=by('guestDraftDays'),dialog=by('guestDraftDialog'),choice=by('guestDraftStep'),list=by('guestDraftSteps'),status=by('guestDraftStatus'),preview=by('guestDraftPreview'),download=by('guestDraftDownload'),validate=by('guestDraftValidate'),add=by('guestDraftAdd');
let catalog=null,steps=[],options=[],verified=null,revision=0,busy=false;
function invalidate(){revision++;verified=null;download.disabled=true;preview.textContent='';}
function legal(xs){return xs.length<=(catalog?.maxSteps||0)&&new Set(xs.map(x=>x.kind+':'+x.name)).size===xs.length&&xs.every((x,i)=>x.kind!=='button'||i===xs.length-1);}
function buttons(){const entry=catalog?.dialogs.find(d=>d.id===dialog.value);options=entry?[...entry.tabs.map(name=>({kind:'tab',name})),...entry.buttons.map(name=>({kind:'button',name}))]:[];choice.replaceChildren();for(let i=0;i<options.length;i++){const x=options[i];if(legal([...steps,x]))choice.append(new Option((x.kind==='tab'?'Вкладка: ':'Кнопка: ')+x.name,String(i)));}dialog.disabled=busy||!catalog;choice.disabled=busy||!choice.options.length;add.disabled=choice.disabled;validate.disabled=busy||!catalog||!steps.length;download.disabled=busy||!verified;}
function render(){list.replaceChildren();for(let i=0;i<steps.length;i++){const item=document.createElement('li');item.textContent=(steps[i].kind==='tab'?'Вкладка: ':'Кнопка: ')+steps[i].name+' ';for(const [label,offset] of [['Вверх',-1],['Вниз',1],['Удалить',0]]){const b=document.createElement('button');b.type='button';b.className='secondary';b.textContent=label;const next=steps.slice();if(offset){if(i+offset>=0&&i+offset<next.length)[next[i],next[i+offset]]=[next[i+offset],next[i]];else b.disabled=true;}else next.splice(i,1);if(!legal(next)||busy)b.disabled=true;b.onclick=()=>{steps=next;invalidate();render();};item.append(b);}list.append(item);}buttons();}
function clear(){invalidate();catalog=null;steps=[];options=[];busy=false;id.value='';name.value='';days.value='7';dialog.replaceChildren();status.textContent='';render();}
by('guestDraftLoad').onclick=async()=>{if(busy||!authenticated)return;const k=key,e=++revision;busy=true;verified=null;preview.textContent='';for(const el of [id,name,days])el.disabled=true;render();try{const next=await api('/guest-scenario-catalog');if(k!==key||!authenticated||e!==revision)return;catalog=next;steps=[];dialog.replaceChildren(...next.dialogs.map(d=>new Option(d.name,d.id)));status.textContent='Каталог действий, ревизия '+next.revision;}catch(err){if(k===key&&e===revision){catalog=null;steps=[];dialog.replaceChildren();status.textContent=err.message;}}finally{if(k===key&&e===revision){busy=false;for(const el of [id,name,days])el.disabled=false;render();}}};
dialog.onchange=()=>{steps=[];invalidate();render();};
for(const el of [id,name,days])el.oninput=()=>{invalidate();buttons();};
add.onclick=()=>{const selected=options[Number(choice.value)];if(!selected||!legal([...steps,selected]))return;steps.push(selected);invalidate();render();};
validate.onclick=async()=>{if(busy||validate.disabled||!authenticated)return;invalidate();const e=revision,k=key;busy=true;for(const el of [id,name,days])el.disabled=true;render();try{const draft=await api('/guest-scenario-draft','POST',{id:id.value.trim(),name:name.value.trim(),dialog:dialog.value,days:Number(days.value),steps});if(k!==key||!authenticated||e!==revision)return;verified=draft;preview.textContent=JSON.stringify(draft,null,2);status.textContent='Черновик проверен сервером. Скачайте и подпишите отдельно.';}catch(err){if(k===key&&e===revision)status.textContent=err.message;}finally{if(k===key&&e===revision){busy=false;for(const el of [id,name,days])el.disabled=false;render();}}};
download.onclick=()=>{if(!verified||busy||!authenticated)return;const blob=new Blob([JSON.stringify(verified,null,2)],{type:'application/json'}),url=URL.createObjectURL(blob),a=document.createElement('a');a.href=url;a.download=verified.id+'.draft.json';document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),1000);};
document.addEventListener('f5-admin-session-ended',()=>{for(const el of [id,name,days])el.disabled=false;clear();});
})();

'use strict';
(()=>{
const by=id=>document.getElementById(id),root=by('guestGraphRows'),file=by('guestGraphFile'),status=by('guestGraphStatus'),publish=by('guestGraphPublish');
let epoch=0,busy=false,library=null;
const active=(e,k)=>e===epoch&&k===key&&authenticated;
const node=(tag,text)=>{const x=document.createElement(tag);x.textContent=text;return x;};
function reset(){epoch++;library=null;busy=false;root.replaceChildren();file.value='';status.textContent='';by('guestGraphKey').textContent='';publish.disabled=true;}
function sync(){publish.disabled=busy||!library?.keyId||!file.files.length||file.files[0].size<1||file.files[0].size>16384;}
function render(){
 root.replaceChildren();if(!library)return;
 by('guestGraphKey').textContent=library.keyId?'Доверенный ключ SHA-256: '+library.keyId:'Доверенный ключ на сервере не настроен. Публикация недоступна.';
 for(const item of library.graphs||[]){
  const row=node('article','');row.className='item';
  const s=item.graph;row.append(node('strong',s.name),node('p',s.id+' · '+s.dialog+' · '+(item.revoked?'Отозван':item.verified?'Подпись проверена':'Не подтверждён')+' · до '+new Date(item.expiresAt).toLocaleString('ru-RU')));
  const steps=node('ol','');for(const step of s.nodes||[])steps.append(node('li',step.kind+': '+(step.element?.name||step.result)));row.append(steps);
  row.append(node('p','Назначено: '+(item.agentIds||[]).map(id=>agents.find(a=>a.id===id)?.name||'Недоступный ПК').join(', ')));
  const controls=node('div','');controls.className='inline';
  for(const [label,fn,disabled] of [
   ['Назначить выбранным ПК',()=>assign(item,false),!item.verified||item.revoked],
   ['Снять назначения',()=>assign(item,true),!item.verified||item.revoked],
   ['Отозвать навсегда',()=>revoke(item),item.revoked]]){
   const b=node('button',label);b.type='button';b.className='secondary';b.disabled=busy||disabled;b.onclick=fn;controls.append(b);
  }row.append(controls);root.append(row);
 }
 if(!library.graphs?.length)root.append(node('p','Библиотека пока пуста.'));
 sync();
}
async function refresh(){if(!authenticated||busy)return;const e=++epoch,k=key;busy=true;sync();try{const next=await api('/guest-graph-library');if(!active(e,k))return;library=next;status.textContent='Графов: '+next.graphs.length+' / '+next.limit;}catch(err){if(active(e,k)){library=null;root.replaceChildren();status.textContent=err.message;}}finally{if(active(e,k)){busy=false;render();}}}
async function mutate(path,body,raw){
 if(!authenticated||busy)return;const e=epoch,k=key;busy=true;render();
 try{
  if(raw){const r=await fetch('/api/v1/admin'+path,{method:'POST',headers:{Authorization:'Bearer '+k,'Content-Type':'application/json'},body:raw});if(!r.ok){if(r.status===401&&active(e,k))expireAdminSession();let msg='HTTP '+r.status;try{msg=(await r.json()).error||msg}catch{}throw Error(msg);}}
  else await api(path,'POST',body);
  if(active(e,k)){busy=false;await refresh();}
 }catch(err){if(active(e,k)){busy=false;status.textContent=err.message;render();}}
}
function assign(item,clear){const ids=clear?[]:[...new Set(picked.size?[...picked]:selected?[selected]:[])];if(!clear&&(!ids.length||ids.length>100)){status.textContent='Выберите 1–100 ПК в парке.';return;}if(!confirm((clear?'Снять все назначения':'Заменить назначения выбранными ПК: '+ids.length)+'? Граф не запускается.'))return;void mutate('/guest-graph-library/'+encodeURIComponent(item.graph.id)+'/assign',{agentIds:ids,expected:item.agentIds||[],confirmed:true});}
function revoke(item){if(confirm('Отозвать сценарий «'+item.graph.name+'» навсегда? Этот ID нельзя использовать повторно.'))void mutate('/guest-graph-library/'+encodeURIComponent(item.graph.id)+'/revoke',{confirmed:true});}
by('guestGraphRefresh').onclick=refresh;file.onchange=sync;
publish.onclick=async()=>{if(busy||publish.disabled)return;const e=epoch,k=key,chosen=file.files[0];try{const raw=await chosen.text();if(!active(e,k)||file.files[0]!==chosen||busy)return;const parsed=JSON.parse(raw);if(!parsed?.graph||typeof parsed.signature!=='string'||typeof parsed.keyId!=='string')throw Error('Выберите подписанный JSON, а не черновик.');if(!confirm('Опубликовать подписанный граф «'+String(parsed.graph.name||'').slice(0,80)+'»?'))return;file.value='';await mutate('/guest-graph-library',null,raw);}catch(err){if(active(e,k))status.textContent=err.message;}};
document.addEventListener('f5-admin-session-ended',reset);
})();
