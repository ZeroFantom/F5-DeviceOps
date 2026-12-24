import { commandId } from '../../../config/commands.ts';
import { submitBatch } from '../commands/batch';
import { useMutation } from '../../../shared/hooks/useMutation';
import { useResource, type PageProps } from '../../../shared/hooks/useResource';
import { timing } from '../../../config/runtime';
import { Palette, RefreshCw, SlidersHorizontal, ChevronDown } from 'lucide-react';
import { useState } from 'react';
import { deleteAdmin } from '../../../shared/api/api';
import { linuxMode, linuxLighting, openRgbSetup } from '../../../shared/stations/LinuxStation';
import { Feedback } from '../../../shared/ui/AdminUi';
import { date } from '../../../shared/stations/TelemetryUi';
import { Device, zones, validColor } from '../../policies/PolicyColors';
import { useSoftwareScan } from '../software/SoftwareScan';
import { LightingDefaults, SdkStatus, WorkerStatus, workerReason } from '../StationReadiness';
import { CommandColorPicker } from '../commands/CommandPicker';
import {
  approveCommand,
  rgbIssue,
  colorJob,
  useAfterGame,
  msiHelp,
  keyboardHelp,
} from '../commands/approval';
import { jobStates } from '../commands/catalog';
import type { Pc } from '../types';
import { active } from '../jobs';
import { minimum, supportsVersion } from '../../../config/compatibility';

const packageLabel = {
  preparing: 'Подготовка OpenRGB',
  ready: 'OpenRGB и PawnIO готовы',
  reboot: 'PawnIO · нужна перезагрузка',
  driver: 'PawnIO недоступен · память может не определиться',
  failed: 'Ошибка установки OpenRGB',
};
// Compare readings against the server's receipt of this Agent heartbeat.
function liveLighting(pc: Pc) {
  const age = Date.parse(pc.lastSeen || '') - Date.parse(pc.snapshot?.rgb?.at || '');
  return pc.online && age >= -60000 && age <= 90000;
}
const providers: Record<string, string> = {
  ghub: 'Logitech G HUB',
  msi: 'MSI Center',
  openrgb: 'OpenRGB',
  signalrgb: 'SignalRGB',
  'fury-ctrl': 'Kingston FURY CTRL',
};
/** Render only fresh controller observations and submit actions via the batch API. */
export function StationLighting({
  pc,
  blocked,
  refresh,
  ...props
}: PageProps & { pc: Pc; blocked: boolean; refresh: () => void }) {
  const software = useResource<{
    sample?: {
      at: string;
      scanJobId?: string | null;
      components: { key: string; state: string; version?: string }[];
    };
  }>(linuxMode(pc) ? null : '/agents/' + pc.id + '/software', props, timing.poll.fleet);
  const [color, setColor] = useState('#FF7867');
  const m = useMutation(props),
    watch = pc.snapshot?.rgb,
    inventory = software.data?.sample;
  const scan = useSoftwareScan(pc, inventory, software.refresh);
  const live = liveLighting(pc);
  const running = (key: string) =>
    live && watch?.processes?.some((x) => x.key === key && x.state === 'observed');
  const installed = (key: string) =>
    inventory?.components.find((c) => c.key === key && c.state === 'installed');
  const present = Object.keys(providers).filter((key) => running(key) || installed(key));
  const busy = m.busy || blocked,
    locked = busy || !pc.online || (!pc.remoteCommands && !pc.snapshot?.maintenanceAllowed);
  const afterGame = useAfterGame(pc, commandId.UpdateGhub, props.session, busy);
  const hubIssue = afterGame.checked ? null : workerReason(pc);
  const managed = watch?.pcLighting;
  async function send(kind: string, label: string) {
    if (
      busy ||
      (kind === commandId.UpdateGhub && !!hubIssue) ||
      (colorJob(kind) && ((!linuxMode(pc) && locked) || !!rgbIssue(pc, kind)))
    )
      return;
    const waiting = kind === commandId.UpdateGhub && afterGame.checked,
      review = afterGame.revision.current;
    const approval = await approveCommand(
      kind,
      label + ' · ' + pc.name + '?' + (waiting ? afterGame.message : ''),
      !linuxMode(pc),
    );
    if (waiting) afterGame.clear();
    if (!approval) return;
    if (waiting && review !== afterGame.revision.current) {
      m.setError('Состояние ПК изменилось. Проверьте выбор и повторите подтверждение.');
      return;
    }
    await m.run(async () => {
      const rows = await submitBatch(
        props.session,
        waiting
          ? { agentIds: [pc.id], kind, waitForDesktop: true, confirmInstallation: true }
          : kind === commandId.RgbKeyboardPersist
            ? { agentIds: [pc.id], kind, color }
            : {
                agentIds: [pc.id],
                kind,
                ...approval,
                color: colorJob(kind) ? color : null,
                confirmInstallation:
                  !!approval.confirmGHubBeforeMouse ||
                  kind.startsWith('app-refresh-') ||
                  kind.startsWith('update-'),
              },
      );
      if (rows[0]?.status !== 'queued')
        throw Error(
          'Команда не поставлена в очередь · ' +
            (jobStates[rows[0]?.status] || rows[0]?.status || 'нет ответа'),
        );
      if (kind === commandId.UpdateSoftwareScan) {
        if (!rows[0].jobId) throw Error('Сервер не вернул номер проверки.');
        scan.request(rows[0].jobId);
        refresh();
        return;
      }
      m.setNotice('Задание отправлено. Результат появится в истории команд.');
      refresh();
    });
  }
  if (linuxMode(pc)) {
    const disabled = busy || !pc.online || !linuxLighting(pc);
    return (
      <section className="settings-card settings-form">
        <h3>Подсветка · OpenRGB</h3>
        <p>
          {openRgbSetup} Агент проверит подключение при отправке команды. После перезапуска цвет автоматически
          не восстанавливается.
        </p>
        <Feedback notice={m.notice} error={m.error} />
        <CommandColorPicker value={color} onChange={setColor} disabled={disabled} />
        <div className="toolbar">
          <button
            disabled={disabled}
            onClick={() => void send(commandId.RgbPc, 'Применить цвет ' + color + ' к плате MSI')}
          >
            ПК · MSI
          </button>
          <button
            disabled={disabled}
            onClick={() => void send(commandId.RgbMouse, 'Применить цвет ' + color + ' к мыши Logitech')}
          >
            Мышь · Logitech
          </button>
        </div>
      </section>
    );
  }
  const warning = !pc.online
    ? 'Агент не в сети'
    : active(pc)
      ? 'ПК выполняет задание'
      : !pc.remoteCommands && !pc.snapshot?.maintenanceAllowed
        ? 'Обновите Agent для удалённого управления.'
        : pc.appsStatus === 'locked'
          ? 'Для работы с окнами разблокируйте рабочий стол на ПК.'
          : null;
  const lights = zones.map((zone) => ({ ...zone, issue: rgbIssue(pc, zone.kind) }));
  const remembered = zones
    .map((z) => ({ ...z, shade: pc.desiredRgb?.[z.unit] || '' }))
    .filter((z) => validColor(z.shade));
  const hub = present.includes('ghub'),
    msi = present.includes('msi');
  const sdk = live && watch?.sdks?.find((s) => s.key === 'ghub');
  const needsSdk =
    sdk && (sdk.runtimeMissing || ['damaged', 'setup-required', 'unavailable'].includes(sdk.state));
  return (
    <section className="settings-card station-light">
      <header className="section-heading">
        <h3>
          <Palette size={19} />
          Подсветка
        </h3>
        <div className="light-report">
          <small data-live={live}>
            {live
              ? 'RGB · ' + new Date(watch!.at).toLocaleTimeString('ru-RU')
              : !pc.online
                ? 'Нет связи'
                : watch
                  ? 'Последний отчёт RGB · ' + date(watch.at)
                  : 'Ожидаем отчёт RGB'}
          </small>
          <button
            className="secondary"
            disabled={busy || !pc.serviceOnline || scan.busy}
            onClick={() => void send(commandId.UpdateSoftwareScan, 'Обновить опись ПО и состояние подсветки')}
          >
            <RefreshCw size={15} />
            Проверить ПО
          </button>
        </div>
      </header>
      <Feedback
        notice={m.notice || (!m.error ? scan.notice : undefined)}
        error={m.error || software.error || (!m.notice ? scan.error : undefined)}
      />
      {warning && (
        <small className="light-warning" role="status">
          {warning}
        </small>
      )}
      <CommandColorPicker label="Цвет подсветки" value={color} onChange={setColor} disabled={m.busy} />
      <small>Выберите зону для нового цвета. {msiHelp}</small>
      <div className="light-devices" role="group" aria-label="Зоны подсветки">
        {lights.map(({ unit, label, name, kind, issue }) => (
          <button
            className="secondary light-zone"
            key={unit}
            aria-label={'Изменить цвет ' + name}
            title={issue || 'Применить ' + color.toUpperCase()}
            disabled={locked || !!issue}
            onClick={() => void send(kind, 'Изменить цвет ' + name + ' на ' + color.toUpperCase())}
          >
            <Device unit={unit} color={color} />
            <strong>{label}</strong>
          </button>
        ))}
      </div>
      {[...new Set(lights.map((z) => z.issue).filter(Boolean))].map((msg) => (
        <small className="light-warning" key={msg}>
          {msg}
        </small>
      ))}
      {!!remembered.length && (
        <div className="light-remember">
          <strong>После перезагрузки</strong>
          {remembered.map(({ label, shade }) => (
            <span key={label}>
              <svg width="12" height="12" aria-hidden="true">
                <circle cx="6" cy="6" r="5" fill={shade} stroke="currentColor" strokeOpacity=".3" />
              </svg>
              {label} · {shade.toUpperCase()}
            </span>
          ))}
          <button
            className="secondary"
            disabled={busy}
            onClick={() =>
              void m.run(async () => {
                await deleteAdmin('/agents/' + encodeURIComponent(pc.id) + '/rgb-targets', props.session);
                refresh();
              })
            }
          >
            Сбросить цвета на сервере
          </button>
          {remembered.some((z) => z.unit === 'keyboard') && (
            <small>
              Чтобы сразу вернуть эффект клавиатуры, в разделе «Периферия» нажмите «Вернуть эффект».
            </small>
          )}
        </div>
      )}
      <div className="hub-actions">
        <strong>Logitech G HUB</strong>
        <button
          className="secondary"
          aria-label="G HUB · настройки по умолчанию"
          disabled={locked || !watch?.setupAvailable}
          onClick={() =>
            void send(
              commandId.RgbSetupGhub,
              'Открыть G HUB, разрешить игровую подсветку и поставить постоянный профиль «Нет»',
            )
          }
        >
          Настройки по умолчанию
        </button>
        <button
          disabled={busy || !!hubIssue}
          title={hubIssue || undefined}
          className="secondary"
          onClick={() =>
            void send(
              commandId.UpdateGhub,
              hub
                ? 'Проверить и установить обновление через Logitech G HUB'
                : 'Запустить официальный установщик Logitech G HUB',
            )
          }
        >
          {hub ? 'Обновить G HUB' : 'Установить Logitech G HUB'}
        </button>
        {afterGame.control}
      </div>
      <details className="software-fold light-detail">
        <summary>
          <SlidersHorizontal size={17} />
          Диагностика подсветки{needsSdk && <small className="light-warning">Проверьте SDK</small>}
          <ChevronDown size={16} />
        </summary>
        <div className="light-diagnostics">
          {managed && (
            <div className="light-remember">
              <strong>Автозапуск · {managed.mode === 'openrgb' ? 'OpenRGB' : 'MSI Center'}</strong>
              <span>{packageLabel[managed.package]}</span>
              {running('openrgb') && (
                <span>{watch?.openRgb ? 'SDK · устройств ' + watch.openRgb.length : 'Ожидание SDK'}</span>
              )}
            </div>
          )}
          <small>{keyboardHelp}</small>
          <small>
            Опись ПО · {date(inventory?.at)}　Процессы · {date(watch?.at)}　Связь с агентом ·{' '}
            {date(pc.lastSeen)}
          </small>
          {!live && pc.online && (
            <small>
              Опись ПО и отчёт RGB поступают отдельно. Перед изменением цвета агент проверит конфликты на ПК.
            </small>
          )}
          <div className="lighting-state">
            {present.map((key) => (
              <span key={key} className={running(key) ? 'online' : ''}>
                {providers[key]} {installed(key)?.version} · {running(key) ? 'запущен' : 'установлен'}
              </span>
            ))}
          </div>
          {!present.length && <small>{inventory ? 'Контроллеры не обнаружены.' : 'Ожидаем опись ПО.'}</small>}
          {!msi && live && (
            <small>MSI Center не обнаружен. Агент попробует открыть Mystic Light через меню «Пуск».</small>
          )}
          {msi && <small>Для вентиляторов включите синхронизацию с платой на контроллере.</small>}
          {hub && (
            <LightingDefaults
              live={live}
              check={watch?.ghubSettings}
              reference={Date.parse(pc.lastSeen || '')}
            />
          )}
          <SdkStatus
            sdks={watch?.sdks}
            live={live}
            busy={busy}
            serviceOnline={!!pc.serviceOnline}
            supported={supportsVersion(pc.serviceVersion, minimum.rgbSdk)}
            install={() =>
              void send(
                commandId.UpdateRgbSdk,
                'Загрузить SDK Logitech и при необходимости установить Microsoft Visual C++ 2013 x64 без перезагрузки',
              )
            }
          />
          <WorkerStatus pc={pc} />
        </div>
      </details>
    </section>
  );
}
