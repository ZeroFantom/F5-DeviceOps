import type { Asset } from '../../hardware/peripherals/PeripheralAssetsPanel';
import { commandId } from '../../../config/commands.ts';
import { submitBatch } from '../commands/batch';
import { useMutation } from '../../../shared/hooks/useMutation';
import { type PageProps } from '../../../shared/hooks/useResource';
import { type Station } from '../../../shared/stations/types';
import { panelVersion } from '../../../config/compatibility';
import { releaseVersion } from '../../../config/release';
import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { Download, Keyboard, PackageCheck, Palette, RotateCcw, ScanLine } from 'lucide-react';
import { UcalPackage, elfInstance, isElf, missingElfInstance } from './UcalPackage';
import { askConfirm } from '../../../shared/ui/ActionDialog';
import { Feedback } from '../../../shared/ui/AdminUi';
import { date } from '../../../shared/stations/TelemetryUi';
import { linuxMode } from '../../../shared/stations/LinuxStation';
import {
  matchesPassport,
  recentObservation,
  ucalKeyboard,
  type Observation,
} from '../../hardware/peripherals/PeripheralPresencePanel';

const tasks = [
  {
    kind: commandId.UpdateKeyboardCheck,
    icon: ScanLine,
    label: 'Проверить клавиатуру',
    detail: 'Определить модель UCAL или ELF по USB и проверить программу Redragon и её профиль по SHA-256.',
  },
  {
    kind: commandId.UpdateKeyboardCache,
    icon: Download,
    label: 'Загрузить в кэш',
    detail: 'Архив Redragon для UCAL или ELF K649 и подходящий драйвер Windows Update. Без установки.',
  },
] as const;
const install = commandId.UpdateKeyboardInstall;
const coloring = (kind: string) => kind === commandId.RgbKeyboard || kind === commandId.RgbKeyboardPersist;
type Kind =
  | (typeof tasks)[number]['kind']
  | typeof install
  | typeof commandId.RgbKeyboard
  | typeof commandId.RgbKeyboardPersist
  | typeof commandId.RgbKeyboardRestore;
const lighting = (kind: string) => coloring(kind) || kind === commandId.RgbKeyboardRestore;
interface Job {
  id: string;
  kind: string;
  state: string;
  created: string;
  updated?: string | null;
  progress?: string | null;
  result?: string | null;
  cancelRequested?: boolean;
  color?: string | null;
}
export interface KeyboardStation extends Station {
  serviceVersion?: string | null;
  serverHost?: boolean;
  remoteCommands?: boolean;
  appsStatus?: string | null;
  jobs: Job[];
  snapshot?: { agentVersion?: string | null; os?: string; inventoryError?: string | null; elfInstance?: string | null } | null;
}
const labels: Record<string, string> = {
  queued: 'В очереди',
  delivered: 'Выполняется',
  completed: 'Завершено',
  failed: 'Ошибка',
  cancelled: 'Отменено',
  declined: 'Отклонено',
  expired: 'Истекло время',
  busy: 'ПК занят',
  offline: 'ПК не в сети',
  'service-offline': 'Служба не в сети',
  'old-service': 'Обновите службу Windows',
  'old-agent': 'Обновите агент Windows',
  'not-ready': 'Команда недоступна',
  'not-found': 'ПК не найден',
  'admin-required': 'Нужен администратор',
};
const active = (job: Job) => job.state === 'queued' || job.state === 'delivered';
function JobStatus({ job, fresh }: { job: Job; fresh: boolean }) {
  const running = active(job);
  const action =
    job.kind === commandId.RgbKeyboardRestore
      ? 'Возврат эффекта · '
      : coloring(job.kind)
        ? (job.kind === commandId.RgbKeyboardPersist ? 'Цвет в F5' : 'Временный цвет') +
          (job.color ? ' ' + job.color : '') +
          ' · '
        : '';
  const status = running && job.cancelRequested ? 'Запрошена отмена' : labels[job.state] || job.state;
  const tone = running ? 'attention' : job.state === 'failed' ? 'urgent' : undefined;
  return (
    <div className="hw-keyboard-status">
      <div className="hw-heading">
        <span className="monitor-status" data-tone={fresh ? tone : undefined}>
          {!fresh ? 'Последние данные · ' : ''}
          {action}
          {status}
        </span>
        <small>{date(job.updated || job.created)}</small>
      </div>
      {running && fresh && <progress aria-label={status} />}
      <span>{running ? job.progress || 'Ожидаем ответ ПК' : job.result || 'ПК не передал подробности.'}</span>
    </div>
  );
}
export function KeyboardTasks({
  station,
  observation,
  assets,
  stale,
  refresh,
  ...props
}: PageProps & { station: KeyboardStation; observation: Observation; assets: Asset[] | null; stale: boolean; refresh: () => void }) {
  const m = useMutation(props);
  const [waiting, setWaiting] = useState<{ id: string; kind: Kind } | null>(null);
  const [color, setColor] = useState('#AC9BFF');
  const valid = /^#[0-9A-F]{6}$/.test(color);
  const { id, name, serviceOnline, serviceVersion, jobs = [] } = station;
  const release = panelVersion();
  const busy = !!waiting || jobs.some(active);
  const other = jobs.some(
    (j) => active(j) && j.kind !== install && !lighting(j.kind) && !tasks.some((t) => t.kind === j.kind),
  );
  const reason = stale
    ? 'Нет свежих данных о ПК.'
    : !release
      ? 'Версия панели не определена.'
      : other
        ? 'На ПК уже выполняется другое задание.'
        : '';
  const serviceIssue = !serviceOnline
    ? 'Служба Windows не в сети.'
    : serviceVersion !== release
      ? 'Для проверки и загрузки нужна служба Windows ' + release + '.'
      : '';
  const agentIssue = !station.online
    ? 'Агент не в сети.'
    : station.snapshot?.agentVersion !== release
      ? 'Для подсветки нужен агент Windows ' + release + '.'
      : !station.policyRgbReady
        ? 'Агент не принимает команды подсветки. Проверьте разрешение удалённых команд.'
        : '';
  // A passport or a prior successful task is never proof of a keyboard connected now.
  const keys = recentObservation(observation)
    ? observation.data?.devices.filter((d) => d.kind === 'keyboard')
    : null;
  const records = keys?.length === 1 && assets ? assets.filter(a => matchesPassport(id, keys[0], a)) : [];
  const passport = records.length === 1 ? records[0] : null;
  const model = keys?.length === 1 && keys[0].errorCode === 0 && ucalKeyboard(keys[0]) ? keys[0].name : null;
  const elf = keys?.length === 1 && keys[0].errorCode === 0 && isElf(keys[0].name);
  const instance = elf ? elfInstance(station.snapshot?.elfInstance) : null;
  const softwareModel = elf ? keys[0].name : model;
  const product = elf ? 'Redragon ELF 1.6.6' : 'Redragon 2.0';
  const modelIssue = !keys
    ? 'Ожидаем свежий список USB-устройств.'
    : keys.length > 1
      ? 'Подключено несколько клавиатур. Оставьте одну.'
      : !model
        ? 'Нужна исправная Redragon K673RGB-PRO или PRO-MAX по USB с подтверждённым кодом HID.'
        : '';
  const blocked = !!reason || busy || !!linuxMode(station);
  const canService = !blocked && !serviceIssue,
    canRestore = !blocked && !agentIssue,
    canApply = canRestore && !!model && valid;
  const installIssue = station.serverHost
    ? 'На сервере установка недоступна.'
    : !station.online
      ? 'Для установки нужен агент в сети.'
      : release !== releaseVersion || serviceVersion !== release || station.snapshot?.agentVersion !== release
        ? 'Для установки нужны агент и служба Windows версии ' + releaseVersion + '.'
        : !station.remoteCommands
          ? 'Для установки нужно разрешение на удалённые команды.'
          : station.appsStatus !== 'ready'
            ? 'Для установки нужен свободный ПК с доступным рабочим столом.'
            : station.snapshot.inventoryError
              ? 'Дождитесь успешной проверки оборудования.'
              : elf && !instance ? missingElfInstance : '';
  const device =
    softwareModel && keys?.[0].instance && /^[a-f0-9]{64}$/.test(keys[0].instance) ? keys[0].instance : null;
  // A draft for the next explicit Apply action, never a claim about the stored device profile.
  const supportsPersist = release === releaseVersion && station.snapshot?.agentVersion === release && !!model;
  const [temporary, setTemporary] = useState(false);
  const persist = supportsPersist && !temporary;
  useLayoutEffect(() => setTemporary(false), [id, model, device, supportsPersist, props.session.token]);
  const installScope = canService && !installIssue && device ? JSON.stringify([id, device, softwareModel, instance]) : null;
  const [approved, setApproved] = useState(false);
  const installGeneration = useRef(0);
  useLayoutEffect(() => {
    setApproved(false);
    return () => {
      installGeneration.current++;
    };
  }, [installScope, props.session]);
  // A fleet update can arrive while the confirmation dialog is open.
  const serviceReady = useRef(false);
  useLayoutEffect(() => {
    serviceReady.current = canService;
    return () => {
      serviceReady.current = false;
    };
  }, [canService, id]);
  useEffect(() => {
    if (waiting && jobs.some((j) => j.id === waiting.id && j.kind === waiting.kind)) setWaiting(null);
  }, [waiting, jobs]);
  async function send(kind: Kind) {
    if (
      coloring(kind)
        ? !canApply || !recentObservation(observation)
        : kind === commandId.RgbKeyboardRestore
          ? !canRestore
          : !canService
    )
      return;
    if (kind === commandId.RgbKeyboardPersist && (!supportsPersist || !persist)) return;
    if (kind === install && (!approved || !installScope || !recentObservation(observation))) return;
    await m.run(async () => {
      setApproved(false);
      if (kind === install) {
        const generation = installGeneration.current;
        if (
          !(await askConfirm(
            'Установить ' + product + ' на ' +
              name +
              '?\n\n' +
              softwareModel +
              '\n\nУстановщик без цифровой подписи. F5 сверит SHA-256 архива и установщика, установит утилиту только при её отсутствии и проверит результат. Разрешение действует на одно задание.',
          ))
        )
          return;
        if (generation !== installGeneration.current || !recentObservation(observation)) {
          m.setError(
            'Состояние ПК или клавиатуры изменилось. Проверьте устройство и подтвердите установку заново.',
          );
          return;
        }
      }
      if (
        kind === commandId.UpdateKeyboardCache &&
        !(await askConfirm(
          'Загрузить пакеты для клавиатуры в кэш на ' +
            name +
            '?\n\nДля UCAL и ELF служба проверит SHA-256 официального архива Redragon и установщика. Драйвер Windows Update загрузится только при точном совпадении и разрешении политики.\n\nУстановка и запуск программ не выполняются.',
        ))
      )
        return;
      if (!lighting(kind) && !serviceReady.current) return;
      const request =
        kind === install
          ? { agentIds: [id], kind, confirmServicing: true, confirmInstallation: true, elfStations: instance ? { [id]: instance } : undefined }
          : coloring(kind)
            ? { agentIds: [id], kind, color }
            : kind === commandId.RgbKeyboardRestore
              ? { agentIds: [id], kind }
              : { agentIds: [id], kind, confirmServicing: true };
      const rows = await submitBatch(props.session, request);
      const row = rows.find((r) => r.id === id);
      if (row?.status !== 'queued' || !row.jobId) {
        m.setError(
          kind === install && row?.status === 'not-ready'
            ? 'Установка недоступна. Проверьте подключение клавиатуры и нет ли уже назначения в разделе «Политики».'
            : 'Задание не принято · ' +
                (row?.status && row.status !== 'queued'
                  ? labels[row.status] || row.status
                  : 'нет подтверждения'),
        );
      } else setWaiting({ id: row.jobId, kind });
      refresh();
    });
  }
  function report(label: string, accepts: (kind: string) => boolean) {
    const pending = waiting && accepts(waiting.kind);
    const job = pending
      ? jobs.find((j) => j.id === waiting.id && j.kind === waiting.kind)
      : jobs.filter((j) => accepts(j.kind)).at(-1);
    return (
      <div role="status" aria-label={label}>
        {job ? (
          <JobStatus job={job} fresh={!stale} />
        ) : (
          pending && <small>В очереди · ожидаем отчёт ПК</small>
        )}
      </div>
    );
  }
  if (linuxMode(station)) return null;
  return (
    <section className="panel hw-panel hw-keyboard">
      <header className="hw-heading">
        <h3>
          <Keyboard size={18} aria-hidden />
          Клавиатура · {name}
        </h3>
        <small>Служба Windows · {serviceVersion || 'версия неизвестна'}</small>
      </header>
      {passport && (
        <small>Паспорт · {passport.tag}{!passport.automatic && passport.model ? ' · ' + passport.model : ''}
          {keys?.[0] && ' · Windows · ' + keys[0].name}
        </small>
      )}
      {(reason || serviceIssue) && <small role="status">{reason || serviceIssue}</small>}
      <div className="hw-keyboard-tasks">
        {tasks.map(({ kind, icon: Icon, label, detail }) => (
          <div key={kind}>
            <button
              type="button"
              className="secondary"
              disabled={!canService || m.busy}
              onClick={() => void send(kind)}
            >
              <Icon size={16} aria-hidden />
              {label}
            </button>
            <small>{detail}</small>
            {report(label, (k) => k === kind)}
          </div>
        ))}
      </div>
      {(device || waiting?.kind === install || jobs.some((j) => j.kind === install)) && (
        <section className="hw-keyboard-install" aria-label={'Установка ' + product}>
          <strong>Установка {product}</strong>
          {device && (
            <>
              <small>
                F5 повторно проверит {softwareModel} по USB, подготовит кэш и установит утилиту, если она отсутствует.
                Затем проверит программу и профиль клавиатуры.
              </small>
              <UcalPackage elf={elf} />
              {installIssue && <small className="hw-keyboard-issue">{installIssue}</small>}
              <div className="hw-keyboard-approval">
                <label className="ucal-check">
                  <input
                    type="checkbox"
                    autoComplete="off"
                    checked={!!installScope && approved}
                    disabled={!installScope || m.busy}
                    onChange={(e) => setApproved(e.target.checked)}
                  />
                  <span>
                    {elf && 'Сверил наклейку K649PY-RGB. '}Разрешаю один запуск неподписанного установщика {product} на {name} после проверки
                    SHA-256.
                  </span>
                </label>
                <button
                  type="button"
                  disabled={!installScope || !approved || m.busy}
                  onClick={() => void send(install)}
                >
                  <PackageCheck size={16} aria-hidden />
                  Установить {product}
                </button>
              </div>
            </>
          )}
          {report('Установка Redragon 2.0', (k) => k === install)}
        </section>
      )}
      <section className="hw-keyboard-light">
        <div className="hw-heading">
          <strong>Подсветка по USB</strong>
          {model && (
            <span className="monitor-status" data-tone="ok">
              {model}
            </span>
          )}
        </div>
        {supportsPersist && (
          <label className="ucal-check">
            <input
              type="checkbox"
              checked={persist}
              autoComplete="off"
              disabled={m.busy || !canRestore}
              onChange={(e) => setTemporary(!e.target.checked)}
            />
            Сохранять цвет в F5
          </label>
        )}
        {supportsPersist && (
          <small>
            {persist
              ? 'Нажмите «Применить» один раз. Пока агент работает, F5 поддерживает выбранный цвет и вернёт его после следующего входа с клавиатурой той же модели.'
              : 'Временный режим. После нажатия «Применить» цвет будет действовать до выхода из агента. При следующем входе F5 вернёт ранее сохранённый цвет, если он задан.'}
          </small>
        )}
        <small>
          «Вернуть эффект» отключает сохранение цвета и возвращает управление клавиатуре. F5 не меняет
          прошивку и профили клавиатуры.
        </small>
        {(agentIssue || modelIssue) && (
          <small className="hw-keyboard-issue">{agentIssue || modelIssue}</small>
        )}
        <div className="rgb-main">
          <label className="rgb-native">
            Цвет
            <input
              type="color"
              value={valid ? color : '#000000'}
              disabled={!canRestore || !model || m.busy}
              onChange={(e) => setColor(e.target.value.toUpperCase())}
            />
          </label>
          <label className="rgb-hex">
            HEX
            <input
              aria-label="HEX подсветки клавиатуры"
              maxLength={7}
              autoComplete="off"
              spellCheck={false}
              placeholder="#RRGGBB"
              disabled={!canRestore || !model || m.busy}
              aria-invalid={!valid}
              value={color}
              onChange={(e) => setColor(e.target.value.toUpperCase())}
            />
          </label>
          <button
            type="button"
            disabled={!canApply || m.busy}
            onClick={() => void send(persist ? commandId.RgbKeyboardPersist : commandId.RgbKeyboard)}
          >
            <Palette size={16} aria-hidden />
            Применить
          </button>
          <button
            type="button"
            className="secondary"
            disabled={!canRestore || m.busy}
            onClick={() => void send(commandId.RgbKeyboardRestore)}
          >
            <RotateCcw size={16} aria-hidden />
            Вернуть эффект
          </button>
        </div>
        {!valid && <small role="alert">Введите цвет в формате #RRGGBB.</small>}
        {report('Подсветка клавиатуры', lighting)}
      </section>
      <Feedback error={m.error} />
    </section>
  );
}
