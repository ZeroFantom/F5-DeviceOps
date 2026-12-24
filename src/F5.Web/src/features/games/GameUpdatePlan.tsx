import { useMutation } from '../../shared/hooks/useMutation';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { timing } from '../../config/runtime';
import { askConfirm, askText } from '../../shared/ui/ActionDialog';
import { DataTable } from '../../shared/ui/DataTable';
import { ActionLink } from '../../shared/ui/PanelCard';
import { useState } from 'react';
import { readAdmin, writeAdmin, deleteAdmin } from '../../shared/api/api';
import { Feedback } from '../../shared/ui/AdminUi';
import { date, bytes, number } from '../../shared/stations/TelemetryUi';

interface PlanRow {
  id: string;
  name: string;
  club: string;
  state: string;
  reasons: string[];
  wave: number | null;
  productId?: string | null;
  buildVersion?: string | null;
  buildComparison?: string;
  installDrive?: string | null;
  freeBytes?: number | null;
  storageState?: string;
}
interface Plan {
  at: string;
  game: string;
  waveCapacity: number;
  budgetMbps: number;
  perStationMbps: number;
  eligible: number;
  blocked: number;
  stations: PlanRow[];
  executionSupported: boolean;
  referenceStationId?: string | null;
  referenceBuild?: string | null;
  minFreeGiB?: number | null;
  availableBudgetMbps?: number | null;
  networkLoad?: {
    stationCount: number;
    freshCount: number;
    observedDownloadMbps?: number | null;
    observedUploadMbps?: number | null;
  } | null;
}
interface StationReview {
  stationId: string;
  outcome: string;
  note: string;
  actor: string;
  at: string;
  observedBuild?: string | null;
  reportAt?: string | null;
  scanJobId?: string | null;
}
interface WaveRun {
  id: string;
  wave: number;
  stationIds: string[];
  started: string;
  actor: string;
  reviews: StationReview[];
  closed?: string | null;
  pilot?: { stationId: string; at: string } | null;
}
interface SavedPlan {
  id: string;
  club: string;
  created: string;
  actor: string;
  plan: Plan;
  active?: {
    id: string;
    wave: number;
    stationIds: string[];
    budgetMbps: number;
    until: string;
    actor: string;
  } | null;
  runs?: WaveRun[] | null;
}
interface GameBackup {
  game: string;
  appId: string;
  build: string;
  relativePath: string;
  state: string;
  files: number;
  directories: number;
  bytes: number;
  at: string;
  complete: boolean;
}
interface IntegrityCheck {
  at: string;
  state: string;
  files: number;
  bytes: number;
}
interface IntegrityStatus {
  state: string;
  baselineAt?: string | null;
  files?: number | null;
  bytes?: number | null;
  history: IntegrityCheck[];
}
const integrityLabels: Record<string, string> = {
  'no-baseline': 'Эталон ещё не создан',
  'baseline-recorded': 'Эталон записан; повторной проверки нет',
  'matches-baseline': 'Совпадение с эталоном',
  mismatch: 'Обнаружено расхождение',
  'configuration-changed': 'Хранилище изменилось. Нужен новый эталон',
};
function GameBackupIntegrityPanel({ saved, ...props }: PageProps & { saved: SavedPlan }) {
  const m = useMutation(props),
    [status, setStatus] = useState<IntegrityStatus | null>(null),
    [operation, setOperation] = useState<'status' | 'capture' | 'verify' | null>(null);
  async function execute(action: 'status' | 'capture' | 'verify') {
    if (m.busy) return;
    if (
      action === 'capture' &&
      !(await askConfirm(
        'Создать неизменяемую эталонную опись? Подтвердите завершение резервного копирования Steam и отсутствие изменений файлов в хранилище. Опись не доказывает полноту копии.',
      ))
    )
      return;
    if (
      action === 'verify' &&
      !(await askConfirm(
        'Повторно прочитать и сравнить все файлы копии? Это создаёт нагрузку на хранилище. Исключите внешние изменения во время проверки.',
      ))
    )
      return;
    await m.run(async () => {
      setOperation(action);
      setStatus(null);
      try {
        const path = '/game-updates/plans/' + encodeURIComponent(saved.id) + '/backup/integrity';
        setStatus(
          action === 'status'
            ? await readAdmin<IntegrityStatus>(path, props.session)
            : await writeAdmin<IntegrityStatus>(path + '/' + action, props.session, { confirm: true }),
        );
      } finally {
        setOperation(null);
      }
    });
  }
  return (
    <div className="settings-card" aria-busy={m.busy}>
      <h5>Целостность резервной копии · SHA-256</h5>
      <p>
        Проверка сравнивает содержимое с сохранённой описью, а не с официальными файлами Steam. Эталон не
        заменяется автоматически.
      </p>
      <div className="toolbar">
        <button type="button" className="secondary" disabled={m.busy} onClick={() => void execute('status')}>
          Статус описи
        </button>
        <button
          type="button"
          disabled={m.busy || status?.state !== 'no-baseline'}
          onClick={() => void execute('capture')}
        >
          Создать эталон
        </button>
        <button
          type="button"
          disabled={
            m.busy || !status || !['baseline-recorded', 'matches-baseline', 'mismatch'].includes(status.state)
          }
          onClick={() => void execute('verify')}
        >
          Проверить SHA-256
        </button>
      </div>
      {operation && (
        <p role="status">
          {operation === 'status'
            ? 'Чтение сохранённого состояния…'
            : 'Чтение файлов хранилища может занять до 15 минут. Не закрывайте страницу.'}
        </p>
      )}
      <Feedback error={m.error} notice={m.notice} />
      {m.error && (
        <p>
          Текущий результат не подтверждён. Получите статус описи повторно; ранее сохранённая история не
          означает успешную последнюю проверку.
        </p>
      )}
      {status && (
        <>
          <p>
            <strong>{integrityLabels[status.state] ?? 'Неизвестное состояние'}</strong>
          </p>
          {status.baselineAt && (
            <p>
              Эталон от {date(status.baselineAt)} · {status.files ?? 0} файлов · {bytes(status.bytes ?? 0)}
            </p>
          )}
          {status.history.length > 0 && (
            <details>
              <summary>История завершённых проверок ({status.history.length})</summary>
              {[...status.history].reverse().map((entry, index) => (
                <p key={entry.at + ':' + index}>
                  {date(entry.at)} · {integrityLabels[entry.state] ?? 'Неизвестное состояние'} · {entry.files}{' '}
                  файлов · {bytes(entry.bytes)}
                </p>
              ))}
            </details>
          )}
          <p>Состояние историческое: файлы могли измениться после последней проверки.</p>
        </>
      )}
    </div>
  );
}
function GameBackupPanel({ saved, ...props }: PageProps & { saved: SavedPlan }) {
  const m = useMutation(props),
    [backup, setBackup] = useState<GameBackup | null>(null);
  async function inspect(prepare: boolean) {
    if (
      m.busy ||
      (prepare &&
        !(await askConfirm(
          'Создать отсутствующие каталоги для эталонной сборки в хранилище? Файлы игр не копируются и не перезаписываются.',
        )))
    )
      return;
    setBackup(null);
    await m.run(async () => {
      const path = '/game-updates/plans/' + encodeURIComponent(saved.id) + '/backup';
      setBackup(
        prepare
          ? await writeAdmin<GameBackup>(path, props.session, { confirm: true })
          : await readAdmin<GameBackup>(path, props.session),
      );
    });
  }
  if (!['pubg', 'phasmophobia'].includes(saved.plan.game) || !saved.plan.referenceBuild)
    return (
      <p>Каталог резервных копий доступен только для планов PUBG/Phasmophobia с эталонной сборкой Steam.</p>
    );
  return (
    <section className="settings-card">
      <h5>Резервная копия игры</h5>
      <p>
        Эталон: {saved.plan.referenceBuild}. Подготовьте каталог, затем создайте резервную копию штатной
        функцией Steam с учётной записью, которой разрешён доступ к выделенному каталогу.
      </p>
      <div className="toolbar">
        <button type="button" className="secondary" disabled={m.busy} onClick={() => void inspect(false)}>
          Проверить каталог копии
        </button>
        <button type="button" disabled={m.busy} onClick={() => void inspect(true)}>
          Подготовить каталог копии
        </button>
      </div>
      <Feedback error={m.error} notice={m.notice} />
      {backup && (
        <>
          <p>
            {backup.state === 'missing'
              ? 'Каталог отсутствует'
              : backup.state === 'empty'
                ? 'Нет файлов'
                : backup.state === 'present-unverified'
                  ? 'Файлы обнаружены; целостность не проверена'
                  : 'Осмотр неполный'}{' '}
            · {date(backup.at)}
          </p>
          <p>
            Путь в хранилище · <code>{backup.relativePath}</code>
          </p>
          <p>
            {backup.files} файлов · {backup.directories} папок · {bytes(backup.bytes)}
            {backup.complete ? '' : ' (частичный подсчёт)'}
          </p>
        </>
      )}
      <GameBackupIntegrityPanel key={saved.id + ':' + saved.plan.referenceBuild} saved={saved} {...props} />
      <p>
        Наличие файлов не доказывает готовность копии. Восстановление только через Steam и последующую сверку.
        Для обычных обновлений доступна штатная передача файлов между клиентами Steam по локальной сети.
      </p>
      <p>
        <ActionLink
          href="https://help.steampowered.com/ru/faqs/view/4593-5CB7-DC3C-64F0"
          target="_blank"
          rel="noreferrer"
        >
          Справка Steam: резервное копирование
        </ActionLink>{' '}
        ·{' '}
        <ActionLink
          href="https://help.steampowered.com/ru/faqs/view/46BD-6BA8-B012-CE43"
          target="_blank"
          rel="noreferrer"
        >
          Передача игр по локальной сети
        </ActionLink>
      </p>
    </section>
  );
}
const reasons: Record<string, string> = {
  offline: 'Agent или Service не в сети',
  'active-job': 'Активное задание',
  'review-pending': 'Не подтверждён прошлый итог',
  'release-applying': 'Применяется релиз F5',
  'disk-mode': 'Не подтверждён обычный диск',
  'maintenance-window': 'Нет действующего окна обслуживания',
  'game-observed': 'Обнаружена запущенная игра',
  'activity-unknown': 'Нет свежей телеметрии игр',
  'inventory-unknown': 'Нет свежей инвентаризации',
  'manifest-unconfirmed': 'Манифест нужной игры не подтверждён',
  'reference-unknown': 'Эталонная сборка не определена',
  'build-unknown': 'Локальная сборка не определена',
  'identity-mismatch': 'Разные идентификаторы продукта',
  'matches-reference': 'Уже соответствует выбранному эталону',
  'storage-unknown': 'Нет однозначного свежего измерения диска игры',
  'storage-insufficient': 'Недостаточно места по заданному порогу',
  'network-unknown': 'Неполная телеметрия сети клуба',
  'network-budget': 'Недостаточный расчётный бюджет',
};
export function GameUpdatePlan({ stations, ...props }: PageProps & { stations: Station[] }) {
  const saved = useResource<SavedPlan[]>('/game-updates/plans', props, timing.poll.fleet);
  const m = useMutation(props),
    [game, setGame] = useState('pubg'),
    [reference, setReference] = useState(''),
    [parallel, setParallel] = useState('2'),
    [budget, setBudget] = useState('200'),
    [perStation, setPerStation] = useState('100'),
    [minFree, setMinFree] = useState(''),
    [observed, setObserved] = useState(false),
    [result, setResult] = useState<{ key: string; plan: Plan } | null>(null);
  const ids = stations.map((s) => s.id).sort(),
    referenceStationId = ids.includes(reference) ? reference : null,
    key = JSON.stringify([ids, game, parallel, budget, perStation, referenceStationId, minFree, observed]),
    plan = result?.key === key ? result.plan : null;
  const maxParallel = Number(parallel),
    budgetMbps = Number(budget),
    perStationMbps = Number(perStation);
  const valid =
    (!reference || stations.some((s) => s.id === reference && (s.serviceOnline || s.online))) &&
    ids.length >= 1 &&
    ids.length <= 100 &&
    new Set(stations.map((s) => s.club)).size === 1 &&
    Number.isInteger(maxParallel) &&
    maxParallel >= 1 &&
    maxParallel <= 10 &&
    Number.isInteger(budgetMbps) &&
    budgetMbps >= 1 &&
    budgetMbps <= 10000 &&
    Number.isInteger(perStationMbps) &&
    perStationMbps >= 1 &&
    perStationMbps <= budgetMbps &&
    (!minFree || (Number.isInteger(Number(minFree)) && Number(minFree) >= 1 && Number(minFree) <= 4096));
  const request = {
    game,
    agentIds: ids,
    maxParallel,
    budgetMbps,
    perStationMbps,
    ...(referenceStationId ? { referenceStationId } : {}),
    ...(minFree ? { minFreeGiB: Number(minFree) } : {}),
    ...(observed ? { useObservedLoad: true } : {}),
  };
  async function savePlan() {
    if (
      !valid ||
      !plan?.eligible ||
      m.busy ||
      !(await askConfirm(
        'Сохранить новый план? Сервер повторно рассчитает состав волн; задания не запускаются.',
      ))
    )
      return;
    await m.run(async () => {
      await writeAdmin<SavedPlan>('/game-updates/plans', props.session, { request, confirm: true });
      saved.refresh();
      m.setNotice('План сохранён после повторного расчёта.');
    });
  }
  async function reserve(p: SavedPlan, wave: number) {
    if (
      m.busy ||
      !(await askConfirm(
        'Зарезервировать расчётную волну ' +
          wave +
          ' на 5 минут? Это не запуск обновления и не блокировка ПК.',
      ))
    )
      return;
    await m.run(async () => {
      await writeAdmin('/game-updates/plans/' + encodeURIComponent(p.id) + '/reserve', props.session, {
        wave,
        confirm: true,
      });
      saved.refresh();
      m.setNotice('Логический резерв создан. Обновление не запущено.');
    });
  }
  async function start(p: SavedPlan) {
    if (
      m.busy ||
      !p.active ||
      !(await askConfirm(
        'Начать учёт ручного обслуживания? Подтвердите отсутствие гостей, возможность обслуживания и контроль канала. Запись старта не запускает лаунчер.',
      ))
    )
      return;
    await m.run(async () => {
      await writeAdmin('/game-updates/plans/' + encodeURIComponent(p.id) + '/start', props.session, {
        reservationId: p.active!.id,
        confirm: true,
      });
      saved.refresh();
      m.setNotice(
        'Активная волна сохранена. Обновите игры штатными лаунчерами, затем выполните проверку ПО.',
      );
    });
  }
  async function scan(p: SavedPlan, run: WaveRun, stationId: string) {
    if (
      m.busy ||
      !(await askConfirm(
        'Запросить инвентаризацию ПО выбранного ПК? Проверьте, что штатная загрузка закончилась.',
      ))
    )
      return;
    await m.run(async () => {
      const job = await writeAdmin<{ id: string; state: string }>(
        '/game-updates/plans/' + encodeURIComponent(p.id) + '/scan',
        props.session,
        { runId: run.id, stationId, confirm: true },
      );
      m.setNotice(
        'Проверка ПО поставлена в очередь: ' +
          job.id +
          '. Дождитесь завершения задания в карточке ПК, затем сверяйте итог.',
      );
    });
  }
  async function review(p: SavedPlan, run: WaveRun, stationId: string, outcome: string) {
    if (
      m.busy ||
      !(await askConfirm(
        outcome === 'matches-reference'
          ? 'Подтвердите завершение загрузки и проверку запуска игры. Сервер дополнительно сверит свежую сборку.'
          : 'Подтвердите, что операция точно остановлена или не выполнялась. Следующая волна этого плана будет заблокирована.',
      ))
    )
      return;
    const note = (await askText('Комментарий сотрудника (1–500 символов)', 500))?.trim();
    if (!note || note.length > 500) return;
    await m.run(async () => {
      await writeAdmin('/game-updates/plans/' + encodeURIComponent(p.id) + '/review', props.session, {
        runId: run.id,
        stationId,
        outcome,
        note,
        confirm: true,
      });
      saved.refresh();
      m.setNotice('Итог станции сохранён.');
    });
  }
  async function release(p: SavedPlan) {
    if (
      m.busy ||
      !p.active ||
      !(await askConfirm('Освободить логический резерв? Это не останавливает запущенные вручную загрузки.'))
    )
      return;
    await m.run(async () => {
      await writeAdmin('/game-updates/plans/' + encodeURIComponent(p.id) + '/release', props.session, {
        reservationId: p.active!.id,
        confirm: true,
      });
      saved.refresh();
      m.setNotice('Резерв освобождён.');
    });
  }
  async function remove(p: SavedPlan) {
    if (m.busy || p.active || !(await askConfirm('Удалить сохранённый план?'))) return;
    await m.run(async () => {
      await deleteAdmin('/game-updates/plans/' + encodeURIComponent(p.id), props.session);
      saved.refresh();
      m.setNotice('План удалён.');
    });
  }
  async function calculate() {
    if (!valid || m.busy) return;
    setResult(null);
    await m.run(async () => {
      const plan = await writeAdmin<Plan>('/game-updates/plan', props.session, request);
      setResult({ key, plan });
      m.setNotice('Предварительный план рассчитан. Никаких заданий не создано.');
    });
  }
  return (
    <section className="panel settings-stack">
      <h3>Планирование обновлений игр</h3>
      <p>
        Предварительное распределение выбранных ПК по волнам. Бюджет — расчётное допущение, а не измерение
        свободного канала или установленный лимит.
      </p>
      <p>
        Выбрано станций: {ids.length}. {stations.length > 0 && stations.map((s) => s.name).join(' · ')}
      </p>
      <div className="toolbar">
        <label>
          Игра
          <select value={game} onChange={(e) => setGame(e.target.value)}>
            <option value="pubg">PUBG · Steam</option>
            <option value="phasmophobia">Phasmophobia · Steam</option>
            <option value="fortnite">Fortnite · Epic Games</option>
          </select>
        </label>
        <label>
          Эталонная станция
          <select value={referenceStationId || ''} onChange={(e) => setReference(e.target.value)}>
            <option value="">Не сравнивать</option>
            {stations.map((s) => (
              <option key={s.id} value={s.id} disabled={!s.online && !s.serviceOnline}>
                {s.name}
                {!s.online && !s.serviceOnline ? ' · нет связи' : ''}
              </option>
            ))}
          </select>
        </label>
        <label>
          Одновременно, ПК
          <input
            type="number"
            min={1}
            max={10}
            value={parallel}
            onChange={(e) => setParallel(e.target.value)}
          />
        </label>
        <label>
          Бюджет, Мбит/с
          <input
            type="number"
            min={1}
            max={10000}
            value={budget}
            onChange={(e) => setBudget(e.target.value)}
          />
        </label>
        <label>
          На ПК, Мбит/с
          <input
            type="number"
            min={1}
            max={10000}
            value={perStation}
            onChange={(e) => setPerStation(e.target.value)}
          />
        </label>
        <label>
          Минимум свободного места, ГиБ
          <input
            type="number"
            min={1}
            max={4096}
            placeholder="Не задан"
            value={minFree}
            onChange={(e) => setMinFree(e.target.value)}
          />
        </label>
        <label>
          <input type="checkbox" checked={observed} onChange={(e) => setObserved(e.target.checked)} /> Вычесть
          измеренный входящий трафик клуба
        </label>
        <button type="button" disabled={!valid || m.busy} onClick={() => void calculate()}>
          Рассчитать план обновлений
        </button>
      </div>
      <Feedback error={m.error} notice={m.notice} />
      {plan && (
        <>
          <p>
            Снимок: {date(plan.at)} · кандидатов {plan.eligible} · исключено {plan.blocked} · до{' '}
            {plan.waveCapacity} ПК в волне.
          </p>
          {plan.networkLoad && (
            <p>
              Телеметрия сети: {plan.networkLoad.freshCount} из {plan.networkLoad.stationCount} ПК · входящий{' '}
              {number(plan.networkLoad.observedDownloadMbps, ' Мбит/с')} · исходящий{' '}
              {number(plan.networkLoad.observedUploadMbps, ' Мбит/с')} · расчётный остаток{' '}
              {number(plan.availableBudgetMbps, ' Мбит/с')}. Включает LAN; не измерение свободного WAN.
            </p>
          )}
          <DataTable
            columns={['ПК', 'Сборка', 'Сравнение', 'Диск / свободно', 'Волна', 'Предварительное состояние']}
          >
            {plan.stations.map((s) => (
              <tr key={s.id}>
                <td>{s.name}</td>
                <td>{s.buildVersion || 'Не определена'}</td>
                <td>
                  {s.buildComparison === 'matches-reference'
                    ? 'Совпадает'
                    : s.buildComparison === 'differs-reference'
                      ? 'Отличается'
                      : s.buildComparison === 'identity-mismatch'
                        ? 'Другой продукт'
                        : 'Не определено'}
                </td>
                <td>
                  {s.installDrive || '—'} · {bytes(s.freeBytes)}
                </td>
                <td>{s.wave ?? '—'}</td>
                <td>
                  {s.state === 'candidate'
                    ? 'Кандидат; свободную станцию подтверждает сотрудник'
                    : s.reasons.map((x) => reasons[x] || x).join(' · ')}
                </td>
              </tr>
            ))}
          </DataTable>
          <p>
            Эталон: {plan.referenceBuild || 'не определён'}. Отличие сборок не доказывает наличие новой
            версии; эталон может быть старее.
          </p>
          <p>
            Порог диска задаётся сотрудником, а не размером патча. План не резервирует канал и не запускает
            обновление. Перед каждой волной нужна повторная проверка станций, версии игры, места на диске и
            фактической занятости. Автоматический запуск недоступен.
          </p>
          <button type="button" disabled={!valid || !plan.eligible || m.busy} onClick={() => void savePlan()}>
            Сохранить план обновления
          </button>
        </>
      )}
      <h3>Сохранённые планы обновления</h3>
      {saved.error ? (
        <p role="status">Не удалось получить планы: {saved.error}</p>
      ) : saved.loading && !saved.data ? (
        <p>Получаем планы…</p>
      ) : !saved.data?.length ? (
        <p>Нет сохранённых планов.</p>
      ) : (
        <div className="settings-stack">
          {saved.data.map((p) => (
            <article className="settings-card" key={p.id}>
              <h4>
                {p.plan.game} · {p.club}
              </h4>
              <p>
                {date(p.created)} · {p.actor} · кандидатов {p.plan.eligible}
              </p>
              {p.runs?.map((run) => (
                <article key={run.id} className="settings-card">
                  <h5>
                    Волна {run.wave} · {run.closed ? 'закрыта' : 'ручное обслуживание / сверка'}
                  </h5>
                  <p>
                    Начало: {date(run.started)} · подтверждено {run.reviews.length} из {run.stationIds.length}
                  </p>
                  {run.pilot && (
                    <p>
                      Разрешение пилота расходовано {date(run.pilot.at)}. Это не подтверждает вызов или
                      загрузку; повтор не разрешён.
                    </p>
                  )}
                  {run.stationIds.map((id) => {
                    const row = p.plan.stations.find((s) => s.id === id),
                      v = run.reviews.find((s) => s.stationId === id);
                    return (
                      <div key={id}>
                        <strong>{row?.name || id}</strong>
                        {v ? (
                          <p>
                            {v.outcome === 'matches-reference'
                              ? 'Сборка совпадает, запуск подтверждён сотрудником'
                              : 'Остановлено без подтверждения'}{' '}
                            · {v.observedBuild || '—'} · {v.note} · {v.actor}
                            {v.scanJobId ? ' · проверка ' + v.scanJobId : ''}
                          </p>
                        ) : (
                          <div className="toolbar">
                            <button
                              type="button"
                              className="secondary"
                              disabled={m.busy || !!run.closed}
                              onClick={() => void scan(p, run, id)}
                            >
                              Запросить проверку ПО · {row?.name || id}
                            </button>
                            <button
                              type="button"
                              disabled={m.busy || !!run.closed}
                              onClick={() => void review(p, run, id, 'matches-reference')}
                            >
                              Сверить итог · {row?.name || id}
                            </button>
                            <button
                              type="button"
                              className="secondary"
                              disabled={m.busy || !!run.closed}
                              onClick={() => void review(p, run, id, 'stopped-unverified')}
                            >
                              Закрыть без подтверждения · {row?.name || id}
                            </button>
                          </div>
                        )}
                      </div>
                    );
                  })}
                  {!run.closed && (
                    <p>
                      После штатного обновления запросите проверку ПО выбранного ПК и дождитесь завершения
                      задания. Для сверки нужен свежий отчёт с ID этого задания. Активная запись не истекает
                      автоматически.
                    </p>
                  )}
                </article>
              ))}
              {p.runs?.some((r) => !r.closed) ? (
                <p>Другая волна не допускается до сверки всех станций.</p>
              ) : p.active ? (
                <>
                  <p>
                    Резерв волны {p.active.wave} · {p.active.stationIds.length} ПК · {p.active.budgetMbps}{' '}
                    Мбит/с до {date(p.active.until)}
                  </p>
                  <button type="button" disabled={m.busy} onClick={() => void start(p)}>
                    Начать ручную волну
                  </button>
                  <button type="button" disabled={m.busy} onClick={() => void release(p)}>
                    Освободить резерв
                  </button>
                </>
              ) : (
                <>
                  <div className="toolbar">
                    {[...new Set(p.plan.stations.flatMap((s) => (s.wave == null ? [] : [s.wave])))].map(
                      (w) => (
                        <button
                          type="button"
                          key={w}
                          disabled={
                            m.busy ||
                            !!p.runs?.some((r) => r.wave === w) ||
                            [
                              ...new Set(
                                p.plan.stations.flatMap((s) =>
                                  s.wave != null && s.wave < w ? [s.wave] : [],
                                ),
                              ),
                            ].some(
                              (prior) =>
                                !p.runs?.some(
                                  (r) =>
                                    r.wave === prior &&
                                    r.closed &&
                                    r.reviews.length === r.stationIds.length &&
                                    r.reviews.every((v) => v.outcome === 'matches-reference'),
                                ),
                            )
                          }
                          onClick={() => void reserve(p, w)}
                        >
                          Резервировать волну {w}
                        </button>
                      ),
                    )}
                  </div>
                  <button
                    type="button"
                    className="secondary"
                    disabled={m.busy}
                    onClick={() => void remove(p)}
                  >
                    Удалить план
                  </button>
                </>
              )}
              <GameBackupPanel key={p.id + ':' + p.plan.referenceBuild} saved={p} {...props} />
              <details>
                <summary>Состав волн</summary>
                {p.plan.stations
                  .filter((s) => s.wave != null)
                  .map((s) => (
                    <p key={s.id}>
                      {s.name} · волна {s.wave} · {s.buildVersion || 'Сборка неизвестна'}
                    </p>
                  ))}
              </details>
            </article>
          ))}
        </div>
      )}
      <p>
        Один логический резерв или активная ручная волна на клуб. Для старта нужны эталон, порог диска и
        полный учёт нагрузки. Закрытие без подтверждения останавливает продвижение этого плана. Автоматический
        запуск загрузок не реализован.
      </p>
    </section>
  );
}
