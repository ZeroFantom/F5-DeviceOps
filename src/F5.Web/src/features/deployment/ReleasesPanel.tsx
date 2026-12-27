import { LegacyTransitionStatus } from '../hardware/HardwarePanel';
import { useResource, type PageProps, useFleet } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { DataTable } from '../../shared/ui/DataTable';
import { ActionLink } from '../../shared/ui/PanelCard';
import { WorkspaceTabs, WorkspaceTabPanel } from '../../shared/ui/WorkspaceUi';
import { useState } from 'react';
import { writeAdmin, deleteAdmin } from '../../shared/api/api';
import { Metrics, date, StationSelect } from '../../shared/stations/TelemetryUi';
import { Feedback, StationPicker, BlockReason } from '../../shared/ui/AdminUi';
import { UpdaterTransitionPanel } from './UpdaterTransitionPanel';
import { completionProof, connectionEvidence, evidenceSteps, retryEligible, type RolloutTarget as Target } from './rolloutEvidence';
import './rollout-evidence.css';
interface ReleaseStation extends Station {
  jobs?:{state:string}[];
  agentImageState?:string|null;
  serviceScmState?:string|null;
  lastSeen?: string | null;
  serviceVersion?: string | null;
  serviceLastSeen?: string | null;
  snapshot?: { agentVersion?: string | null } | null;
  updater?: { version?: string | null; state: string; target?: string | null } | null;
}
interface Releases {
  automaticStatus?: string;
  pilotStationId?:string|null;
  versions: string[];
  targets: Target[];
}
const updaterStates: Record<string, string> = {
  missing: 'Updater не обнаружен',
  unconfirmed: 'Не подтверждён',
  idle: 'Версия прочитана',
  staged: 'Пакет подготовлен',
  'attempt-pending': 'Попытка начата; итог неизвестен',
  'recovery-required': 'Требуется восстановление',
  completed: 'Замена подтверждена',
  'rolled-back': 'Откат подтверждён',
};
const states: Record<string, string> = {
  cancelled: 'Отменено',
  queued: 'Назначено',
  waiting: 'Проверка готовности ПК',
  downloading: 'Загрузка',
  applying: 'Установка',
  completed: 'Отчёт завершён',
  failed: 'Ошибка',
  'rolled-back': 'Откат',
};
const mismatchLabel = 'Расхождение версий';
function versionDifferences(targets: Target[], stations: ReleaseStation[], versions: Intl.Collator) {
  const byId = new Map(stations.map((s) => [s.id, s]));
  const results = new Map<string, string>();
  for (const x of targets) {
    const s = byId.get(x.id);
    if (!s || x.state !== 'completed') continue;
    const different: string[] = [];
    function compare(component: string, current?: string | null, seen?: string | null) {
      if (
        current &&
        /^\d+\.\d+\.\d+$/.test(current) &&
        seen &&
        Date.parse(seen) > Date.parse(x.updated) &&
        versions.compare(current, x.version) !== 0
      )
        different.push(component + ' ' + current);
    }
    if (s.online) compare('Agent', s.snapshot?.agentVersion, s.lastSeen);
    if (s.serviceOnline) compare('Service', s.serviceVersion, s.serviceLastSeen);
    if (different.length)
      results.set(s.id, 'Сейчас ' + different.join(', ') + '. Назначалась версия ' + x.version + '.');
  }
  return results;
}
export function ReleasesPanel(props: PageProps) {
  const data = useResource<Releases>('/releases', props, timing.poll.operations),
    fleet = useFleet<ReleaseStation>(props),
    m = useMutation(props);
  const [version, setVersion] = useState(''),
    [selected, setSelected] = useState<string[]>([]),
    [filter, setFilter] = useState(''),
    [repairId, setRepairId] = useState(''),
    [acceptRollback, setAcceptRollback] = useState(false),
    [allowOffline, setAllowOffline] = useState(false);
  const tabs = [
    ['assign', 'Назначить'],
    ['status', 'Назначения'],
    ['versions', 'Версии на ПК'],
    ['updater', 'Переход Updater'],
    ['repair', 'Восстановление'],
  ] as const;
  const [tab, setTab] = useState<(typeof tabs)[number][0]>('status'),
    [stationId, setStationId] = useState('');
  const [transitionBusy, setTransitionBusy] = useState(false);
  const targets = data.data?.targets || [],
    stations = fleet.data || [],
    v = version && !data.data?.versions.includes(version) ? '' : version || data.data?.versions[0] || '';
  const names = new Map(stations.map((s) => [s.id, s.name]));
  const ids = selected.filter((id) => names.has(id));
  const active = (state: string) => ['queued', 'waiting', 'downloading', 'applying'].includes(state);
  const versions = new Intl.Collator('en', { numeric: true });
  const chosen = stations.filter((s) => ids.includes(s.id));
  const ready = (s: ReleaseStation) =>
    !!s.serviceOnline &&
    !!s.serviceVersion &&
    versions.compare(s.serviceVersion, v) <= 0 &&
    !targets.some((t) => t.id === s.id && active(t.state));
  const blocked = chosen.filter((s) => !ready(s));
  const outstanding = stations.filter(
    (s) =>
      s.serviceVersion &&
      versions.compare(s.serviceVersion, v) < 0 &&
      s.serviceOnline &&
      !targets.some((t) => t.id === s.id && active(t.state)),
  );
  const stale = !!data.error || !!fleet.error || !data.data || !fleet.data;
  const selectedSafety = useResource<{persistence?:{decision:{allowed:boolean;state:string;reason:string;until?:string|null;manual?:boolean;eventCorroborated?:boolean};observation?:{version:string;context:{volumes:string[]};at:string}|null;ssh?:{state:string;observedAt:string}|null}|null}>(tab==='status'&&stationId&&!stale?'/station-compatibility/'+encodeURIComponent(stationId)+'/policy':null,props,timing.poll.operations);
  const safety=selectedSafety.error?null:selectedSafety.data?.persistence;
  const differences = versionDifferences(stale ? [] : targets, stations, versions);
  const stationById = new Map(stations.map(s=>[s.id,s]));
  const proofs = new Map(targets.map(t=>[t.id,completionProof(t,stationById.get(t.id),stale)]));
  const confirmed=targets.filter(t=>t.state==='completed'&&proofs.get(t.id)?.status==='confirmed').length;
  const awaiting=targets.filter(t=>t.state==='completed'&&proofs.get(t.id)?.status==='unknown').length;
  const canAssign =
    !m.busy &&
    !stale &&
    !!v &&
    ids.length > 0 &&
    ids.length <= 100 &&
    !blocked.length &&
    ids.length === selected.length;
  function hint(x: Target) {
    if (differences.has(x.id)) return differences.get(x.id);
    if (x.state === 'waiting' && x.detail === 'Agent is active, a game or local maintenance is running') {
      const station = stations.find((s) => s.id === x.id);
      return station?.serviceOnline && !station.online
        ? 'Служба на связи, но агент не отвечает. Updater ждёт завершения процесса F5, игры или обслуживания. Проверьте окна Setup и Worker и другие сеансы Windows.'
        : 'Updater ожидает завершения процесса F5, игры или локального обслуживания. Проверьте открытые окна Setup, Worker и Studio.';
    }
    if (x.state === 'queued' && Date.now() - Date.parse(x.updated) > 10 * 60 * 1000)
      return 'Более 10 минут без отчёта. Нажмите «Проверить допуск». Если обновление разрешено, проверьте задачу Updater в планировщике Windows и HTTPS до сервера клуба.';
    if (x.state === 'waiting')
      return 'Проверьте активные задания, приложения и пользовательские сеансы. Повторять назначение не нужно.';
    if (x.state === 'failed')
      return 'Проверьте журнал, ключ выпуска, подпись и свободное место перед новым назначением.';
    if (x.state === 'applying') return 'Дождитесь подтверждения от службы. Не выключайте станцию.';
  }
  const repairStation = stations.find((s) => s.id === repairId);
  const repairVersion = repairStation?.serviceVersion || '';
  const repairTarget = targets.find((t) => t.id === repairId);
  const offline = !!repairStation && !repairStation.online;
  const canRepair =
    !!repairStation?.serviceOnline &&
    (!offline || allowOffline) &&
    !!repairVersion &&
    (!repairStation.online && allowOffline
      ? !repairStation.snapshot?.agentVersion || repairStation.snapshot.agentVersion === repairVersion
      : repairStation.snapshot?.agentVersion === repairVersion) &&
    !!data.data?.versions.includes(repairVersion) &&
    !active(repairTarget?.state || '') &&
    !data.error &&
    !fleet.error;
  const assignReason = transitionBusy
    ? 'Выполняется переход Updater.'
    : m.busy
      ? 'Выполняется запрос.'
      : data.error || fleet.error
        ? 'Нет актуальных данных сервера.'
        : !v
          ? 'Нет доступного релиза.'
          : !ids.length
            ? 'Выберите хотя бы один ПК.'
            : ids.length > 100
              ? 'Максимум 100 ПК за назначение.'
              : null;
  const repairReason = transitionBusy
    ? 'Выполняется переход Updater.'
    : m.busy
      ? 'Выполняется запрос.'
      : data.error || fleet.error
        ? 'Нет актуальных данных сервера.'
        : !repairStation
          ? 'Выберите станцию.'
          : !repairStation.serviceOnline
            ? 'Нет связи со службой.'
            : offline && !allowOffline
              ? 'Для восстановления без Agent подтвердите состояние ПК.'
              : !repairVersion
                ? 'Версия Service неизвестна.'
                : active(repairTarget?.state || '')
                  ? 'У станции уже есть активное назначение.'
                  : !data.data?.versions.includes(repairVersion)
                    ? 'Подписанный выпуск установленной версии отсутствует на сервере.'
                    : !canRepair
                      ? 'Версии Agent и Service не согласованы.'
                      : !acceptRollback
                        ? 'Подтвердите риск возврата исходных файлов.'
                        : null;
  const stateLabel = (x: Target) =>
    (differences.has(x.id)||proofs.get(x.id)?.status==='different')
      ? mismatchLabel
      : x.repairId
        ? (
            {
              queued: 'Ожидает совместимый Updater',
              waiting: 'Проверка готовности ПК',
              downloading: 'Проверка и загрузка',
              applying: 'Восстановление',
              completed: 'Отчёт о восстановлении завершён',
              failed: 'Восстановление не выполнено',
              'rolled-back': 'Возвращены прежние файлы',
            } as Record<string, string>
          )[x.state] || x.state
        : x.state==='completed' ? proofs.get(x.id)?.status==='confirmed' ? 'Проверено после обновления' : 'Ждём проверку после обновления' : states[x.state] || x.state;
  const visibleTargets=targets.filter(x=>(!stationId||stationId===x.id)&&[x.version,stateLabel(x),differences.get(x.id)||'',x.repairId?'восстановление':'обновление',names.get(x.id)||''].some(v=>v.toLowerCase().includes(filter.toLowerCase())));
  const retryAllowed=(x:Target)=> (!data.data?.pilotStationId||data.data.pilotStationId===x.id)&&retryEligible(x,stationById.get(x.id),data.data?.versions??[],stale);
  const retries=visibleTargets.filter(retryAllowed);
  async function retry(list:Target[]) {
    if(stale||m.busy||transitionBusy||!list.length||list.length>100||list.some(x=>!retryAllowed(x)))return;
    if(!(await askConfirm('Повторить только '+list.length+' неудачных назначений? Это поставит их в очередь; Updater проверит локальную готовность. ПК не перезагружаются.')))return;
    await m.run(async()=>{await writeAdmin('/releases/retry',props.session,{confirm:true,targets:list.map(x=>({id:x.id,version:x.version,state:x.state,updated:x.updated,attemptId:x.attemptId}))});data.refresh();fleet.refresh();m.setNotice('Повтор поставлен в очередь. Исполнение и итог пока не подтверждены.');});
  }
  async function repair() {
    if (m.busy || transitionBusy || !canRepair || !acceptRollback || !repairStation) return;
    if (
      !(await askConfirm(
        'Восстановить ' +
          repairStation.name +
          ' (v' +
          repairVersion +
          ')? При ошибке могут быть возвращены повреждённые исходные файлы.',
      ))
    )
      return;
    await m.run(async () => {
      await writeAdmin('/releases/repair/' + encodeURIComponent(repairStation.id), props.session, {
        version: repairVersion,
        confirm: true,
        acceptOriginalRollback: true,
        allowOffline: offline && allowOffline,
      });
      setAcceptRollback(false);
      setAllowOffline(false);
      data.refresh();
      fleet.refresh();
      m.setNotice('Восстановление назначено; ожидается совместимый Updater. Результат ещё не подтверждён.');
    });
  }
  return (
    <div className="release-workspace">
      <WorkspaceTabs
        id="release"
        label="Обновления F5"
        value={tab}
        tabs={tabs.filter(([id])=>id!=='assign')}
        onChange={(next) => {
          if (!transitionBusy && !m.busy) setTab(next);
        }}
      />
      <Feedback error={data.error || fleet.error || m.error} notice={m.notice} />
      <WorkspaceTabPanel id="release" value={tab}>
        {tab === 'assign' && (
          <div className="settings-stack">
            <Metrics
              items={[
                { label: 'Доступные релизы', value: String(data.data?.versions.length ?? 0) },
                {
                  label: 'В очереди',
                  value: String(targets.filter((x) => ['queued', 'waiting'].includes(x.state)).length),
                },
                {
                  label: 'Выполняются',
                  value: String(targets.filter((x) => ['downloading', 'applying'].includes(x.state)).length),
                },
                {
                  label: 'Проверено после обновления',
                  value: stale?'—':String(confirmed),
                },
              ]}
            />
            {awaiting>0&&<p role="status">Ждём свежие heartbeat Agent и Service после отчёта Updater на {awaiting} ПК. Это не ошибка и не повод для автоматического отката.</p>}
            {differences.size > 0 && (
              <div className="toolbar settings-card">
                <strong>Версии расходятся с завершёнными назначениями на {differences.size} ПК</strong>
                <button
                  type="button"
                  className="secondary"
                  disabled={transitionBusy || m.busy}
                  onClick={() => {
                    setStationId('');
                    setFilter(mismatchLabel);
                    setTab('status');
                  }}
                >
                  Показать расхождения
                </button>
              </div>
            )}
            {data.data?.automaticStatus && (
              <p className="settings-card" role="status">
                {data.data.automaticStatus}
              </p>
            )}
            <form
              className="panel settings-form"
              onSubmit={async (e) => {
                e.preventDefault();
                if (
                  !canAssign ||
                  assignReason ||
                  !(await askConfirm('Назначить v' + v + ' для ' + ids.length + ' ПК?'))
                )
                  return;
                void m.run(async () => {
                  await writeAdmin('/releases/assign', props.session, { version: v, agentIds: ids });
                  setSelected([]);
                  data.refresh();
                  m.setNotice('Обновление назначено. Применение зависит от состояния рабочих станций.');
                });
              }}
            >
              <div className="section-heading">
                <div>
                  <h2>Назначить обновление</h2>
                  <p>Для перехода с 1.1.2 и 1.1.4 сначала замените Updater на вкладке «Переход Updater».</p>
                </div>
                <button
                  type="button"
                  className="secondary"
                  disabled={transitionBusy || m.busy}
                  onClick={() => {
                    data.refresh();
                    fleet.refresh();
                  }}
                >
                  Обновить
                </button>
              </div>
              {!data.data?.versions.length ? (
                <p role="status">
                  {data.loading
                    ? 'Загрузка версий…'
                    : data.error
                      ? 'Список версий недоступен.'
                      : 'В хранилище сервера пока нет релизов. После добавления пакета обновите список.'}
                </p>
              ) : (
                <>
                  <div className="toolbar release-version">
                    <label>
                      Версия
                      <select
                        value={v}
                        disabled={transitionBusy || m.busy || !data.data?.versions.length}
                        onChange={(e) => setVersion(e.target.value)}
                      >
                        {!v && (
                          <option value="" disabled>
                            Выберите версию
                          </option>
                        )}
                        {data.data?.versions.map((x) => (
                          <option key={x} value={x}>
                            v{x}
                          </option>
                        ))}
                      </select>
                    </label>
                    <button
                      type="button"
                      className="secondary"
                      disabled={!v || stale || m.busy || !outstanding.length || outstanding.length > 100}
                      onClick={() => setSelected(outstanding.map((s) => s.id))}
                    >
                      Выбрать ПК с устаревшей службой · {outstanding.length}
                    </button>
                    {outstanding.length > 100 && <small>Выберите до 100 станций вручную.</small>}
                  </div>
                  {blocked.length > 0 && (
                    <p role="alert">
                      Проверьте связь, версию Service и активные назначения для ПК{' '}
                      {blocked.map((s) => s.name).join(', ')}
                    </p>
                  )}
                  {version && !v && <p role="alert">Выбранный выпуск недоступен. Выберите версию заново.</p>}
                  <StationPicker
                    stations={stations}
                    selected={selected}
                    onChange={setSelected}
                    available={ready}
                    disabled={stale || transitionBusy || m.busy || !v}
                  />
                  <div className="toolbar">
                    <button disabled={!canAssign || !!assignReason}>Назначить обновление</button>
                    <BlockReason reason={assignReason} />
                  </div>
                </>
              )}
            </form>
          </div>
        )}
        {tab === 'versions' && (
          <section className="panel updater-observations">
            <div className="section-heading">
              <div>
                <h2>Фактические версии компонентов</h2>
                <p>
                  Updater наблюдается через Service независимо от Agent. Состояние журнала не означает, что
                  задача планировщика сейчас запущена.
                </p>
              </div>
            </div>
            <DataTable columns={['ПК', 'Agent', 'Service', 'Updater', 'Самообновление']}>
              {stations.map((s) => {
                const u = !fleet.error && s.serviceOnline ? s.updater : null;
                return (
                  <tr key={s.id}>
                    <td>
                      <ActionLink href={'#stations?pc=' + encodeURIComponent(s.id)}>{s.name}</ActionLink>
                      <small className="rollout-connection">{connectionEvidence(s,!!fleet.error)}</small>
                      {differences.has(s.id) && (
                        <div>
                          <strong>{mismatchLabel}</strong>
                          <br />
                          <small>{differences.get(s.id)}</small>
                        </div>
                      )}
                    </td>
                    <td>{!fleet.error && s.online ? s.snapshot?.agentVersion || '—' : '—'}<small> · {s.lastSeen?date(s.lastSeen):'нет heartbeat'}</small></td>
                    <td>{!fleet.error && s.serviceOnline ? s.serviceVersion || '—' : '—'}<small> · {s.serviceLastSeen?date(s.serviceLastSeen):'нет heartbeat'}</small></td>
                    <td>{u?.version || '—'}</td>
                    <td>
                      {u
                        ? updaterStates[u.state] || 'Не подтверждён'
                        : s.serviceOnline && !fleet.error
                          ? 'Нет данных от Service'
                          : 'Нет свежих данных'}
                      {u?.target ? ' · цель ' + u.target : ''}
                      {u && s.serviceLastSeen && <small> · {date(s.serviceLastSeen)}</small>}
                    </td>
                  </tr>
                );
              })}
            </DataTable>
            {stations.length === 0 && <p>Нет доступных станций.</p>}
          </section>
        )}
        {tab === 'updater' && (
          <UpdaterTransitionPanel
            {...props}
            stations={fleet.error ? [] : stations}
            activeIds={targets.filter((t) => active(t.state)).map((t) => t.id)}
            disabled={m.busy || !!data.error || !!fleet.error}
            onBusy={setTransitionBusy}
            onRefresh={() => {
              data.refresh();
              fleet.refresh();
            }}
          />
        )}
        {tab === 'repair' && (
          <section className="panel settings-form recovery-panel">
            <h2>Восстановление установленной версии</h2>
            <div className="recovery-body">
            <p className="recovery-intro">Восстановление подписанной установленной версии без регистрации заново.</p>
            <details className="transition-help">
              <summary>Условия восстановления</summary>
              <p>Для зарегистрированной станции с известной версией Service и подписанным выпуском. Updater проверит установленную версию, файлы и отсутствие пользовательских сеансов. Назначение действительно 30 минут до начала применения.</p>
              <p>Совместимость Updater заранее не подтверждена. Отсутствие результата не означает успешного восстановления; старые Updater не получают назначение.</p>
            </details>
            <label>
              Станция
              <select
                value={repairId}
                disabled={stale || transitionBusy || m.busy}
                onChange={(e) => {
                  setRepairId(e.target.value);
                  setAcceptRollback(false);
                  setAllowOffline(false);
                }}
              >
                <option value="">Выберите ПК</option>
                {stations.map((s) => (
                  <option
                    key={s.id}
                    value={s.id}
                    disabled={
                      !s.serviceOnline ||
                      !s.serviceVersion ||
                      !data.data?.versions.includes(s.serviceVersion) ||
                      targets.some((t) => t.id === s.id && active(t.state))
                    }
                  >
                    {s.name} · {s.serviceVersion || 'версия неизвестна'}
                    {s.online && s.serviceOnline ? '' : ' · офлайн'}
                  </option>
                ))}
              </select>
            </label>
            {repairStation && (
              <p>
                Agent: {repairStation.snapshot?.agentVersion || '—'} · Service: {repairVersion || '—'}
                {repairTarget && active(repairTarget.state) ? ' · Есть активное назначение' : ''}
              </p>
            )}
            </div>
            <div className="recovery-actions">
            {offline && (
              <label className="check-label">
                <input
                  type="checkbox"
                  checked={allowOffline}
                  disabled={transitionBusy || m.busy}
                  onChange={(e) => {
                    setAllowOffline(e.target.checked);
                    setAcceptRollback(false);
                  }}
                />{' '}
                Разрешаю восстановление при недоступном Agent. Версии могут быть историческими; исполнение
                только существующим Updater после локальных проверок.
              </label>
            )}
            <label className="check-label">
              <input
                type="checkbox"
                checked={acceptRollback}
                disabled={transitionBusy || m.busy || !canRepair}
                onChange={(e) => setAcceptRollback(e.target.checked)}
              />{' '}
              Принимаю, что при откате могут вернуться повреждённые исходные файлы.
            </label>
            <BlockReason reason={repairReason} />
            <button
              type="button"
              className="secondary"
              disabled={!!repairReason}
              onClick={() => void repair()}
            >
              Назначить восстановление
            </button>
            </div>
          </section>
        )}
        {tab === 'status' && (
          <section className="panel">
            <h3>Состояние назначений</h3>
            {data.data?.automaticStatus && <p>{data.data.automaticStatus}</p>}
            {data.data?.pilotStationId && <p role="status">{data.data.pilotStationId === 'invalid'
              ? 'Настройка пилотного ПК недействительна. Автоматическая выдача приостановлена.'
              : 'Обновление ограничено пилотной станцией · ' + (names.get(data.data.pilotStationId) || data.data.pilotStationId)}</p>}
            <p>Выберите ПК для проверки допуска сохранности. Повтор постановки в очередь не разрешает запись на защищённые диски.</p>
            <div className="toolbar">
              <StationSelect
                stations={stations}
                value={stationId}
                onChange={setStationId}
                empty="Все ПК"
                history
                disabled={stale}
              />
              <input
                aria-label="Поиск назначений"
                placeholder="Версия или статус"
                value={filter}
                onChange={(e) => setFilter(e.target.value)}
              />
            </div>
            {stationId&&<LegacyTransitionStatus {...props} id={stationId} readOnly/>}
            {stationId&&<div className="rollout-safety" role="status">
              <strong>Сохранность обновления · {names.get(stationId)||'ПК'}</strong>
              <p>{selectedSafety.error || safety?.decision.reason || (selectedSafety.loading ? 'Получаем состояние станции…' : 'Нет свежего отчёта о режиме диска.')}</p>
              {safety?.observation&&<small>Тома: {safety.observation.context.volumes.join(', ')} · наблюдение {date(safety.observation.at)}</small>}
              {safety?.decision.eventCorroborated&&<small>Автоматическая краткая сверка до {date(safety.decision.until||"")}. Будет повторена перед записью.</small>}
              {safety?.ssh&&<small>Дополнительное SSH-наблюдение {date(safety.ssh.observedAt)} · не самостоятельный допуск.</small>}
              <ActionLink href={'#stations?pc='+encodeURIComponent(stationId)+'&tab=equipment'}>Открыть карточку ПК для проверки допуска</ActionLink>
            </div>}
            <div className="toolbar">
              <button className="secondary" disabled={stale||transitionBusy||m.busy||!retries.length||retries.length>100} onClick={()=>void retry(retries)}>Повторить ошибки в выборке · {retries.length}</button>
              <small>Только коррелированные неудачные обычные назначения. Повтор не разрешает запись на защищённый диск и не запускает установку немедленно.</small>
            </div>
            <div className="account-list">
              {visibleTargets
                .map((x) => (
                  <article className="settings-card" key={x.id}>
                    <div className="section-heading">
                      <strong>
                        {names.get(x.id) || x.id} · v{x.version}
                      </strong>
                      <span>{stateLabel(x)}</span>
                    </div>
                    <small className="rollout-connection">{connectionEvidence(stationById.get(x.id),stale)}</small>
                    {stationId!==x.id&&stationById.has(x.id)&&<button type="button" className="secondary" disabled={stale||transitionBusy||m.busy} onClick={()=>{setStationId(x.id);setFilter('');}}>Проверить допуск</button>}
                    <ol className="rollout-steps" aria-label="Подтверждённые в этой попытке этапы">{evidenceSteps(x,stale).map(step=><li key={step.label} className={step.confirmed?'rollout-step-confirmed':''}>{step.confirmed?'✓':'—'} {step.label}</li>)}</ol>
                    {x.milestone==null&&<small>Этапы не подтверждены отдельным отчётом Updater (возможен старый клиент).</small>}
                    {x.state==='completed'&&<div className="rollout-postcheck"><strong>Свежие heartbeat после отчёта · v{x.version}</strong><small>Agent: {proofs.get(x.id)?.agent==='match'?'версия совпадает':proofs.get(x.id)?.agent==='different'?'версия расходится':'ожидается подтверждение'}</small><small>Service: {proofs.get(x.id)?.service==='match'?'версия совпадает':proofs.get(x.id)?.service==='different'?'версия расходится':'ожидается подтверждение'}</small></div>}
                    {['failed','rolled-back'].includes(x.state)&&<small>Этапы выше — исторические сведения. Установка нужной версии сейчас не подтверждена; {x.state==='rolled-back'?(x.rollbackVerified===true?'Подтверждена реальная попытка и восстановление прежней службы; возможен автоматический повтор по политике.':'Updater сообщил возврат файлов, но реальная запись и восстановление не подтверждены новым протоколом; автоматический счётчик не меняется.'):'проверьте причину перед повтором.'}</small>}
                    {x.repairId && (
                      <p>
                        Восстановление · <code>{x.repairId}</code>
                        {x.repairExpires ? ' · начало до ' + date(x.repairExpires) : ''}
                      </p>
                    )}
                    {hint(x) && <small>{hint(x)}</small>}
                    <p>
                      {differences.has(x.id) && 'Отчёт на момент завершения · '}
                      {x.detail} · {date(x.updated)}
                    </p>
                    {x.repairId && x.state === 'rolled-back' && (
                      <p role="alert">
                        Исходные файлы возвращены, их целостность не подтверждена. Требуется проверка
                        администратора.
                      </p>
                    )}
                    {retryAllowed(x)&&<button className="secondary" disabled={transitionBusy||m.busy} onClick={()=>void retry([x])}>Повторить только этот ПК</button>}
                    {!x.repairId&&['failed','rolled-back'].includes(x.state)&&!x.attemptConfirmed&&<small>Безопасный повтор не поддержан прежним отчётом Updater: сначала проверьте версию и состояние ПК.</small>}
                    {(['failed','rolled-back'].includes(x.state)||proofs.get(x.id)?.status==='different')&&stationById.get(x.id)?.serviceOnline&&<button className="secondary" disabled={stale||transitionBusy||m.busy} onClick={()=>{setRepairId(x.id);setAcceptRollback(false);setAllowOffline(false);setTab('repair');}}>Проверить возможность подписанного восстановления</button>}
                    {active(x.state)&&x.state !== 'applying' && (
                      <button
                        className="secondary"
                        disabled={stale||transitionBusy || m.busy}
                        onClick={async () => {
                          if (await askConfirm('Снять назначение? Уже начатая установка не прерывается.'))
                            void m.run(async () => {
                              await deleteAdmin(
                                '/releases/targets/' + encodeURIComponent(x.id),
                                props.session,
                              );
                              data.refresh();
                            });
                        }}
                      >
                        Снять назначение
                      </button>
                    )}
                  </article>
                ))}
            </div>
            {!stale && !visibleTargets.length && <p>{filter ? 'По этому запросу назначений нет.'
              : stationId ? 'Для этого ПК назначения нет. Плановая задача F5DeviceOpsUpdater запрашивает выпуск по HTTPS каждые 5 минут.'
              : 'Нет назначений.'}</p>}
          </section>
        )}
      </WorkspaceTabPanel>
    </div>
  );
}
