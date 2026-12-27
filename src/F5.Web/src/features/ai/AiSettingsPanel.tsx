import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { modelProgressView, setupLabel, type AiModelProgress as Progress } from './LocalAi';
import { AiModelProgress } from './AiModelProgress';
import { useState } from 'react';
import { Bot, MessagesSquare, Play, Square } from 'lucide-react';
import { AdminAiChat } from './AdminAiPanel';
import { ActionLink, PanelCard } from '../../shared/ui/PanelCard';
import { FeatureSwitch, SelectField, choices } from '../../shared/ui/WorkspaceUi';
import { Feedback } from '../../shared/ui/AdminUi';
import { ApiError, readAdmin, writeAdmin } from '../../shared/api/api';
import { saveGuestPolicy, type PolicyResult } from './GuestPolicyBatch';
import { DataTable } from '../../shared/ui/DataTable';
import { StationModel } from '../../shared/stations/StationModel';
import './ai-controls.css';

interface Options {
  model: string;
  outputTokens: number;
  timeoutSeconds: number;
  style: string;
}
interface Settings {
  revision: number;
  enabled: boolean;
  configured: boolean;
  canChange: boolean;
  settings?: Options | null;
}
interface Catalog {
  state: string;
  models: string[];
}

export function AiSettingsPanel(props: PageProps) {
  const settings = useResource<Settings>('/diagnostics/ai-settings', props, timing.poll.job),
    mutation = useMutation(props);
  const [saved, setSaved] = useState<Settings | null>(null);
  const state = saved && settings.data && saved.revision > settings.data.revision ? saved : settings.data;
  const [model, choose] = useState(''),
    [limit, setLimit] = useState('');
  const catalog = useResource<Catalog>(
    state?.canChange && !state.enabled ? '/diagnostics/ai-models' : null,
    props,
    timing.poll.fleet,
  );
  if (!state || settings.error)
    return <PanelCard icon={Bot} title="Админский AI" description={settings.error || 'Чтение настроек…'} />;
  const owner = state.canChange,
    running = state.enabled,
    old = state.settings;
  const models = catalog.data?.models ?? [];
  const selected = running ? old?.model || '' : model || old?.model || models[0] || '';
  const selectedTokens = (!running && limit) || String(old?.outputTokens || 512);
  const tokens = [...new Set([128, 256, 384, 512, Number(selectedTokens)])].sort((a, b) => a - b);
  const ready = models.includes(selected) && !catalog.error;
  const fallback = running
    ? state.configured
      ? 'Выбор на сервере'
      : 'Модель не задана'
    : catalog.loading
      ? 'Поиск моделей…'
      : 'Нет доступных моделей';
  const choicesForModel = [...new Set([selected, ...models])].map((v) => ({
    value: v,
    label: v || fallback,
    disabled: !!v && !running && !models.includes(v),
  }));
  async function toggle() {
    if (!state || !owner || mutation.busy || (!running && !ready)) return;
    await mutation.run(async () => {
      try {
        const options = running
          ? undefined
          : {
              model: selected,
              outputTokens: Number(selectedTokens),
              timeoutSeconds: 45,
              style: old?.style || 'standard',
            };
        const next = await writeAdmin<Settings>('/diagnostics/ai-settings', props.session, {
          revision: state.revision,
          enabled: !running,
          confirm: true,
          settings: options,
        });
        setSaved(next);
        choose('');
        setLimit('');
      } catch (e) {
        if (e instanceof ApiError && e.status === 409)
          throw new Error('Настройки уже изменились. Проверьте текущий режим.');
        throw e;
      } finally {
        settings.refresh();
      }
    });
  }
  return (
    <div className="settings-stack ai-center">
      <PanelCard
        icon={Bot}
        className="ai-control"
        title="Админский AI"
        action={
          <span className="ai-status" data-on={running} role="status">
            {running ? 'Включён' : 'Остановлен'}
          </span>
        }
      >
        <Feedback error={mutation.error} />
        {owner ? (
          <div className="ai-launch">
            <SelectField
              label="Модель LM Studio"
              value={selected}
              disabled={running || mutation.busy || !models.length}
              onChange={choose}
              options={choicesForModel}
            />
            <SelectField
              label="Токенов на ответ"
              value={selectedTokens}
              disabled={running || mutation.busy}
              onChange={setLimit}
              options={tokens.map((n) => ({ value: String(n), label: String(n) }))}
            />
            <button
              className={running ? 'secondary ai-stop' : ''}
              disabled={mutation.busy || (!running && !ready)}
              onClick={() => void toggle()}
            >
              {running ? (
                <>
                  <Square size={15} />
                  Остановить
                </>
              ) : (
                <>
                  <Play size={15} />
                  Запустить
                </>
              )}
            </button>
          </div>
        ) : (
          <small>Режим и модель выбирает владелец клуба.</small>
        )}
        {owner && !running && !catalog.loading && !ready && (
          <p className="ai-help" role="status">
            {catalog.error ||
              (catalog.data?.state === 'busy'
                ? 'Модель занята. Список обновится автоматически.'
                : models.length
                  ? 'Сохранённая модель недоступна. Выберите другую.'
                  : 'Запустите локальный сервер LM Studio и загрузите модель. Список обновится автоматически.')}
          </p>
        )}
        {running && !state.configured && <p className="ai-help">Для выбора модели остановите помощника.</p>}
      </PanelCard>
      {running && state.configured && <AdminAiChat key={state.revision} {...props} />}
    </div>
  );
}

interface GuestStation {
  id: string;
  name: string;
  club?: string;
  online: boolean;
  enabled: boolean;
  accountsEnabled?: boolean;
  guestModeSupported?: boolean | null;
  automatic: boolean;
  autoDownload: boolean;
  profile: { key: string; model: string; output: number; context: number };
  runtime?: string | null;
  runtimeProfile?: string | null;
  setupStage?: string;
  progress?: Progress | null;
  runtimeAt?: string | null;
  prepared?: boolean | null;
  paused?: boolean | null;
}
const profiles = choices([
  ['auto', 'Автоподбор'],
  ['economy', 'Qwen 2.5 · 1.5B · эко'],
  ['standard', 'Qwen 2.5 · 1.5B'],
  ['balanced', 'Qwen 2.5 · 3B'],
  ['enhanced', 'Qwen 2.5 · 7B'],
]);
const runtimeLabels: Record<string, string> = {
  loaded: 'Загружена',
  busy: 'Занята',
  unloaded: 'Не загружена',
  disabled: 'Остановлена',
};
function modelState(pc: GuestStation) {
  if (!pc.online) return 'Нет связи';
  if (!pc.enabled) return 'Выключена';
  if (pc.paused) return 'На паузе';
  if (pc.runtime === 'busy') { const current = modelProgressView(pc.progress, pc.runtimeAt); if (current) return current.label; }
  if (setupLabel(pc.setupStage)) return setupLabel(pc.setupStage);
  if (pc.runtime === 'unloaded' && pc.prepared === true) return 'Недавно проверена на диске · загрузка по запросу';
  if (pc.runtime === 'unloaded' && pc.prepared === false) return 'Базовая модель не подтверждена';
  if (pc.runtime === 'loaded' && pc.runtimeProfile === 'gaming') return 'Игровой режим';
  if (pc.runtime === 'loaded' && pc.runtimeProfile && pc.runtimeProfile !== pc.profile.key)
    return 'Другой профиль';
  return runtimeLabels[pc.runtime || ''] || 'Нет данных';
}
interface ClubIdentity {name?: string | null; conflict: boolean}
const validId = (id: string) => /^[a-f0-9]{32}$/i.test(id);
const resultLabels: Record<PolicyResult['state'],string> = {saved:'Сохранено на сервере',rejected:'Отклонено',unknown:'Результат не подтверждён', 'not-sent':'Не отправлено'};
export function GuestAiStations(props: PageProps) {return <StationPolicyPanel {...props} mode="ai" />;}
export function GuestModeStations(props: PageProps) {return <StationPolicyPanel {...props} mode="guest" />;}
function StationPolicyPanel({mode,...props}:PageProps & {mode:'ai'|'guest'}) {
  const guest=mode==='guest';
  const title=guest?'Гостевой режим':'Гостевой AI';
  const fleet=useResource<GuestStation[]>('/guest-support/ai-stations',props,7000),
    club=useResource<ClubIdentity>('/server-club',props,timing.poll.fleet), mutation=useMutation(props);
  const [filter,setFilter]=useState('all'),[search,setSearch]=useState(''),[picked,setPicked]=useState<string[]>([]);
  const [result,setResult]=useState<{rows:Record<string,string>;batches:PolicyResult[]}|null>(null);
  const currentClub=club.data?.name;
  const scopeReady=!!currentClub&&club.data?.conflict===false&&!club.error&&!club.loading&&!!fleet.data&&!fleet.error&&!fleet.loading;
  const rows=[...(fleet.data??[])].filter(pc=>!!currentClub&&pc.club===currentClub&&validId(pc.id)).sort((a,b)=>a.name.localeCompare(b.name,'ru',{numeric:true}));
  const state=(pc:GuestStation)=>guest?pc.accountsEnabled:pc.enabled;
  const supported=(pc:GuestStation)=>typeof state(pc)==='boolean'&&(!guest||pc.guestModeSupported===true);
  const eligible=rows.filter(supported);
  const chosen=eligible.filter(pc=>picked.includes(pc.id));
  const visible=rows.filter(pc=>pc.name.toLowerCase().includes(search.trim().toLowerCase())&&(filter==='all'||(filter==='enabled'?state(pc)===true:pc.online)));
  const blocked=(pc:GuestStation)=>mutation.busy||!scopeReady||!supported(pc);
  async function apply(targets:GuestStation[],enabled:boolean) {
    if(!scopeReady||mutation.busy||!targets.length||targets.some(blocked))return;
    const ids=targets.map(pc=>pc.id),names=Object.fromEntries(targets.map(pc=>[pc.id,pc.name]));
    if(new Set(ids).size!==ids.length)return;
    const offline=targets.filter(pc=>!pc.online).length;
    const message=(enabled?'Включить':'Выключить')+' '+(guest?'гостевые аккаунты':'гостевой AI')+' на '+ids.length+' ПК клуба «'+currentClub+'»? '+targets.map(pc=>pc.name).join(', ')+'.'+(offline?' Без связи: '+offline+'. Настройка сохранится до подключения.':'')+(!enabled&&guest?' Активные сеансы гостя F5 завершатся.':'');
    if(!(await askConfirm(message)))return;
    await mutation.run(async()=>{
      setResult(null);
      try {
        // Re-read canonical scope immediately after confirmation. The server independently checks it too.
        const [liveClub,liveRows]=await Promise.all([readAdmin<ClubIdentity>('/server-club',props.session),readAdmin<GuestStation[]>('/guest-support/ai-stations',props.session)]);
        if(liveClub.conflict!==false||liveClub.name!==currentClub||ids.some(id=>!liveRows.some(pc=>pc.id===id&&pc.club===currentClub&&pc.name===names[id]&&supported(pc))))
          throw new Error('Состав клуба или доступность ПК изменились. Проверьте выбор заново.');
        await saveGuestPolicy(ids,chunk=>writeAdmin('/guest-support/'+(guest?'accounts':'config'),props.session,{agentIds:chunk,enabled,confirmed:true}),batches=>setResult({rows:names,batches}),props.onExpire);
      } finally {fleet.refresh();club.refresh();}
    });
  }
  async function changeModel(pc:GuestStation,value:string){
    if(blocked(pc)||!pc.online)return;
    await mutation.run(async()=>{
      const body=value==='auto'?{confirm:true,automatic:true}:{confirm:true,profile:value,automatic:false};
      await writeAdmin('/guest-support/'+pc.id+'/ai-profile',props.session,body);
      fleet.refresh();
    });
  }
  return (
    <PanelCard icon={MessagesSquare} title={title} className={'ai-fleet'+(guest?' guest-policy-fleet':'')}
      description={guest?'Доступ к профилям и игровым функциям отдельно от ИИ.':'Настройки помощника на зарегистрированных ПК.'}
      action={scopeReady&&<span className="ai-status" data-on={eligible.some(pc=>state(pc))}>Включён на {eligible.filter(pc=>state(pc)).length} из {eligible.length} ПК</span>}>
      <div className="toolbar">
        <input type="search" aria-label="Поиск станции" placeholder="Найти ПК" value={search} onChange={e=>setSearch(e.target.value)}/>
        <SelectField label="Показать" value={filter} onChange={setFilter} options={choices([['all','Все станции'],['online','В сети'],['enabled',guest?'С гостевыми аккаунтами':'С включённым AI']])}/>
      </div>
      <div className="guest-policy-bulk">
        <div><strong>Выбрано ПК · {chosen.length} из {eligible.length}</strong><small>Выбор действует в клубе{currentClub?' «'+currentClub+'»':''}, независимо от поиска и страницы.</small></div>
        <div className="guest-policy-actions">
          <button type="button" className="secondary" disabled={!scopeReady||mutation.busy||!eligible.length} onClick={()=>setPicked(eligible.map(pc=>pc.id))}>Выбрать все ПК клуба</button>
          <button type="button" className="secondary" disabled={mutation.busy||!picked.length} onClick={()=>setPicked([])}>Снять выбор</button>
          <button type="button" disabled={!scopeReady||mutation.busy||!chosen.length||chosen.length!==picked.length} onClick={()=>void apply(chosen,true)}>Включить выбранные</button>
          <button type="button" className="secondary" disabled={!scopeReady||mutation.busy||!chosen.length||chosen.length!==picked.length} onClick={()=>void apply(chosen,false)}>Выключить выбранные</button>
        </div>
      </div>
      <Feedback error={fleet.error||club.error||mutation.error||(!scopeReady&&!fleet.loading&&!club.loading?'Клуб или список станций не подтверждён. Изменения недоступны.':'')}/>
      {result&&<div className="guest-policy-results" role="status"><strong>Результат сохранения политики</strong>{Object.entries(resultLabels).map(([key,label])=>{
        const ids=result.batches.filter(b=>b.state===key).flatMap(b=>b.ids);
        return ids.length>0&&<details key={key}><summary>{label}: {ids.length} ПК</summary><small>{ids.map(id=>result.rows[id]).join(', ')}</small></details>;
      })}<small>Сохранение на сервере не подтверждает применение на Агенте. ПК без связи получат настройку после подключения.</small></div>}
      <DataTable key={filter+search} listOnly columns={guest?['Станция','Гостевые аккаунты','Доступ','']:['Станция','Модель','Контекст','Ответ','Состояние','Доступ','']}>
        {visible.map(pc=><tr key={pc.id}>
          <td><div className="ai-machine">
            <input type="checkbox" aria-label={'Выбрать '+pc.name} checked={picked.includes(pc.id)} disabled={blocked(pc)} onChange={e=>setPicked(old=>e.target.checked?[...new Set([...old,pc.id])]:old.filter(id=>id!==pc.id))}/>
            <StationModel/><div><b>{pc.name}</b><small className={pc.online?'online':'muted'}>{pc.online?'В сети':'Нет связи'}</small></div>
          </div></td>
          {guest?<td><span className="ai-status" data-on={pc.accountsEnabled===true}>{pc.guestModeSupported===true&&typeof pc.accountsEnabled==='boolean'?(pc.accountsEnabled?'Включены':'Выключены'):'Недоступно'}</span>{pc.guestModeSupported!==true&&<small>{pc.guestModeSupported===false?'Не поддерживается на этой ОС':'ОС не подтверждена'}</small>}</td>:<>
          <td><select aria-label={'Модель на '+pc.name} value={pc.automatic?'auto':pc.profile.key} disabled={blocked(pc)||!pc.online} onChange={e=>void changeModel(pc,e.target.value)}>{profiles.map(o=><option key={o.value} value={o.value}>{o.label}</option>)}</select>{pc.automatic&&<small>{profiles.find(p=>p.value===pc.profile.key)?.label||pc.profile.model}</small>}{pc.profile.key==='enhanced'&&!pc.autoDownload&&pc.runtimeProfile!=='enhanced'&&<small>7B требует установки на ПК</small>}</td>
          <td>{pc.profile.context.toLocaleString('ru-RU')}</td><td>{pc.profile.output} ток.</td>
          <td><span className="ai-status" data-on={pc.online&&pc.enabled&&pc.runtime==='loaded'}>{modelState(pc)}</span>{pc.online&&pc.enabled&&!pc.paused&&pc.runtime==='busy'&&<AiModelProgress progress={pc.progress} at={pc.runtimeAt}/>}</td></>}
          <td><FeatureSwitch label={(guest?'Гостевые аккаунты':'Гостевой AI')+' на '+pc.name} checked={state(pc)===true} disabled={blocked(pc)} onChange={v=>void apply([pc],v)}/></td>
          <td>{(!guest||pc.guestModeSupported===true)&&<ActionLink href={'#stations?pc='+encodeURIComponent(pc.id)+'&tab='+(guest?'guest':'ai')} aria-label={'Настроить '+(guest?'гостевой режим':'AI')+' на '+pc.name}>Права</ActionLink>}</td>
        </tr>)}
      </DataTable>
      {!visible.length&&!fleet.error&&<p className="ai-empty" role="status">{fleet.loading?'Загружаем станции…':'Нет подходящих станций'}</p>}
    </PanelCard>
  );
}
