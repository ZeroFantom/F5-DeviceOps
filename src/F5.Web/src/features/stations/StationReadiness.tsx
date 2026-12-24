import { elevatedUpdates } from '../../config/updateKinds';
import { type Station } from '../../shared/stations/types';
import { minimum } from '../../config/compatibility';
import { AppWindow, Box, CircleCheck, CircleAlert, Download, Layers3 } from 'lucide-react';

const workerStates: Record<string, [string, string]> = {
  'on-demand': [
    'Автозапуск',
    'FlaUI откроется при запуске обновления или сценария. Windows может запросить права администратора.',
  ],
  starting: ['Запускается', 'Ожидаем доступ к UI Automation в сеансе Windows.'],
  recording: ['Идёт запись', 'Завершите запись действий перед обновлением.'],
  occupied: [
    'Станция занята',
    'Дождитесь окончания активной операции и убедитесь, что рабочий стол разблокирован.',
  ],
  offline: ['Служба вне сети', 'Проверьте подключение службы F5 на компьютере.'],
  missing: [
    'Нет сигнала Worker',
    'Проверьте, что установленный Agent работает в локальном сеансе Windows. Для автозапуска обновите Agent и службу.',
  ],
  'provider-failed': [
    'Ошибка запуска UI Automation',
    'Worker не смог открыть UI Automation. Проверьте установку Agent и локальный сеанс Windows. Установщик не запущен.',
  ],
  stale: ['Сигнал устарел', 'Проверьте время Windows и окно Worker. Дождитесь нового сигнала готовности.'],
  studio: [
    'Запись сценария',
    'Завершите запись в Scenario Studio. Если редактор закрыт, проверьте незавершённую автоматизацию в Setup Center.',
  ],
  claimed: [
    'Установка не завершена',
    'Дождитесь завершения установщика и сверьте версию. В Setup Center от имени администратора выберите «Проверить незавершённую автоматизацию».',
  ],
  pending: [
    'Задание ожидает Worker',
    'В очереди уже есть запрос. Проверьте окно Worker и дождитесь результата.',
  ],
  paused: ['Миграция компонентов', 'Дождитесь окончания обновления F5 на компьютере.'],
  unavailable: [
    'Нет подтверждения',
    'Проверьте службу и запустите FlaUI Worker из Setup Center от имени администратора.',
  ],
  legacy: [
    'Worker не готов',
    'Проверьте окно Worker в локальном сеансе администратора. Обновите службу F5, чтобы видеть причину.',
  ],
};
function state(pc: Station) {
  if (!pc.serviceOnline) return workerStates.offline;
  if (pc.automationReady)
    return [
      'Готов',
      'Подтверждён локальный сеанс администратора. Запускайте установку только на свободном ПК.',
    ];
  return workerStates[pc.automationStatus || 'legacy'] || workerStates.unavailable;
}
export function workerReason(pc: Station) {
  return pc.serviceOnline && (pc.automationReady || pc.automationStatus === 'on-demand')
    ? null
    : 'FlaUI · ' + state(pc)[0];
}
type WorkerStation = Station & {
  jobs?: ReadonlyArray<{ kind: string; state: string; created?: string; result?: string | null }>;
};
// On-demand reports an available desktop. It does not guarantee an elevated installer.
// Keep this advisory separate from workerReason: a new Windows session may succeed.
function recentAdminFailure(pc: WorkerStation) {
  if (!pc.online || !pc.serviceOnline || pc.automationReady || pc.automationStatus !== 'on-demand')
    return false;
  const updates = pc.jobs?.filter((j) => elevatedUpdates.has(j.kind));
  if (!updates?.length || updates.some((j) => !Number.isFinite(Date.parse(j.created ?? '')))) return false;
  const last = updates.sort((a, b) => Date.parse(b.created!) - Date.parse(a.created!))[0];
  if (
    !last?.created ||
    last.state !== 'failed' ||
    !last.result?.startsWith('FlaUI Worker не получил права администратора (код 21).')
  )
    return false;
  const age = Date.now() - Date.parse(last.created);
  return age >= 0 && age < 24 * 60 * 60 * 1000;
}
export function WorkerStatus({ pc }: { pc: WorkerStation }) {
  const failed = recentAdminFailure(pc),
    ready = !failed && workerReason(pc) === null;
  const [label, detail] = failed
    ? [
        'Последний запуск без прав · 21',
        'Установщик не запустился. Перед повтором откройте отдельный Setup Center от имени администратора, выберите «Запустить FlaUI Worker» и дождитесь статуса «Готов».',
      ]
    : state(pc);
  return (
    <div className="worker-status" data-ready={!!ready}>
      <AppWindow size={19} aria-hidden="true" />
      <div>
        <strong>FlaUI Worker</strong>
        <span>{label}</span>
        <p>{detail}</p>
      </div>
    </div>
  );
}

export type LightingCheck = { at: string; state: string };
const hubStates: Record<string, string> = {
  waiting: 'Настройки пока не подтверждены',
  ready: 'Проверено',
  applied: 'Применено',
  'not-running': 'G HUB не запущен',
  unverified: 'Не удалось проверить подпись Logitech',
  hidden: 'Не удалось подтвердить оба параметра подсветки',
  unsupported: 'Проверьте параметры в G HUB',
  blocked: 'Нужен обычный сеанс Windows с разблокированным рабочим столом',
  uncertain: 'Не удалось проверить настройки подсветки',
};
export function LightingDefaults({
  check,
  live,
  reference,
}: {
  check?: LightingCheck | null;
  live: boolean;
  reference: number;
}) {
  const age = reference - Date.parse(check?.at || '');
  const key = check && live && age >= -60000 && age < 15 * 60000 ? check.state : null;
  const ok = key === 'ready' || key === 'applied';
  return (
    <div className="hub-lighting-check" data-ready={ok} aria-label="Настройки подсветки G HUB">
      <strong>G HUB</strong>
      {ok && (
        <>
          <span>
            Игровая подсветка <b>Да</b>
          </span>
          <span>
            Постоянный профиль <b>Нет</b>
          </span>
        </>
      )}
      <small title={check ? new Date(check.at).toLocaleString('ru-RU') : undefined}>
        {key ? hubStates[key] || 'Проверка не завершена' : 'Нет свежей проверки'}
      </small>
    </div>
  );
}

export type SdkReport = { key: string; version: string; state: string; runtimeMissing?: boolean };
const sdkStates: Record<string, [string, string]> = {
  installed: ['В Program Files', 'SHA-256 совпадает'],
  manual: ['Локальная DLL', 'Другая версия. Проверьте библиотеку в меню обслуживания Agent.'],
  cached: ['В кэше Agent', 'SHA-256 совпадает'],
  missing: ['Ожидает загрузки', 'Служба F5 или Agent загрузит x64 DLL'],
  damaged: ['Не совпал SHA-256', 'Повторите загрузку SDK'],
  'setup-required': [
    'Нет общей DLL',
    'Этот Agent запущен с повышенными правами. Загрузите SDK через службу F5 или Updater.',
  ],
  unavailable: ['DLL недоступна', 'Проверьте права чтения и разрядность локальной библиотеки'],
};
export function SdkStatus({
  sdks,
  live,
  serviceOnline,
  supported,
  busy,
  install,
}: {
  sdks?: SdkReport[] | null;
  live: boolean;
  serviceOnline: boolean;
  supported: boolean;
  busy: boolean;
  install: () => void;
}) {
  return (
    <div className="sdk-status">
      <div className="section-heading">
        <h4>
          <Layers3 size={17} aria-hidden="true" /> Библиотеки подсветки
        </h4>
        <button className="secondary" disabled={busy || !serviceOnline || !supported} onClick={install}>
          <Download size={15} aria-hidden="true" /> Загрузить SDK
        </button>
      </div>
      {!live || !sdks?.length ? (
        <p>
          {live
            ? 'Не удалось проверить библиотеку. Повторите проверку ПО.'
            : 'Состояние библиотеки пока неизвестно.'}
        </p>
      ) : (
        <>
          <div className="sdk-grid">
            {sdks.map((item) => {
              const [label, detail] = sdkStates[item.state] || sdkStates.unavailable;
              const missingRuntime = item.key === 'ghub' && item.runtimeMissing;
              const good = ['installed', 'cached'].includes(item.state) && !missingRuntime;
              const Mark = missingRuntime
                ? CircleAlert
                : good
                  ? CircleCheck
                  : item.state === 'missing'
                    ? Download
                    : item.state === 'manual'
                      ? Box
                      : CircleAlert;
              return (
                <div key={item.key} data-state={missingRuntime ? 'unavailable' : good ? 'good' : item.state}>
                  <div>
                    <strong>{item.key === 'ghub' ? 'Logitech LED' : 'MSI Mystic Light'}</strong>
                    <small>Профиль {item.version}</small>
                  </div>
                  <div>
                    <Mark size={16} aria-hidden="true" />
                    <b>{label}</b>
                  </div>
                  <small>
                    {missingRuntime ? 'Нужен Visual C++ 2013 x64. Нажмите «Загрузить SDK».' : detail}
                  </small>
                </div>
              );
            })}
          </div>
        </>
      )}
      <small>
        {!serviceOnline
          ? 'Для общей загрузки SDK дождитесь подключения службы F5.'
          : !supported
            ? 'Запустите Updater ' +
              minimum.rgbSdk +
              ' или новее на этом ПК. Для загрузки из панели обновите службу F5.'
            : 'Служба проверит SDK и при необходимости установит Visual C++ 2013 x64 без перезагрузки. '}
      </small>
    </div>
  );
}
