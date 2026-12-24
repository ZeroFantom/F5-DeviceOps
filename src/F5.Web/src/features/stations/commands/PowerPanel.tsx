import { commandId } from '../../../config/commands.ts';
import { submitBatch } from './batch';
import { useResource, type PageProps } from '../../../shared/hooks/useResource';
import { timing } from '../../../config/runtime';
import { minimum, supportsVersion } from '../../../config/compatibility';
import { askConfirm } from '../../../shared/ui/ActionDialog';
import { useState } from 'react';
import { Cpu, Power, RotateCw } from 'lucide-react';
import { writeAdmin, ApiError, messageOf } from '../../../shared/api/api';
import { date } from '../../../shared/stations/TelemetryUi';
import { Pagination } from '../../../shared/ui/Pagination';
import { SelectField, choices } from '../../../shared/ui/WorkspaceUi';
import './PowerPanel.css';

interface Operation {
  id: string;
  at: string;
  action: string;
  origin: string;
  actor: string;
  reason: string;
  state: string;
}
interface Power {
  automaticConsole?: boolean;
  firmwareReady?: boolean;
  amtConfigured?: boolean;
  amtState?: string;
  amtActions?: string[];
  dashConfigured?: boolean;
  dashState?: string;
  dashActions?: string[];
  redfishConfigured?: boolean;
  redfishState?: string;
  redfishActions?: string[];
  ipmiConfigured?: boolean;
  ipmiState?: string;
  ipmiActions?: string[];
  wolConfigured: boolean;
  wolReady: boolean;
  atxConfigured: boolean;
  atxState: string;
  history: Operation[];
}
interface PowerStation {
  id: string;
  name: string;
  serviceOnline: boolean;
  serviceVersion: string | null;
  firmwareRestartReady?: boolean;
  jobs: { id: string; state: string; progress?: string; result?: string }[];
}
const controllerNames: Record<string, string> = {
  wake: 'Wake-on-LAN',
  atx: 'ATX',
  amt: 'Intel AMT',
  dash: 'AMD DASH',
  redfish: 'Redfish',
  ipmi: 'IPMI',
};
const commandNames: Record<string, string> = {
  wake: 'Пробудить',
  on: 'Включить',
  off: 'Принудительно выключить',
  'off-hard': 'Принудительно выключить',
  reset: 'Аппаратный сброс',
};
const statusNames: Record<string, string> = {
  'packet-sent': 'Пакет отправлен',
  'controller-acknowledged': 'Команда принята',
  dispatching: 'Отправка начата',
  uncertain: 'Итог неизвестен',
  busy: 'Занят',
  unavailable: 'Нет ответа',
  unknown: 'Неизвестно',
  on: 'Включён',
  sleep: 'Сон',
  hibernate: 'Гибернация',
  off: 'Выключен',
  'off-hard': 'Выключен',
  'off-soft': 'Завершил работу',
  'powering-on': 'Включается',
  'powering-off': 'Выключается',
};
const jobs: Record<string, string> = {
  queued: 'В очереди',
  delivered: 'Передано службе',
  completed: 'Windows снова запущена',
  failed: 'Ошибка перезагрузки',
  declined: 'Перезагрузка отклонена',
  cancelled: 'Задание отменено',
  expired: 'Истекло время ожидания',
  busy: 'ПК выполняет другое задание',
  'service-offline': 'Служба F5 не на связи',
  'old-service': 'Обновите службу F5',
  'firmware-unavailable': 'Служба не подтвердила UEFI',
  'not-ready': 'Станция пока не готова',
  'not-found': 'ПК больше не зарегистрирован',
};
export const restartModes = choices([
  ['ask', 'Запросить согласие'],
  ['urgent', 'Предупредить'],
  ['silent', 'Без уведомления'],
]);
export function restartWarning(mode: string) {
  if (mode === 'silent') return 'Гость не получит уведомление. Несохранённые данные могут быть потеряны.';
  if (mode === 'urgent')
    return 'Срочная перезагрузка без согласия гостя. Если предупреждение не дойдёт, ПК всё равно перезагрузится.';
  return 'У вошедшего пользователя будет 30 секунд на подтверждение. Без ответа запрос отменится.';
}
export function restartIssue(pc: PowerStation, firmware: boolean, mode: string) {
  if (!pc.serviceOnline) return 'Служба F5 не на связи';
  if (mode === 'silent' && pc.serviceVersion) {
    if (!supportsVersion(pc.serviceVersion, minimum.silentRestart, true))
      return 'Для тихой перезагрузки нужна служба F5 версии ' + minimum.silentRestart + ' или новее';
  }
  if (firmware && !pc.firmwareRestartReady) return 'Служба F5 не подтвердила режим UEFI';
  return null;
}
function actionLabel(key: string) {
  const [group, ...parts] = key.split('-');
  const label = commandNames[parts.join('-') || key];
  return controllerNames[group] && label ? controllerNames[group] + ' · ' + label : key;
}
function channels(p: Power) {
  const rows: { key: string; status: string; actions: string[] }[] = [];
  if (p.wolConfigured)
    rows.push({
      key: 'wake',
      status: p.wolReady ? 'Маршрут доступен' : 'Нет маршрута',
      actions: p.wolReady ? ['wake'] : [],
    });
  if (p.atxConfigured && !p.automaticConsole) {
    rows.push({
      key: 'atx',
      status: statusNames[p.atxState] || 'Нет данных',
      actions: p.atxState === 'off' ? ['atx-on'] : p.atxState === 'on' ? ['atx-reset', 'atx-off-hard'] : [],
    });
  }
  for (const key of ['amt', 'dash', 'redfish', 'ipmi'] as const) {
    if (!p[`${key}Configured`]) continue;
    const actions = (p[`${key}Actions`] || []).filter((k) =>
      ['on', 'off', 'reset'].some((a) => k === key + '-' + a),
    );
    rows.push({ key, status: statusNames[p[`${key}State`] || ''] || 'Нет данных', actions });
  }
  return rows;
}
function Reason({
  label,
  value,
  onChange,
  disabled,
}: {
  label: string;
  value: string;
  onChange: (v: string) => void;
  disabled: boolean;
}) {
  return (
    <label className="power-reason">
      <span className="ui-field-label">{label}</span>
      <input
        required
        maxLength={200}
        disabled={disabled}
        value={value}
        placeholder="Укажите причину"
        onChange={(e) => onChange(e.target.value)}
      />
    </label>
  );
}
function PowerHistory({ items }: { items: Operation[] }) {
  const [page, setPage] = useState(0),
    size = 8,
    offset = Math.min(page, Math.max(0, Math.ceil(items.length / size) - 1)) * size;
  if (!items.length) return null;
  return (
    <details className="power-history">
      <summary>Журнал питания · {items.length}</summary>
      {items
        .slice()
        .reverse()
        .slice(offset, offset + size)
        .map((o) => (
          <div key={o.id}>
            <time dateTime={o.at}>{date(o.at)}</time>
            <strong>{actionLabel(o.action)}</strong>
            <span>{statusNames[o.state] || o.state}</span>
            <small>
              {o.actor} · {o.origin} · {o.reason}
            </small>
          </div>
        ))}
      {items.length > size && (
        <Pagination total={items.length} size={size} page={page} onPage={setPage} label="Журнал питания" />
      )}
    </details>
  );
}
export function PowerPanel(props: PageProps & { pc: PowerStation; fresh: boolean; refresh: () => void }) {
  const { pc, fresh } = props;
  const path = '/agents/' + encodeURIComponent(pc.id) + '/power-control',
    r = useResource<Power>(path, props, timing.poll.fleet);
  const s = r.error ? null : r.data;
  const [mode, setMode] = useState('ask'),
    [restartReason, setRestartReason] = useState('');
  const [selected, setSelected] = useState(''),
    [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false),
    [error, setError] = useState(''),
    [notice, setNotice] = useState(''),
    [jobId, setJobId] = useState('');
  const job = jobId ? pc.jobs.find((j) => j.id === jobId) : null;
  const pending = pc.jobs.some((j) => j.state === 'queued' || j.state === 'delivered');
  const controls = s ? channels(s) : [],
    actions = controls.flatMap((row) => row.actions);
  const hardwareAction = actions.includes(selected)
    ? selected
    : !selected && actions.length === 1 && actions[0] === 'wake'
      ? 'wake'
      : '';
  const firmware = pc.firmwareRestartReady ?? s?.firmwareReady;
  const issue = !fresh
    ? 'Ожидаем свежие данные о ПК'
    : pending
      ? 'ПК выполняет задание'
      : restartIssue(pc, false, mode);
  const firmwareIssue = restartIssue({ ...pc, firmwareRestartReady: firmware }, true, mode);
  const cannotRestart = busy || !!issue || (mode !== 'ask' && !restartReason.trim());
  function start() {
    setBusy(true);
    setError('');
    setNotice('');
    setJobId('');
  }
  function fail(e: unknown) {
    if (e instanceof ApiError && e.status === 401) props.onExpire();
    else setError(messageOf(e) + (e instanceof ApiError ? '' : ' · Проверьте историю перед повтором.'));
  }
  async function restart(bios: boolean) {
    if (cannotRestart || (bios && firmwareIssue)) return;
    const title = bios ? 'Перезагрузить в BIOS / UEFI?' : 'Перезагрузить Windows?';
    const warning = bios
      ? '\nНастройки откроются на мониторе ПК. Для выхода из UEFI потребуется клавиатура на месте.'
      : '';
    if (!(await askConfirm(pc.name + ' · ' + title + '\n' + restartWarning(mode) + warning))) return;
    start();
    try {
      // The service validates UEFI locally. A hardware console is not required for this Windows job.
      const rows = await submitBatch(props.session, {
        agentIds: [pc.id],
        kind: bios ? commandId.RestartFirmware : commandId.RestartPc,
        confirmRestart: true,
        urgentRestart: mode === 'urgent',
        silentRestart: mode === 'silent',
        restartReason: mode === 'ask' ? null : restartReason.trim(),
      });
      const row = rows?.[0];
      if (rows?.length !== 1 || row?.id !== pc.id) throw Error('Не удалось подтвердить ответ сервера');
      if (row.status !== 'queued') {
        setError(jobs[row.status] || 'Сервер отклонил перезагрузку');
        return;
      }
      setJobId(row.jobId || '');
      setNotice('Перезагрузка в очереди');
      setMode('ask');
      setRestartReason('');
    } catch (e) {
      fail(e);
    } finally {
      setBusy(false);
      props.refresh();
    }
  }
  async function run() {
    const why = reason.trim();
    if (busy || !why || !hardwareAction) return;
    const risk =
      hardwareAction.endsWith('-on') || hardwareAction === 'wake'
        ? 'Выполнить один раз?'
        : 'Аварийное действие прервёт работу гостя. Несохранённые данные могут быть потеряны.';
    if (!(await askConfirm(pc.name + ' · ' + actionLabel(hardwareAction) + '?\n' + risk))) return;
    start();
    try {
      const requestId = Array.from(crypto.getRandomValues(new Uint8Array(16)), (x) =>
        x.toString(16).padStart(2, '0'),
      ).join('');
      const o = await writeAdmin<Operation>(path, props.session, {
        requestId,
        action: hardwareAction,
        reason: why,
        confirmed: true,
      });
      setNotice((statusNames[o.state] || o.state) + ' · Проверьте состояние ПК.');
      setReason('');
      setSelected('');
    } catch (e) {
      fail(e);
    } finally {
      setBusy(false);
      r.refresh();
    }
  }
  return (
    <section className="settings-card power-panel" aria-label="Управление питанием">
      <header>
        <span className="surface-icon">
          <Power size={19} aria-hidden="true" />
        </span>
        <h3>Перезагрузка</h3>
        <span className="power-status" data-ready={fresh && pc.serviceOnline}>
          {!fresh ? 'Нет данных' : pc.serviceOnline ? 'Служба на связи' : 'Служба недоступна'}
        </span>
      </header>
      <div className="power-row">
        <SelectField
          label="Уведомление гостя"
          value={mode}
          onChange={setMode}
          disabled={busy}
          options={restartModes}
        />
        {mode !== 'ask' && (
          <Reason
            label="Причина перезагрузки"
            value={restartReason}
            onChange={setRestartReason}
            disabled={busy}
          />
        )}
        <div className="power-buttons">
          <button type="button" disabled={cannotRestart} onClick={() => void restart(false)}>
            <RotateCw size={16} aria-hidden="true" />
            Перезагрузить Windows
          </button>
          <button
            type="button"
            className="secondary"
            disabled={cannotRestart || !!firmwareIssue}
            onClick={() => void restart(true)}
          >
            <Cpu size={16} aria-hidden="true" />
            Перезагрузить в BIOS
          </button>
        </div>
      </div>
      <small>
        {issue ||
          firmwareIssue ||
          'Настройки BIOS откроются на экране ПК. Для выхода нужна клавиатура на месте.'}
      </small>
      {controls.length > 0 && (
        <div className="power-hardware">
          <div className="power-statuses">
            {controls.map((c) => (
              <span key={c.key}>
                <b>{controllerNames[c.key]}</b>
                {c.status}
              </span>
            ))}
          </div>
          {actions.length > 0 ? (
            <div className="power-row">
              <SelectField
                label="Аппаратная команда"
                value={hardwareAction}
                onChange={setSelected}
                disabled={busy}
                options={[
                  { value: '', label: 'Выберите действие' },
                  ...actions.map((value) => ({ value, label: actionLabel(value) })),
                ]}
              />
              <Reason label="Причина операции" value={reason} onChange={setReason} disabled={busy} />
              <button
                type="button"
                className="secondary"
                disabled={busy || !hardwareAction || !reason.trim()}
                onClick={() => void run()}
              >
                Выполнить
              </button>
            </div>
          ) : (
            <small>Нет доступных команд. Проверьте связь и разрешения контроллера.</small>
          )}
        </div>
      )}
      {r.error && <small role="alert">Нет данных аппаратного управления · {r.error}</small>}
      {error && <p role="alert">{error}</p>}
      {notice && (
        <p role="status">
          {job
            ? (jobs[job.state] || job.state) +
              (job.result || job.progress ? ' · ' + (job.result || job.progress) : '')
            : notice}
        </p>
      )}
      {s && <PowerHistory items={s.history} />}
    </section>
  );
}
