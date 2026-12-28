import { useState, useEffect } from 'react';
import { Network, Gamepad2 } from 'lucide-react';
import { useFleet, useResource, type PageProps } from '../../shared/hooks/useResource';
import { useMutation } from '../../shared/hooks/useMutation';
import { ApiError, readAdmin, writeAdmin } from '../../shared/api/api';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { PanelCard } from '../../shared/ui/PanelCard';
import { FeatureSwitch } from '../../shared/ui/WorkspaceUi';
import { Feedback, RecipientPicker } from '../../shared/ui/AdminUi';
import { TargetScope } from '../../shared/stations/TargetScope';
import type { Groups, Station } from '../../shared/stations/types';
import { timing, limits } from '../../config/runtime';
import { vendorVersions } from '../../config/vendors';
import { commandId } from '../../config/commands';
import { localLaunchIssue, localLaunchers } from '../stations/commands/DesktopApps';
import { submitBatch } from '../stations/commands/batch';
import { ViceLinkStationMenu, menuLanguages, menuNames, type MenuLanguage } from './ViceLinkStationMenu';
import './GtaRoomAdmin.css';

type Options = { viceLink: boolean; viceLinkLanguage?: MenuLanguage; viceLinkRussian?: boolean };

/** The LAN switch belongs to the whole club. The existing owner-only GET/POST remain authoritative. */
export function GtaMultiplayerSettings(props:PageProps){
  const settings=useResource<Options>('/gta6',props,timing.poll.background), m=useMutation(props);
  const current=settings.data, known=typeof current?.viceLink==='boolean';
  const locked=m.busy||settings.loading||!!settings.error||!known;
  const languages = menuLanguages(current?.viceLinkRussian);
  const selected = current?.viceLinkLanguage;
  async function changeLanguage(language: MenuLanguage) {
    if (locked || !selected || selected === language || !languages.includes(language)) return;
    await m.run(async () => {
      const prompt = language === 'keep'
        ? 'Оставлять язык меню Vice Link на ПК с общей настройкой без изменений?'
        : 'Выбрать «' + menuNames[language] + '» для меню Vice Link на всех ПК с общей настройкой?';
      if (!(await askConfirm(prompt + ' Настройка действует со следующего запуска мультиплеера. Текущие игры продолжатся.'))) return;
      try {
        await writeAdmin('/gta6/lan', props.session, { language, expectedLanguage: selected, confirmed: true });
        const saved = await readAdmin<Options>('/gta6', props.session);
        if (saved.viceLinkLanguage !== language) throw new Error('Сервер не подтвердил язык меню.');
        m.setNotice('Язык меню Vice Link · ' + menuNames[language]);
      } catch (error) {
        if (error instanceof ApiError && error.status === 409) throw new Error('Язык меню уже изменился. Проверьте текущий выбор.');
        throw error;
      } finally {
        settings.refresh();
      }
    });
  }
  async function toggle(enabled:boolean){
    if(locked||current?.viceLink===enabled)return;
    await m.run(async()=>{
      if(!(await askConfirm(enabled?`Включить мультиплеер GTA · Vice Link ${vendorVersions.viceLink} для всего клуба? При создании комнаты агент проверит SHA-256 стороннего мода. Сервер комнаты работает на ПК создателя, транспорт защищён паролем.`:'Выключить мультиплеер GTA · Vice Link для всего клуба? Все комнаты GTA 6 в каталоге будут закрыты. F5 не завершает запущенную игру.')))return;
      try{
        const live=await readAdmin<Options>('/gta6',props.session);
        if(live.viceLink!==current?.viceLink)throw new Error('Настройка изменилась. Проверьте текущее состояние.');
        await writeAdmin('/gta6/lan',props.session,{enabled,confirmed:true});
        if((await readAdmin<Options>('/gta6',props.session)).viceLink!==enabled)throw new Error('Сервер не подтвердил изменение настроек мультиплеера.');
        m.setNotice(enabled?'Мультиплеер Vice Link включён для клуба.':'Комнаты каталога F5 отключены.');
      }finally{settings.refresh();}
    });
  }
  return <PanelCard icon={Network} title="Мультиплеер GTA · Vice Link" description="Мультиплеер включается для всего клуба. Язык меню можно проверить на одном ПК." className="gta-global-settings"
    action={known&&!settings.error&&<FeatureSwitch label="Мультиплеер GTA · Vice Link" checked={current!.viceLink} disabled={locked} onChange={v=>void toggle(v)}/> }>
      <p>{settings.error?'Настройка недоступна. Требуется доступ владельца клуба.':!known?'Чтение настройки…':current!.viceLink?'Включён для всего клуба.':'Выключен для всего клуба.'}</p>
      {known && !settings.error && (selected && languages.includes(selected) ? (
        <>
        <ViceLinkStationMenu {...props} clubLanguage={selected} refreshClub={settings.refresh} />
        <div className="gta-menu-language">
          <div>
            <label htmlFor="gta-vice-language">Язык меню Vice Link</label>
            <small id="gta-vice-hint">Общая настройка для ПК без индивидуального выбора. Со следующего запуска мультиплеера. Язык игры и лаунчера останется прежним.
              {current?.viceLinkRussian && ' Для русского меню на ПК нужен агент с русской сборкой Vice Link.'}</small>
          </div>
          <select id="gta-vice-language" aria-describedby="gta-vice-hint" value={selected} disabled={locked}
            onChange={event => void changeLanguage(event.target.value as MenuLanguage)}>
            {languages.map(code => <option key={code} value={code} lang={code === 'keep' ? 'ru' : code}>{menuNames[code]}</option>)}
          </select>
        </div>
        </>
      ) : <small>Для выбора языка меню Vice Link обновите сервер.</small>)}
      <small>Комнату создаёт гость с компьютера-хоста в агенте F5. Другие гости входят в профиль и выбирают комнату или принимают приглашение. В Vice Link нужно подключиться вручную через F11. Пароли в каталоге скрыты. Отключение закроет каталог GTA. Запущенные игры продолжат работать.</small>
      <Feedback error={settings.error||m.error} notice={m.notice}/>
  </PanelCard>;
}

type Club={name?:string|null;conflict:boolean};
type LaunchStation=Station & {serviceVersion?:string|null;serviceLastSeen?:string|null;jobs?:{id:string;kind:string;state:string;created?:string;updated?:string|null;progress?:string|null;result?:string|null}[]};
type GameEvidence={name:string;launcher:string;drive?:string|null};
type SoftwareView={sample?:{at:string;games?:GameEvidence[]}|null};
type Outcome={id:string;name:string;status:string;jobId?:string|null;detail?:string};
const validId=(id:string)=>/^[a-f0-9]{32}$/i.test(id);
const blocked=(pc:LaunchStation)=>localLaunchIssue(pc)||(!Array.isArray(pc.jobs)?'Нет сведений о заданиях':pc.jobs.some(j=>['queued','delivered'].includes(j.state))?'На ПК уже есть активное задание':'');
function evidenceIssue(pc:LaunchStation,view:SoftwareView){
  const sample=view.sample,stamp=Date.parse(sample?.at||''),seen=Date.parse(pc.serviceLastSeen||''),age=(Number.isFinite(seen)?seen:Date.now())-stamp;
  if(!sample||!Number.isFinite(age)||age < -60000||age>3600000||!Array.isArray(sample.games))return 'Опись ПО устарела или отсутствует';
  const [vodka,gta]=localLaunchers;
  const matches=(e:typeof vodka|typeof gta)=>sample.games!.filter(g=>g.name===e.name&&g.launcher===e.launcher);
  const client=matches(vodka),game=matches(gta);
  if(game.length!==1||client.length!==1)return 'Нужна одна копия GTA 6 и VODKA';
  if(!['C:','D:'].includes(game[0].drive||'')||game[0].drive!==client[0].drive)return 'GTA 6 и VODKA должны находиться на одном поддерживаемом диске C: или D:';
  return '';
}
const stateText:Record<string,string>={queued:'Задание принято',delivered:'Агент выполняет',completed:'Агент подтвердил завершение',failed:'Ошибка запуска',declined:'Запуск отклонён',expired:'Срок задания истёк',cancelled:'Отменено',busy:'ПК занят',offline:'Нет связи', 'service-offline':'Служба не в сети','not-ready':'Запуск недоступен','old-agent':'Обновите Agent','old-service':'Обновите Service','not-found':'ПК не зарегистрирован',blocked:'Проверка не пройдена',unknown:'Результат не подтверждён'};
export function GtaMassLaunch(props:PageProps){
  const fleet=useFleet<LaunchStation>(props,timing.poll.fleet),club=useResource<Club>('/server-club',props,timing.poll.background),groups=useResource<Groups>('/station-groups',props,timing.poll.fleet),m=useMutation(props);
  const [selected,setSelected]=useState<string[]>([]),[outcomes,setOutcomes]=useState<Outcome[]>([]);
  const clubName=club.data?.name;
  const fresh=!!clubName&&club.data?.conflict===false&&!club.error&&!club.loading&&!!fleet.data&&!fleet.error&&!fleet.loading;
  const rows=(fleet.data||[]).filter(pc=>clubName&&pc.club===clubName&&validId(pc.id));
  // Keep terminal evidence if the next fleet snapshot has a shorter history.
  useEffect(()=>{
    if(!fleet.data || fleet.error)return;
    setOutcomes(old=>{
      let changed=false;
      const result=old.map(row=>{
        if(!row.jobId||!running(row.status))return row;
        const job=fleet.data?.find(pc=>pc.id===row.id && pc.club===clubName)?.jobs?.find(j=>j.id===row.jobId && j.kind===commandId.AppOpenGta6);
        if(!job || running(job.state))return row;
        changed=true;
        return {...row,status:job.state,detail:job.result||undefined};
      });
      return changed?result:old;
    });
  },[fleet.data,fleet.error,clubName]);
  const pending=(pc:LaunchStation)=>!!outcomes.find(r=>r.id===pc.id&&r.jobId&&r.status==='queued'&&!pc.jobs?.some(j=>j.id===r.jobId));
  const allowed=(pc:LaunchStation)=>!blocked(pc)&&!pending(pc);
  const targets=rows.filter(pc=>selected.includes(pc.id));
  const busy=m.busy||!fresh;
  async function launch(){
    if(busy||!targets.length||targets.length!==selected.length||targets.some(pc=>!allowed(pc)))return;
    const chosen=[...targets];
    await m.run(async()=>{
      const ids=new Set(chosen.map(pc=>pc.id));
      const record=(next:Outcome[])=>setOutcomes(previous=>[...previous.filter(r=>!ids.has(r.id)),...next]);
      record([]);
      const checked:Outcome[]=[];
      for(let i=0;i<chosen.length;i+=4){
        const results=await Promise.all(chosen.slice(i,i+4).map(async pc=>{
          try{const detail=evidenceIssue(pc,await readAdmin<SoftwareView>('/agents/'+pc.id+'/software',props.session));return {id:pc.id,name:pc.name,status:detail?'blocked':'ready',detail};}
          catch(error){if(error instanceof ApiError&&error.status===401)throw error;return {id:pc.id,name:pc.name,status:'blocked',detail:'Не удалось получить опись ПО'};}
        }));checked.push(...results);
      }
      const ready=checked.filter(r=>r.status==='ready'),skipped=checked.filter(r=>r.status==='blocked');
      record(skipped);
      if(!ready.length){m.setError('Ни один выбранный ПК не прошёл проверку описи.');return;}
      if(!(await askConfirm('Запустить обычную GTA 6 без входа в профиль F5 на '+ready.length+' ПК клуба «'+clubName+'»? '+ready.map(r=>r.name).join(', ')+'.'+(skipped.length?' Пропущено '+skipped.length+': '+skipped.map(r=>r.name).join(', ')+'.':'')+' Агент ещё проверит файлы и рабочий стол.'))){return;}
      const [currentClub,currentRows]=await Promise.all([readAdmin<Club>('/server-club',props.session),readAdmin<LaunchStation[]>('/agents',props.session)]);
      if(currentClub.conflict!==false||currentClub.name!==clubName||ready.some(r=>!currentRows.some(pc=>pc.id===r.id&&pc.name===r.name&&pc.club===clubName&&!blocked(pc))))throw new Error('Состояние или состав клуба изменились. Проверьте выбор заново.');
      try{
        const result=await submitBatch(props.session,{agentIds:ready.map(r=>r.id),kind:commandId.AppOpenGta6,confirmInstallation:false});
        record([...skipped,...ready.map(r=>{const report=result.find(x=>x.id===r.id)!;return {...r,...report,status:report.status==='queued'&&!validId(report.jobId||'')?'unknown':report.status};})]);
      }catch(error){record([...skipped,...ready.map(r=>({...r,status:'unknown'}))]);throw error;}
      finally{fleet.refresh();setSelected([]);}
    });
  }
  return <PanelCard icon={Gamepad2} title="Запуск игр · GTA 6" description="Одиночная игра на выбранных ПК. Для совместной игры гость выбирает комнату в агенте и подключается вручную." className="gta-global-launch">
    <RecipientPicker stations={rows} selected={selected} onChange={setSelected} disabled={busy} max={limits.stationBatch} available={allowed} blockedReason={pc=>blocked(pc)||(pending(pc)?'Ожидаем первое подтверждение задания':'')} scope={<TargetScope stations={rows} visible={rows} groups={groups.error?[]:groups.data?.groups.filter(g=>g.club===clubName)||[]} disabled={busy} allowed={allowed} change={setSelected} manage={()=>{location.hash='stations?view=groups';}}/>}/>
    <div className="section-heading"><small>Выбрано ПК · {targets.length}. Перед подтверждением проверяется опись GTA 6 и VODKA.</small><button disabled={busy||!targets.length||targets.length!==selected.length||targets.some(pc=>!allowed(pc))} onClick={()=>void launch()}>{m.busy?'Проверяем…':'Проверить и запустить GTA 6'}</button></div>
    <Feedback error={fleet.error||club.error||m.error||(!fresh&&!fleet.loading&&!club.loading?'Клуб или список станций не подтверждён.':'')}/>
    {outcomes.length > 0 && <LaunchResults outcomes={outcomes} rows={fleet.error?[]:rows}/>}
  </PanelCard>;
}

function running(state:string) {
  return state==='queued'||state==='delivered';
}

function stageTime(start?:string,last?:string|null,seen?:string|null) {
  const created=Date.parse(start||''),updated=Date.parse(last||''),at=Date.parse(seen||'');
  const seconds=Math.floor((at-created)/1000);
  const duration=Number.isFinite(seconds)&&seconds>=0 ? Math.floor(seconds/60)+' мин '+seconds%60+' с' : '';
  const reply=Number.isFinite(updated)?'Обновление задания в '+new Date(updated).toLocaleTimeString():'';
  return [duration,reply].filter(Boolean).join(' · ');
}

/** Only a matching job on this station can replace a submission receipt. */
function LaunchResults({outcomes,rows}:{outcomes:Outcome[];rows:LaunchStation[]}) {
  return (
    <div className="gta-launch-results" role="status">
      <strong>Результаты по ПК</strong>
      {outcomes.map(({id,name,jobId,status,detail})=>{
        const station=rows.find(pc=>pc.id===id);
        const job=jobId ? station?.jobs?.find(j=>j.id===jobId && j.kind===commandId.AppOpenGta6) : undefined;
        const state=running(status)?job?.state||status:status;
        const message=running(state)?job?.progress||detail:job?.state===state?job.result||detail:detail;
        const time=running(state)&&job?stageTime(job.created,job.updated,station?.serviceLastSeen):'';
        return (
          <article key={id} data-state={state}>
            <b>{name}</b>
            <span>{stateText[state]||state}</span>
            {message && <small>{message}</small>}
            {time && <small>{time}</small>}
            {running(state)&&!job&&<small>Ожидаем первое подтверждение по номеру задания.</small>}
          </article>
        );
      })}

    </div>
  );
}
