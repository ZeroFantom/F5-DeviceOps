import { compareVersions } from '../../config/compatibility.ts';
import { releaseVersion, stableVersions } from '../../config/release.ts';
import { completionProof, type RolloutStation, type RolloutTarget } from './rolloutEvidence.ts';

export interface UpdateReleases {
  automaticStatus?: string;
  pilotStationId?: string | null;
  versions: string[];
  targets: RolloutTarget[];
}
export interface UpdateStation extends RolloutStation {
  updater?: { state: string; version?: string | null; target?: string | null } | null;
}
interface UpdateEvidence {
  station?: UpdateStation | null;
  releases?: UpdateReleases | null;
  stale: boolean;
  decision?: { allowed: boolean; state: string } | null;
  transition?: { state: string; target?: string } | null;
  now?: number;
}
export interface UpdateDiagnosis {
  level: 'ok' | 'info' | 'warning' | 'unknown';
  title: string;
  next: string;
}

const warning = (title: string, next: string): UpdateDiagnosis => ({ level: 'warning', title, next });
const info = (title: string, next: string): UpdateDiagnosis => ({ level: 'info', title, next });
const unknown = (title: string, next: string): UpdateDiagnosis => ({ level: 'unknown', title, next });
const queueNoticeMs = 10 * 60 * 1000;

function diskAdvice(state: string, transition?: string): UpdateDiagnosis {
  switch (state) {
    case 'diskless':
      return warning('Бездисковый ПК', 'Проверьте обновление образа на сервере клуба.');
    case 'event-protection-warning':
    case 'reported-frozen':
      return warning('Допуск отозван', 'Сверьте события защиты записи и загрузку Windows в карточке ПК. До сверки не повторяйте установку.');
    case 'event-history-unconfirmed':
      return warning('История UWF не подтверждена', 'Проверьте отчёты Service и Updater о защите записи после последней загрузки Windows.');
    case 'service-history-unsupported':
      return warning('Service не передаёт историю UWF', transition === 'disabled'
        ? 'Переход по SSH отключён. Проверьте подписанный ZIP клуба в подтверждённом техническом режиме.'
        : 'Обычная выдача по HTTPS закрыта. Проверьте совместимый переход по SSH и привязку ключа станции.');
    case 'disk-policy-unknown':
      return warning('Режим диска не задан', 'Сверьте фактическую конфигурацию дисков в разделе совместимости ПК.');
    case 'waiting-evidence':
      return info('Ожидается сверка допуска', 'Сверьте назначение, загрузку Windows, тома и отсутствие интерактивного сеанса.');
    default:
      return unknown('Допуск к записи не подтверждён', 'Проверьте отчёт Service и решение по защите дисков в карточке ПК.');
  }
}

function updaterAdvice(pc: UpdateStation): UpdateDiagnosis | undefined {
  switch (pc.updater?.state) {
    case 'missing':
      return warning('Service не обнаружила Updater', 'Проверьте установку Updater и задачу F5DeviceOpsUpdater в планировщике Windows.');
    case 'attempt-pending':
    case 'recovery-required':
      return warning('Результат замены Updater неизвестен', 'Проверьте журнал Updater и состояние восстановления перед повтором.');
  }
}

function deliveryAdvice(t: RolloutTarget, now?: number): UpdateDiagnosis {
  if (t.state === 'downloading')
    return info('Получен отчёт о загрузке', 'Дождитесь подтверждения проверки подписи и пакета от Updater.');
  if (t.state === 'waiting') {
    if (t.detail === 'Agent is active, a game or local maintenance is running')
      return info('Updater ожидает готовности ПК', 'Проверьте открытые окна Setup, Worker, Studio и другие сеансы Windows.');
    return info('Updater отложил установку', 'Сверьте причину в последнем отчёте. Повторять назначение не нужно.');
  }
  if (t.repairId)
    return info('Восстановление назначено', 'Проверьте версию Updater и отсутствие пользовательских сеансов Windows.');
  if (now !== undefined && now - Date.parse(t.updated) > queueNoticeMs)
    return warning('Более 10 минут без отчёта', 'Проверьте задачу F5DeviceOpsUpdater в планировщике Windows и соединение по HTTPS с сервером клуба.');
  return info('Пакет назначен', 'Ожидается запрос Updater по HTTPS. Получение ещё не подтверждено.');
}

/** Проверяет источники для следующего автоназначения, включая последний снимок отключённого Agent. */
function automaticAdvice(pc: UpdateStation, versions: string[]): UpdateDiagnosis {
  const agent = pc.snapshot?.agentVersion;
  const service = compareVersions(pc.serviceVersion, releaseVersion);
  if (!pc.serviceVersion || service === null)
    return unknown('Версия Service неизвестна', 'Проверьте версию службы в свежем отчёте станции.');
  if (service > 0) return warning('Service новее панели', 'Сверьте версию сервера и обновите панель. Понижение версии исключено.');
  if (!stableVersions.includes(pc.serviceVersion))
    return unknown('Совместимость Service не подтверждена', 'Сверьте установленную версию и порядок миграции станции.');
  if (agent != null && agent !== pc.serviceVersion)
    return warning('Версии Agent и Service расходятся', 'Сверьте последний отчёт Agent и версию службы. Для автоназначения версии должны совпадать.');
  if (service === 0)
    return unknown('Версия Agent не подтверждена', 'Service уже актуален. Проверьте вход в Windows и связь Agent с сервером.');
  if (!versions.includes(releaseVersion))
    return warning('Нет пакета текущей версии', 'Проверьте подготовку и подпись комплекта ' + releaseVersion + ' на сервере.');
  return info('Назначения нет для версии ' + releaseVersion, 'Проверьте задачу F5DeviceOpsUpdater, HTTPS до сервера и ключ выпуска клуба.');
}

/** Вывод для оператора по текущим отчётам. Решение о допуске остаётся за сервером и Updater. */
export function updateDiagnosis({ station: pc, releases, decision, transition, stale, now }: UpdateEvidence): UpdateDiagnosis {
  if (stale || !pc || !releases)
    return unknown('Нет свежих данных обновления', 'Обновите список станций и назначений.');
  const t = releases.targets.find((row) => row.id === pc.id);
  const ssh = !transition?.target || transition.target === releaseVersion ? transition?.state : undefined;
  if (t?.state === 'applying')
    return info('Установка не подтверждена', 'Не выключайте ПК. Проверьте итоговый отчёт Updater и связь с Service.');
  if (ssh === 'running' || ssh === 'preflight' || ssh === 'eligible')
    return info('Совместимый переход по SSH', 'Дождитесь результата проверки или перехода. Повторное назначение не требуется.');
  if (ssh === 'quarantined' || ssh === 'review' || decision?.state === 'legacy-transition-review')
    return warning('Автоматический переход приостановлен', 'Сверьте журнал перехода и версии компонентов. При карантине нужен подписанный ZIP клуба.');

  const assigned = t && ['queued', 'waiting', 'downloading'].includes(t.state);
  if (t?.state === 'completed') {
    const proof = completionProof(t, pc, false);
    if (proof.status === 'different')
      return warning('Версии расходятся с назначением', 'Сверьте Agent и Service с версией ' + t.version + ' в последнем отчёте. Проверьте журнал перед повтором.');
    if (proof.status === 'unknown')
      return unknown('Ожидается проверка версии', 'Нужны свежие отчёты Agent и Service после завершения назначения.');
  }
  if (!pc.serviceOnline)
    return unknown('Нет связи с Service', 'Проверьте службу F5DeviceOpsService и доступ к серверу. Обновите отчёт станции.');

  const agent = pc.snapshot?.agentVersion;
  const problem = updaterAdvice(pc);
  if (problem) return problem;
  if (decision && !decision.allowed && decision.state !== 'waiting-evidence' && decision.state !== 'unknown')
    return diskAdvice(decision.state, ssh);
  if (!assigned && pc.serviceVersion === releaseVersion && pc.online && agent === releaseVersion &&
      !(t?.version === releaseVersion && ['failed', 'rolled-back'].includes(t.state))) {
    if (pc.updater?.version && pc.updater.version !== releaseVersion)
      return info('Версия Updater отличается', 'Agent и Service актуальны. Проверьте отдельный переход Updater.');
    return { level: 'ok', title: 'Agent и Service актуальны', next: 'Оба компонента сообщили версию ' + releaseVersion + '.' };
  }
  const pilot = releases.pilotStationId;
  if (pilot === 'invalid')
    return warning('Пилотный ПК задан неверно', 'Проверьте идентификатор пилотной станции на сервере.');
  if (pilot && pilot.toLowerCase() !== pc.id.toLowerCase())
    return info('Обновляется только пилотный ПК', 'Эта станция вне пилотной группы. Проверьте выбранный ПК на сервере.');
  // ReleasePersistenceGate возвращает waiting-evidence и при отсутствии активной попытки, включая отмену и откат.
  if (decision && !decision.allowed && (assigned || decision.state !== 'waiting-evidence'))
    return diskAdvice(decision.state, ssh);
  if (t && assigned) {
    if (!releases.versions.includes(t.version))
      return warning('Пакет назначения недоступен', 'Проверьте комплект версии ' + t.version + ' и его подпись на сервере.');
    if (pc.jobs?.some((job) => job.state === 'queued' || job.state === 'delivered'))
      return info('Есть незавершённое задание F5', 'Проверьте очередь команд станции. Дождитесь результата активного задания.');
    return deliveryAdvice(t, now);
  }
  if (t?.version === releaseVersion && ['failed', 'rolled-back', 'cancelled'].includes(t.state)) {
    if (t.state === 'cancelled')
      return info('Назначение отменено', 'Для этой версии автоматического переназначения нет. Сверьте историю перед новым назначением.');
    return warning(t.state === 'failed' ? 'Установка не выполнена' : 'Updater сообщил об откате',
      'Проверьте журнал Updater, ключ выпуска, подпись и свободное место перед повтором.');
  }
  return automaticAdvice(pc, releases.versions);
}
