import { LegacyTransitionStatus } from '../hardware/HardwarePanel';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { timing } from '../../config/runtime';
import { versionParts, compareVersions } from '../../config/compatibility';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { DataTable } from '../../shared/ui/DataTable';
import { useEffect, useRef, useState } from 'react';
import { ApiError, messageOf, readAdmin, writeAdmin } from '../../shared/api/api';
import { date } from '../../shared/stations/TelemetryUi';
import './updater-transition.css';
import { StationPicker, BlockReason } from '../../shared/ui/AdminUi';

interface Status {
  updaterTransition?: {
    version: string;
    club: string | null;
    releaseFingerprint: string | null;
    filesPresent: boolean;
    sshReady: boolean;
  };
}
interface Binding {
  state: string;
  probeState?: string;
  fingerprint?: string;
  autoRefreshEnabled?: boolean;
  autoPending?: boolean;
  lastProbe?: string;
  at?: string;
}
interface Evidence {
  checkedAt: string;
  service: string;
  agentFiles: string;
  serviceFiles: string;
  interactiveLogons: string;
  updaterObservedVersion?: string | null;
}
type Row = {
  id: string;
  name: string;
  state:
    | 'pending'
    | 'checking'
    | 'ready'
    | 'current'
    | 'blocked'
    | 'applying'
    | 'replaced'
    | 'unconfirmed'
    | 'skipped';
  detail: string;
  fingerprint?: string;
  previous?: string;
  at?: string;
};
const labels: Record<Row['state'], string> = {
  pending: 'Ожидает проверки',
  checking: 'Проверяется',
  ready: 'Готов к подтверждению',
  current: 'Версия уже актуальна',
  blocked: 'Недоступен',
  applying: 'Передача / замена',
  replaced: 'Замена подтверждена',
  unconfirmed: 'Результат не подтверждён',
  skipped: 'Не запущен',
};
function older(a: string, b: string) {
  const x = versionParts(a),
    y = versionParts(b);
  return x?.[0] === 1 && y?.[0] === 1 && (compareVersions(a, b) ?? 0) < 0;
}
function fresh(at?: string) {
  const age = Date.now() - Date.parse(at || '');
  return Number.isFinite(age) && age >= -30000 && age <= 600000;
}
export function UpdaterTransitionPanel({
  stations,
  activeIds,
  disabled,
  onBusy,
  onRefresh,
  ...props
}: PageProps & {
  stations: Station[];
  activeIds: string[];
  disabled: boolean;
  onBusy: (busy: boolean) => void;
  onRefresh: () => void;
}) {
  const profile = useResource<{ personal: boolean; owner?: boolean }>('/accounts/me', props);
  const status = useResource<Status>(
    profile.data?.personal && profile.data.owner ? '/deployment/remote' : null,
    props,
    timing.poll.background,
  );
  const config = status.data?.updaterTransition;
  const [selected, setSelected] = useState<string[]>([]),
    [rows, setRows] = useState<Row[]>([]),
    [phase, setPhase] = useState<'idle' | 'check' | 'apply'>('idle'),
    [approval, setApproval] = useState(false),
    [notice, setNotice] = useState(''),
    [pickerExpanded, setPickerExpanded] = useState(true);
  const stop = useRef(false),
    mounted = useRef(true),
    running = useRef(false);
  const reviewed = useRef<{ version: string; key: string; club: string } | null>(null);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
      stop.current = true;
    };
  }, []);
  const owner = profile.data?.personal === true && profile.data.owner === true && !profile.error;
  const eligible = stations.filter(
    (s) => s.serviceOnline && s.club.toLowerCase() === config?.club?.toLowerCase() && !activeIds.includes(s.id),
  );
  const clubStations = stations.filter(s => s.club.toLowerCase() === config?.club?.toLowerCase());
  const serviceOffline = clubStations.filter(s => !s.serviceOnline).length;
  const activeAssignments = clubStations.filter(s => s.serviceOnline && activeIds.includes(s.id)).length;
  const chosen = eligible.filter((s) => selected.includes(s.id));
  const complete = chosen.length > 0 && chosen.length === selected.length;
  const ready =
    !!config?.version &&
    !!config.club &&
    !!config.releaseFingerprint &&
    config.filesPresent &&
    config.sshReady &&
    !status.error &&
    owner &&
    !disabled;
  const matches =
    !!reviewed.current &&
    reviewed.current.version === config?.version &&
    reviewed.current.key === config?.releaseFingerprint &&
    reviewed.current.club === config?.club;
  const candidates = rows.filter((r) => r.state === 'ready');
  const canApply =
    ready &&
    complete &&
    matches &&
    candidates.length > 0 &&
    candidates.every((r) => fresh(r.at) && eligible.some((s) => s.id === r.id)) &&
    rows.every((r) => r.state === 'ready' || r.state === 'current');
  const readinessReason = disabled
    ? 'Другая операция или данные сервера недоступны.'
    : status.error
      ? 'Не удалось получить предпосылки.'
      : !config?.version
        ? 'Целевая версия неизвестна.'
        : !config.club
          ? 'Клуб не настроен.'
          : !config.releaseFingerprint
            ? 'Не настроен ключ выпуска.'
            : !config.filesPresent
              ? 'Нет подходящего подписанного комплекта перехода. Проверьте подготовку Server или явно размещённый SSH-комплект.'
              : !config.sshReady
                ? 'SSH сервера не готов.'
                : !eligible.length
                  ? 'Нет станций для предварительной проверки.'
                  : !chosen.length
                  ? 'Выберите доступные ПК.'
                  : null;
  const applyReason =
    readinessReason ||
    (!rows.length
      ? 'Сначала проверьте выбранные ПК.'
      : !matches
        ? 'Предпосылки изменились. Повторите проверку.'
        : rows.some((r) => r.state !== 'ready' && r.state !== 'current')
          ? 'Не все выбранные ПК прошли проверку.'
          : !candidates.length
            ? 'Нет ПК, которым требуется замена.'
            : !candidates.every((r) => fresh(r.at) && eligible.some((s) => s.id === r.id))
              ? 'Проверка устарела или станция больше не готова.'
              : !approval
                ? 'Подтвердите окно обслуживания.'
                : null);
  const update = (id: string, patch: Partial<Row>) => {
    if (mounted.current) setRows((old) => old.map((r) => (r.id === id ? { ...r, ...patch } : r)));
  };
  function finish() {
    running.current = false;
    if (mounted.current) {
      setPhase('idle');
      onBusy(false);
      onRefresh();
    }
  }
  function failure(e: unknown) {
    if (e instanceof ApiError && e.status === 401) props.onExpire();
    return messageOf(e);
  }
  async function check() {
    if (!ready || running.current || !config?.club || !config.releaseFingerprint || !complete) return;
    running.current = true;
    stop.current = false;
    setApproval(false);
    setNotice('');
    setPhase('check');
    onBusy(true);
    reviewed.current = { version: config.version, key: config.releaseFingerprint, club: config.club };
    const list = chosen.map((s) => ({ id: s.id, name: s.name, state: 'pending' as const, detail: '' }));
    setRows(list);
    try {
      for (const row of list) {
        if (stop.current) {
          update(row.id, { state: 'skipped', detail: 'Остановлено оператором' });
          continue;
        }
        update(row.id, { state: 'checking' });
        try {
          const path = '/agents/' + encodeURIComponent(row.id) + '/ssh-candidate';
          const b = await readAdmin<Binding>(path, props.session);
          if (b.state !== 'candidate' || !b.fingerprint)
            throw new Error('SSH-привязка не подтверждена. Проверьте адрес и ключ в карточке станции.');
          if (!fresh(b.at))
            throw new Error('Отчёт SSH службы старше 10 минут или отсутствует. Проверьте версию и связь Service.');
          if (b.probeState !== 'verified' || !fresh(b.lastProbe)) {
            if (b.probeState === 'checking' || b.autoPending)
              throw new Error('Проверка SSH-входа в очереди или выполняется. Обновите статус после её завершения.');
            if (b.probeState === 'verified' && b.autoRefreshEnabled)
              throw new Error('Истёк срок проверки входа. Проверьте состояние очереди SSH в карточке станции.');
            throw new Error('Откройте «Оборудование → Подготовка» и нажмите «Проверить SSH-подключение».');
          }
          if (stop.current) {
            update(row.id, { state: 'skipped', detail: 'Остановлено оператором' });
            continue;
          }
          const e = await writeAdmin<Evidence>(path + '/diagnose', props.session, {
            confirm: true,
            fingerprint: b.fingerprint,
          });
          if (
            !fresh(e.checkedAt) ||
            e.service !== 'running' ||
            e.agentFiles !== 'present' ||
            e.serviceFiles !== 'present' ||
            !e.updaterObservedVersion
          )
            throw new Error('Исходная установка не подтверждена');
          if (e.updaterObservedVersion === config.version) {
            update(row.id, {
              state: 'current',
              detail: 'Версия прочитана через SSH',
              previous: e.updaterObservedVersion,
              at: e.checkedAt,
            });
            continue;
          }
          if (!older(e.updaterObservedVersion, config.version))
            throw new Error('Не поддерживается переход с ' + e.updaterObservedVersion);
          const policy = await readAdmin<{ persistence?: { decision?: { state: string; allowed: boolean; reason: string } } }>(
            '/station-compatibility/' + encodeURIComponent(row.id) + '/policy', props.session,
          );
          const permit = policy.persistence?.decision;
          if (!permit?.allowed || permit.state !== 'ordinary-declared')
            throw new Error(permit?.allowed || !permit?.reason
              ? 'Для SSH-замены нужен подтверждённый обычный диск. Проверьте режим в карточке ПК.'
              : permit.reason);
          if (e.interactiveLogons !== 'not-observed')
            throw new Error('Интерактивные сеансы присутствуют или не проверены');
          update(row.id, {
            state: 'ready',
            detail: 'SSH и исходная версия проверены; подпись комплекта проверит Server при доставке',
            fingerprint: b.fingerprint,
            previous: e.updaterObservedVersion,
            at: e.checkedAt,
          });
        } catch (e) {
          update(row.id, { state: 'blocked', detail: failure(e) });
        }
      }
      if (mounted.current) {
        setPickerExpanded(false);
        setNotice(
          'Проверка завершена. Наличие файлов на сервере не подтверждает их подпись. Перед заменой Server повторит проверки.',
        );
      }
    } finally {
      finish();
    }
  }
  async function apply() {
    if (!canApply || !approval || running.current || !config?.releaseFingerprint) return;
    if (
      !(await askConfirm(
        'Заменить Updater на ' +
          candidates.length +
          ' ПК последовательно? При первой ошибке очередь остановится.',
      ))
    )
      return;
    running.current = true;
    stop.current = false;
    setApproval(false);
    setNotice('');
    setPhase('apply');
    onBusy(true);
    try {
      for (const row of candidates) {
        if (stop.current) {
          update(row.id, { state: 'skipped', detail: 'Не запускался' });
          continue;
        }
        update(row.id, { state: 'applying', detail: 'Сервер проверяет подпись, станцию и выполняет замену' });
        try {
          const r = await writeAdmin<{ state: string; version: string }>(
            '/agents/' + encodeURIComponent(row.id) + '/updater-transition',
            props.session,
            {
              confirm: true,
              fingerprint: row.fingerprint,
              previous: row.previous,
              releaseFingerprint: config.releaseFingerprint,
            },
          );
          if (r?.state !== 'replaced' || r.version !== config.version)
            throw new Error('Нет подтверждения версии');
          update(row.id, { state: 'replaced', detail: 'Подтверждена версия ' + r.version });
        } catch (e) {
          stop.current = true;
          update(row.id, {
            state: 'unconfirmed',
            detail: failure(e) + ' · не повторять без новой диагностики',
          });
        }
      }
      if (mounted.current)
        setNotice(
          stop.current
            ? 'Очередь остановлена. Проверьте неподтверждённую станцию перед повторным запуском.'
            : 'Последовательность завершена. Agent и Service обновляются отдельным назначением.',
        );
    } finally {
      reviewed.current = null;
      finish();
    }
  }
  if (!owner) return null;
  return (
    <section className="panel settings-form updater-transition">
      <div className="section-heading">
        <div>
          <h2>Переход Updater через SSH</h2>
          <p>Ручная замена только Updater без повторной регистрации.</p>
        </div>
        <button
          type="button"
          className="secondary"
          disabled={phase !== 'idle'}
          onClick={() => {
            status.refresh();
            onRefresh();
          }}
        >
          Проверить предпосылки
        </button>
      </div>
      <dl className="transition-summary">
        <div><dt>Целевая версия</dt><dd>{config?.version || '—'}</dd></div>
        <div><dt>Комплект</dt><dd data-state={config?.filesPresent?'ready':'unknown'}>{config?.filesPresent?'Манифест проверен':'Не подтверждён'}</dd></div>
        <div><dt>SSH сервера</dt><dd data-state={config?.sshReady?'ready':'unknown'}>{config?.sshReady?'Настроен':'Не готов'}</dd></div>
        <div><dt>Проверено / заменено</dt><dd>{rows.filter(r=>r.state==='ready'||r.state==='current'||r.state==='replaced').length} / {rows.filter(r=>r.state==='replaced').length}</dd></div>
      </dl>
      <div className="transition-body">
      {status.error && <p role="alert">{status.error}</p>}
      <details className="transition-help">
        <summary>Условия и сведения о комплекте</summary>
        <p>Клуб: {config?.club || '—'} · отпечаток ключа выпуска: <code className="break-code">{config?.releaseFingerprint || 'Не настроен'}</code></p>
        <p>Только личная учётная запись владельца. Доступны станции с работающим Service и без активного назначения. Свежий SSH и отсутствие интерактивного входа проверяются отдельно. Полный архив проверяется перед каждой передачей; наличие подписанного манифеста не подтверждает доставку. Не закрывайте страницу до завершения; при переходе из раздела дальнейшие операции не начнутся.</p>
      </details>
      {!eligible.length && !rows.length && phase==='idle' && <div className="transition-empty" role="status">
        <strong>{status.loading&&!config?'Чтение предпосылок…':'Нет станций для предварительной проверки'}</strong>
        {config?.club && <p>ПК клуба: {clubStations.length} · Service не в сети: {serviceOffline} · есть активное назначение: {activeAssignments}.</p>}
        <p>{!ready?readinessReason:clubStations.length?'Дождитесь связи Service и окончания активных назначений.':'Нет зарегистрированных ПК для настроенного клуба.'}</p>
      </div>}
      {(eligible.length>0 || selected.length>0 || rows.length>0 || phase!=='idle') && <>
      <details className="transition-stations" open={pickerExpanded} onToggle={e=>setPickerExpanded(e.currentTarget.open)}>
      <summary>Выбор станций · {selected.length} выбрано / {eligible.length} доступно</summary>
      <StationPicker
        stations={eligible}
        selected={selected}
        max={30}
        disabled={!ready || phase !== 'idle'}
        onChange={(ids) => {
          setSelected(ids);
          setPickerExpanded(true);
          setRows([]);
          reviewed.current = null;
          setApproval(false);
          setNotice('');
        }}
      />
      </details>
      {selected.length===1 && <LegacyTransitionStatus {...props} id={selected[0]} readOnly/>}
      {phase === 'idle' && <BlockReason reason={readinessReason} />}
      <div className="toolbar">
        <button type="button" disabled={!ready || phase !== 'idle' || !complete} onClick={() => void check()}>
          Проверить выбранные ПК
        </button>
        {phase !== 'idle' && (
          <button
            type="button"
            className="secondary"
            onClick={() => {
              stop.current = true;
              setNotice('Остановка после текущей операции. Уже начатая замена не прерывается.');
            }}
          >
            Остановить очередь
          </button>
        )}
      </div>
      {rows.length > 0 && (
        <DataTable listOnly columns={['ПК', 'Updater', 'Состояние', 'Подробности']}>
          {rows.map((r) => (
            <tr key={r.id}>
              <td>{r.name}</td>
              <td>{r.previous || '—'}</td>
              <td>{labels[r.state]}</td>
              <td>
                {r.detail}
                {r.at && <small> · {date(r.at)}</small>}
              </td>
            </tr>
          ))}
        </DataTable>
      )}
      {rows.length > 0 && phase === 'idle' && (
        <p>
          Для запуска все выбранные ПК должны пройти проверку либо уже иметь целевую версию. Измените выбор и
          проверьте снова, если есть недоступные ПК.
        </p>
      )}
      {rows.length>0 && candidates.length===0 && phase==='idle' && <BlockReason reason={applyReason===readinessReason?null:applyReason} />}
      </>}
      {notice && <p role="status">{notice}</p>}
      </div>
      {(rows.length>0 && candidates.length>0 || phase==='apply') && <div className="transition-apply">
      <label className="check-label transition-consent">
        <input
          type="checkbox"
          checked={approval}
          disabled={!canApply || phase !== 'idle'}
          onChange={(e) => setApproval(e.target.checked)}
        />
        <span>Подтверждаю замену только Updater в свободное окно обслуживания.</span>
      </label>
      {phase === 'idle' && <BlockReason reason={applyReason === readinessReason ? null : applyReason} />}
      <button
        type="button"
        disabled={!canApply || !approval || phase !== 'idle'}
        onClick={() => void apply()}
      >
        Запустить последовательную замену
      </button>
      </div>}
    </section>
  );
}
