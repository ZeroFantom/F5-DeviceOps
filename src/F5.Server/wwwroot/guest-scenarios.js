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
