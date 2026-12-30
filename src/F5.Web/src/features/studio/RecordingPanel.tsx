import { commandId } from '../../config/commands.ts';
import { type PageProps, useFleet } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { downloadJson } from '../../shared/files/download';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { useEffect, useRef, useState } from 'react';
import {
  ArrowDown,
  ArrowUp,
  ArrowLeft,
  Check,
  Save,
  AppWindow,
  CircleDot,
  Download,
  Monitor,
  MousePointer2,
  PanelsTopLeft,
  Pause,
  Play,
  Square,
  Trash2,
} from 'lucide-react';
import { ApiError, deleteAdmin, messageOf, writeAdmin } from '../../shared/api/api';
import { ScenarioTargets } from './ScenarioTargets';
import { usePlayback, PlaybackResults } from './Playback';
import { prepareTargets } from '../stations/commands/targets';
import { StationSelect } from '../../shared/stations/TelemetryUi';
import { WorkerStatus } from '../stations/StationReadiness';
import './recording.css';

type Step = {
  atMs: number;
  kind: 'button' | 'tab' | 'shortcut';
  name: string;
  window: string;
  automationId: string;
  application?: string | null;
  windowIndex?: number | null;
};
type Frame = {
  id: string;
  phase: string;
  steps: Step[];
  sha256?: string;
  application?: string;
  error?: string;
  hint?: string;
};
type Report = { target: string; command: string; frame: Frame; completed?: number };
type Lease = { path: string; leaseId: string };
const targets = [
  ['application', 'Окно приложения'],
  ['free', 'Свободный режим'],
  ['mouse', 'Мышь'],
  ['sound', 'Звук'],
  [commandId.UpdateGhub, 'Logitech G HUB'],
  [commandId.UpdateNvidiaApp, 'NVIDIA App'],
  [commandId.UpdateNvidiaDriver, 'Драйвер NVIDIA'],
  ...[
    ['steam', 'Steam'],
    ['epic', 'Epic Games Launcher'],
    ['riot', 'Riot Client'],
    ['battlenet', 'Battle.net'],
    ['tlauncher', 'TLauncher'],
    ['ea-app', 'EA app'],
    ['ubisoft', 'Ubisoft Connect'],
    ['gog', 'GOG GALAXY'],
  ].map(([key, title]) => ['update-launcher-' + key, 'Установщик · ' + title]),
];
const phases: Record<string, string> = {
  requested: 'Подключение',
  waiting: 'Выбор окна на ПК',
  playing: 'Выполняется',
  recording: 'Идёт запись',
  paused: 'Пауза',
  stopped: 'Запись завершена',
  failed: 'Запись прервана',
};
const hints: Record<string, string> = {
  waiting: 'Дождитесь подключения к окну на ПК.',
  focus: 'Покажите выбранное окно на переднем плане. Действия в других окнах пропускаются.',
  missed: 'Один из элементов стал недоступен. Проверьте последовательность.',
  listening: 'Окно подключено. Выполняйте действия на станции.',
};
const reasons: Record<string, string> = {
  expired: 'Станция не ответила вовремя или истёк срок записи.',
  cancelled: 'Оператор отменил запись.',
  busy: 'Станция занята или заблокирована.',
  unavailable: 'Не удалось прочитать окно через FlaUI. Проверьте подключение и сеанс.',
  unsupported: 'Окно не предоставляет события UI Automation.',
  package: 'Не удалось проверить или открыть установщик. Проверьте файл и подпись издателя.',
};
const guid = () =>
  Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) => b.toString(16).padStart(2, '0')).join('');
const complete = (f: Frame) => ['stopped', 'failed'].includes(f.phase);
const timestamp = (ms: number) =>
  [Math.floor(ms / 60000), Math.floor(ms / 1000) % 60].map((n) => String(n).padStart(2, '0')).join(':');

export type SavedRecording = {
  key: string;
  revision: number;
  name: string;
  target: string;
  steps: Step[];
  updatedAt: string;
  application?: string;
  sha256?: string;
};
const stepLabels = { tab: 'Выбрать вкладку', button: 'Нажать кнопку', shortcut: 'Выделить ярлык' };
function stepApp(s: Step) {
  const app = s.application?.trim() || (s.kind === 'shortcut' ? 'Рабочий стол' : 'Приложение не определено');
  return s.windowIndex && s.windowIndex > 1 ? app + ' · окно ' + s.windowIndex : app;
}
function recordingHint(frame: Frame | undefined, free: boolean) {
  if (frame?.phase === 'requested') return 'Ожидаем Agent. Проверьте запрос Windows на ПК.';
  if (frame?.phase === 'paused')
    return frame.hint === 'local-pause' ? 'Продолжите запись на ПК.' : 'Запись приостановлена.';
  if (frame?.phase === 'waiting')
    return free ? 'Подтвердите запись на выбранной станции.' : 'На ПК выберите окно для записи.';
  if (frame?.hint === 'missed') return hints.missed;
  if (free) return 'Переключайте окна на ПК вручную. Записываются кнопки, вкладки и выбор ярлыков.';
  return hints[frame?.hint || ''] || 'Перейдите в выбранное окно на ПК.';
}
const eligible = (s: Station) => s.online && s.serviceOnline && s.automationStatus === 'on-demand';
export function RecordingPanel({
  draft,
  back,
  ...props
}: PageProps & { draft?: SavedRecording; back: () => void }) {
  const { session, onExpire } = props;
  const fleet = useFleet<Station>(props, 8000);
  const [selection, setSelection] = useState<string[]>([]),
    pc = selection.length === 1 ? selection[0] : '',
    [target, setTarget] = useState(draft?.target || 'application');
  const [saved, setSaved] = useState(draft),
    [title, setTitle] = useState(draft?.name || '');
  const [source, setSource] = useState<Frame>(),
    [order, setOrder] = useState<number[]>(draft?.steps.map((_, i) => i) || []);
  const [selected, pick] = useState(0),
    [report, setReport] = useState<Report>(),
    [lease, setLease] = useState<Lease>();
  const [notice, setNotice] = useState(''),
    [error, setError] = useState(''),
    [busy, setBusy] = useState(false);
  const current = useRef<Lease | undefined>(undefined),
    sequence = useRef(0);
  const playback = usePlayback(props, fleet.refresh);
  const plan = prepareTargets(selection, fleet.data || [], (pc) =>
    eligible(pc) ? null : 'ПК недоступен для воспроизведения.',
  );
  const station = fleet.data?.find((s) => s.id === pc);
  const frame = report?.frame,
    running = !!lease || playback.running,
    pending = report?.command === 'stop' && running;
  const free = target === 'free',
    installer = target.startsWith('update-'),
    launcher = target.startsWith('update-launcher-'),
    dialog = target === 'mouse' || target === 'sound';
  const locked = busy || running,
    available = station && eligible(station) && !fleet.error && !locked;
  const origin = source?.steps || saved?.steps || [],
    steps = order.map((i) => origin[i]);
  const live = !!lease;
  const displayed = live ? frame?.steps || [] : steps;
  const application = free
    ? 'Несколько окон'
    : live
      ? frame?.application
      : source?.application || saved?.application;
  const sha256 = source?.sha256 || saved?.sha256;
  const dirty =
    !!source ||
    title !== (saved?.name || '') ||
    order.length !== origin.length ||
    order.some((n, i) => n !== i);
  const canSave = !locked && dirty && steps.length > 0 && !!title.trim();
  function failure(e: unknown) {
    if (e instanceof ApiError && e.status === 401) onExpire();
    setError(messageOf(e));
  }
  function accept(ticket: Lease, result: Report, n: number) {
    if (current.current !== ticket || n !== sequence.current) return;
    setReport(result);
    setError('');
    const frame = result.frame;
    if (!complete(frame)) return;
    current.current = undefined;
    setLease(undefined);
    fleet.refresh();
    if (frame.phase === 'failed') {
      setError(reasons[frame.error || ''] || 'Сеанс прерван.');
    } else if (frame.steps.length) {
      setSource(frame);
      setOrder(frame.steps.map((_, i) => i));
      pick(0);
      setTitle((old) => old || frame.application || (free ? 'Несколько окон' : 'Новая запись'));
      setNotice('Проверьте порядок и сохраните запись в течение 15 минут.');
    } else setError('Действий не получено. Проверьте активное окно и повторите запись.');
  }
  async function control(command: string) {
    if (busy) return;
    const start = command === 'start';
    if (start && !available) return;
    if (
      command === 'start' &&
      steps.length &&
      !(await askConfirm(
        'Заменить шаги после успешной записи? Сохранённая версия останется до сохранения изменений.',
      ))
    )
      return;
    const ticket = start ? { path: '/agents/' + pc + '/recording', leaseId: guid() } : current.current;
    if (!ticket) return;
    if (start) {
      playback.clear();
      current.current = ticket;
      setReport(undefined);
    }
    const n = ++sequence.current;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      const r = await writeAdmin<Report>(ticket.path, session, {
        leaseId: ticket.leaseId,
        command,
        ...(command === 'start' ? { target } : {}),
      });
      if (current.current !== ticket) return;
      if (start) setLease(ticket);
      accept(ticket, r, n);
    } catch (e) {
      if (start) current.current = undefined;
      failure(e);
    } finally {
      setBusy(false);
    }
  }
  useEffect(() => {
    function leave() {
      const ticket = current.current;
      if (!ticket) return;
      current.current = undefined;
      setLease(undefined);
      void writeAdmin(ticket.path, session, { leaseId: ticket.leaseId, command: 'stop' }).catch(() => {});
    }
    window.addEventListener('pagehide', leave);
    return () => {
      window.removeEventListener('pagehide', leave);
      leave();
    };
  }, [session]);
  useEffect(() => {
    if (!lease || busy) return;
    const ticket = lease,
      abort = new AbortController();
    let timer = 0;
    async function poll() {
      const n = ++sequence.current;
      try {
        const r = await writeAdmin<Report>(
          ticket.path,
          session,
          { leaseId: ticket.leaseId, command: 'read' },
          abort.signal,
        );
        if (!abort.signal.aborted) accept(ticket, r, n);
      } catch (e) {
        if (abort.signal.aborted) return;
        failure(e);
        if (e instanceof ApiError && [401, 404].includes(e.status)) {
          current.current = undefined;
          setLease(undefined);
          setError(reasons.expired);
          return;
        }
      }
      if (!abort.signal.aborted && current.current === ticket) timer = window.setTimeout(poll, 1000);
    }
    timer = window.setTimeout(poll, 500);
    return () => {
      abort.abort();
      window.clearTimeout(timer);
    };
  }, [lease, busy, session]);
  function edit(offset: number) {
    const next = order.slice(),
      [step] = next.splice(selected, 1);
    if (offset) next.splice(selected + offset, 0, step);
    pick(Math.max(0, Math.min(selected + offset, next.length - 1)));
    setOrder(next);
    setNotice('');
  }
  async function remove() {
    if (
      locked ||
      !saved ||
      !(await askConfirm('Удалить запись «' + saved.name + '»? Ранее запущенные сценарии продолжат работу.'))
    )
      return;
    setBusy(true);
    setError('');
    try {
      await deleteAdmin('/recordings/' + saved.key + '?revision=' + saved.revision, session);
      back();
    } catch (e) {
      failure(e);
      setBusy(false);
    }
  }
  async function save() {
    if (!canSave) return;
    setBusy(true);
    setError('');
    try {
      const result = await writeAdmin<SavedRecording>('/recordings', session, {
        key: saved?.key || guid(),
        revision: saved?.revision || 0,
        name: title.trim(),
        order,
        recordingId: source?.id,
      });
      setSaved(result);
      setTitle(result.name);
      setSource(undefined);
      setOrder(result.steps.map((_, i) => i));
      setNotice('Сценарий сохранён');
    } catch (e) {
      failure(e);
    } finally {
      setBusy(false);
    }
  }
  function scenario() {
    return {
      Schema: 1,
      Kind: target,
      Sha256: sha256,
      Steps: steps.map((s) => ({ Window: s.window, Name: s.name, AutomationId: s.automationId })),
    };
  }
  function download() {
    const output = installer ? scenario() : { schema: 1, kind: 'manual-guide', application, steps };
    downloadJson('F5-' + target + '.json', output);
  }
  async function submit() {
    if (!steps.length || locked) return;
    if (
      installer &&
      !(await askConfirm(
        'Утвердить показанные действия для этого SHA-256? Сценарий с таким же хешем будет заменён.',
      ))
    )
      return;
    setBusy(true);
    setError('');
    try {
      if (dialog) {
        await writeAdmin('/guest-scenario-drafts', session, {
          key: guid(),
          revision: 0,
          scenarioId: null,
          name: title.trim() || null,
          description: null,
          dialog: target,
          days: 7,
          steps: steps.map(({ kind, name }) => ({ kind, name })),
        });
        setNotice('Черновик доступен в списке сценариев.');
      } else if (installer && !launcher) {
        await writeAdmin('/scenarios', session, scenario());
        setNotice('Опубликовано для проверенного установщика с тем же SHA-256.');
      }
    } catch (e) {
      failure(e);
    } finally {
      setBusy(false);
    }
  }
  const recording = frame?.phase === 'recording',
    paused = frame?.phase === 'paused';
  const currentStep =
    playback.running && playback.results.length === 1
      ? playback.results[0].completed || 0
      : live
        ? displayed.length - 1
        : selected;
  const chain = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const panel = chain.current;
    const row = panel?.querySelector('button[aria-pressed=true]');
    if (!panel || !row) return;
    const area = panel.getBoundingClientRect(),
      step = row.getBoundingClientRect();
    if (step.bottom > area.bottom) panel.scrollTop += step.bottom - area.bottom + 10;
    else if (step.top < area.top) panel.scrollTop -= area.top - step.top + 10;
  }, [currentStep, displayed.length]);
  return (
    <section className="studio-flow">
      <div className="section-heading">
        <button
          className="secondary"
          disabled={busy}
          onClick={async () => {
            if ((!dirty && !running) || (await askConfirm('Выйти без сохранения и завершить сеанс?'))) back();
          }}
        >
          <ArrowLeft size={16} />К сценариям
        </button>
        <div className="toolbar">
          {saved && (
            <button
              className="secondary"
              aria-label="Удалить запись"
              title="Удалить запись"
              disabled={locked}
              onClick={() => void remove()}
            >
              <Trash2 size={16} />
            </button>
          )}
          {!!steps.length && (
            <button className="secondary" disabled={locked} onClick={download}>
              <Download size={16} />
              JSON
            </button>
          )}
          <button disabled={!canSave} onClick={() => void save()}>
            <Save size={16} />
            Сохранить
          </button>
        </div>
      </div>
      {(error || fleet.error) && (
        <p className="rec-notice" role="alert">
          {error || fleet.error}
        </p>
      )}
      {notice && (
        <p className="rec-notice" role="status">
          {notice}
        </p>
      )}
      <PlaybackResults key={playback.runId} rows={playback.results} />
      <div className="recorder">
        <article className="panel rec-board">
          <div className="section-heading">
            <input
              aria-label="Название сценария"
              placeholder="Название сценария"
              value={title}
              maxLength={80}
              disabled={locked}
              onChange={(e) => {
                setTitle(e.target.value);
                setNotice('');
              }}
            />
            <small>Шаги · {displayed.length} / 40</small>
          </div>
          <div className="rec-chain" ref={chain} aria-label="Блок-схема">
            <strong>
              {free ? <PanelsTopLeft size={16} /> : <AppWindow size={16} />}
              {application || 'Начало'}
            </strong>
            {!displayed.length && (
              <div className="rec-empty">
                <MousePointer2 size={26} />
                <b>{running ? 'Ожидаем первое действие' : 'Запишите действия на ПК'}</b>
                <span>
                  {free
                    ? 'Нажимайте кнопки, выбирайте вкладки и ярлыки.'
                    : 'Выберите станцию и приложение. Здесь появятся шаги.'}
                </span>
              </div>
            )}
            {displayed.map((s, i) => (
              <div key={i}>
                <ArrowDown size={16} />
                <button aria-pressed={i === currentStep} disabled={running} onClick={() => pick(i)}>
                  <span className="rec-number">{i + 1}</span>
                  <span>
                    {free && <small className="rec-app">{stepApp(s)}</small>}
                    <small>{stepLabels[s.kind]}</small>
                    {s.name}
                  </span>
                  <small>{timestamp(s.atMs)}</small>
                </button>
              </div>
            ))}
            <ArrowDown size={16} />
            <strong>
              <Check size={16} />
              Готово
            </strong>
          </div>
        </article>
        <aside>
          <section className="panel">
            <div className="section-heading">
              <h3>
                <Monitor size={18} />
                Станция
              </h3>
              {live && (
                <span className="rec-phase" data-phase={frame?.phase}>
                  {pending
                    ? 'Завершаем…'
                    : frame?.phase === 'waiting' && free
                      ? 'Подтверждение'
                      : frame && phases[frame.phase]}
                </span>
              )}
            </div>
            {saved && !installer ? (
              <ScenarioTargets
                {...props}
                stations={fleet.data || []}
                label="ПК для записи или запуска"
                allowed={eligible}
                selected={selection}
                change={(ids) => {
                  setSelection(ids);
                  playback.clear();
                }}
                disabled={locked || !!fleet.error}
              />
            ) : (
              <StationSelect
                label="ПК для записи или запуска"
                value={pc}
                onChange={(id) => setSelection(id ? [id] : [])}
                stations={fleet.data || []}
                available={eligible}
                disabled={locked}
              />
            )}
            {!saved && !source && (
              <label className="rec-source">
                Источник
                <select value={target} onChange={(e) => setTarget(e.target.value)} disabled={locked}>
                  {targets.map(([key, label]) => (
                    <option key={key} value={key}>
                      {label}
                    </option>
                  ))}
                </select>
              </label>
            )}
            {free && (saved || source) && (
              <small className="rec-mode">
                <PanelsTopLeft size={15} />
                Свободный режим
              </small>
            )}
            {station && !running && !eligible(station) && <WorkerStatus pc={station} />}
            {playback.running ? (
              <button className="rec-stop" onClick={playback.stop}>
                <Square size={15} />
                Остановить воспроизведение
              </button>
            ) : !running ? (
              <>
                <button
                  className={saved ? 'secondary' : ''}
                  disabled={!available}
                  onClick={() => void control('start')}
                >
                  <CircleDot size={17} />
                  {steps.length ? 'Перезаписать' : 'Начать запись'}
                </button>
                {steps.length > 0 && !installer && (
                  <button
                    disabled={locked || !!fleet.error || !plan.ids.length || dirty || !saved}
                    onClick={() => {
                      if (!saved || dirty || locked || fleet.error) return;
                      setNotice('');
                      setError('');
                      void playback.play(saved, plan.ready, plan.skipped, plan.omitted, fleet.data || []);
                    }}
                  >
                    <Play size={16} />
                    Воспроизвести
                  </button>
                )}
                <small>
                  {installer
                    ? 'Подтвердите запуск установщика на ПК. Установка реальная.'
                    : dirty && steps.length
                      ? 'Сохраните изменения перед запуском.'
                      : free
                        ? 'Подтвердите запрос на ПК. Во время записи и запуска переключайте окна вручную.'
                        : 'На ПК подтвердите запрос и перейдите в нужное окно.'}
                </small>
              </>
            ) : (
              <>
                <p role="status">{recordingHint(frame, free)}</p>
                {(recording || paused) && (
                  <button
                    className="secondary"
                    disabled={busy || pending || frame?.hint === 'local-pause'}
                    onClick={() => void control(paused ? 'resume' : 'pause')}
                  >
                    {paused ? <Play size={16} /> : <Pause size={16} />}
                    {paused ? 'Продолжить' : 'Пауза'}
                  </button>
                )}
                <button className="rec-stop" disabled={busy || pending} onClick={() => void control('stop')}>
                  <Square size={15} />
                  Остановить
                </button>
              </>
            )}
            <details>
              <summary>Как это работает</summary>
              <p>
                До 40 действий за 15 минут.{' '}
                {free
                  ? 'Кнопки и вкладки разных приложений, выбор ярлыков на рабочем столе. Панель записи остаётся на экране ПК.'
                  : 'Кнопки и вкладки одного окна, выбор ярлыков на рабочем столе.'}{' '}
                Доступность зависит от поддержки UI Automation. Текст полей и ввод с клавиатуры не
                сохраняются.
              </p>
            </details>
          </section>
          {!running && steps[selected] && (
            <section className="panel">
              <h3>
                Шаг {selected + 1} · {stepLabels[steps[selected].kind]}
              </h3>
              {free && <small className="rec-app">{stepApp(steps[selected])}</small>}
              <b>{steps[selected].name}</b>
              {steps[selected].window && <small>{steps[selected].window}</small>}
              <div className="rec-tools">
                <button
                  className="secondary"
                  disabled={busy || !selected}
                  aria-label="Выше"
                  onClick={() => edit(-1)}
                >
                  <ArrowUp size={16} />
                </button>
                <button
                  className="secondary"
                  disabled={busy || selected === steps.length - 1}
                  aria-label="Ниже"
                  onClick={() => edit(1)}
                >
                  <ArrowDown size={16} />
                </button>
                <button
                  className="secondary"
                  disabled={busy || steps.length <= 1}
                  aria-label="Удалить шаг"
                  onClick={() => edit(0)}
                >
                  <Trash2 size={16} />
                </button>
              </div>
            </section>
          )}
          {!running && steps.length > 0 && (installer || dialog) && (
            <section className="panel">
              {sha256 && <small className="rec-hash">SHA-256 · {sha256}</small>}
              {launcher && (
                <small>Для лаунчера импортируйте JSON в локальный редактор и утвердите его на станции.</small>
              )}
              {dialog && steps.length > 4 && (
                <small>В гостевом черновике допускается до четырёх шагов.</small>
              )}
              {!launcher && (
                <button
                  className="secondary"
                  disabled={busy || (dialog && steps.length > 4)}
                  onClick={() => void submit()}
                >
                  {dialog ? 'Создать гостевой черновик' : 'Утвердить и опубликовать'}
                </button>
              )}
            </section>
          )}
        </aside>
      </div>
    </section>
  );
}
