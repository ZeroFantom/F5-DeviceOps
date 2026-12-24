import { type PageProps, useFleet } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { SelectField } from '../../shared/ui/WorkspaceUi';
import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, messageOf, writeAdmin } from '../../shared/api/api';
import { StationSelect, stationAvailable, date, number } from '../../shared/stations/TelemetryUi';

interface Answer {
  answer: string;
  evidence: { source: string; data: unknown }[];
  modelGenerated: true;
  verified: false;
  readOnly: true;
}
interface Turn {
  id: number;
  question: string;
  scope: string;
  response: Answer;
  at: string;
}
const gameOptions = [
  ['cs2', 'Counter-Strike 2'],
  ['dota2', 'Dota 2'],
  ['r5apex', 'Apex Legends'],
  ['valorant-win64-shipping', 'VALORANT'],
  ['tslgame', 'PUBG'],
  ['fortniteclient-win64-shipping', 'Fortnite'],
  ['robloxplayerbeta', 'Roblox'],
  ['cod', 'Call of Duty'],
  ['phasmophobia', 'Phasmophobia'],
  ['gta5', 'GTA V'],
  ['overwatch', 'Overwatch 2'],
];
const names: Record<string, string> = {
  f5_admin_fleet_health: 'Состояние парка',
  f5_admin_workers: 'Фоновые задачи',
  f5_admin_diagnostics: 'Диагностические события',
  station: 'Выбранная станция',
  performance: 'Игровая производительность',
};
type Evidence = Answer['evidence'][number];
const record = (v: unknown): Record<string, unknown> =>
  v !== null && typeof v === 'object' && !Array.isArray(v) ? (v as Record<string, unknown>) : {};
const numeric = (v: unknown) => (typeof v === 'number' && Number.isFinite(v) ? v : null);
const textList = (v: unknown) =>
  Array.isArray(v) ? v.filter((x): x is string => typeof x === 'string').slice(0, 12) : [];
function EvidenceCard({ ev }: { ev: Evidence }) {
  const data = record(ev.data),
    stations = record(data.stations),
    frames = record(data.frameMetrics),
    hardware = record(data.hardware),
    network = record(data.network),
    restarts = record(data.restarts);
  const measurements: { label: string; value: string }[] = [];
  const add = (label: string, v: unknown, suffix = '') =>
    measurements.push({ label, value: number(numeric(v), suffix) });
  const yesNo = (v: unknown) => (v === true ? 'На связи' : v === false ? 'Нет связи' : 'Неизвестно');
  if (ev.source === 'f5_admin_fleet_health') {
    add('Станций', stations.total);
    add('Agent и Service', stations.bothOnline);
    add('Без связи', stations.neitherOnline);
    add('Состояние неизвестно', stations.healthUnknown);
  } else if (ev.source === 'station') {
    measurements.push(
      { label: 'Agent', value: yesNo(data.agentOnline) },
      { label: 'Service', value: yesNo(data.serviceOnline) },
    );
    add('Индекс состояния', data.healthScore, '%');
    add('Покрытие', data.coverage, '%');
    add('События Kernel-Power', restarts.kernelPowerSignals);
  } else if (ev.source === 'performance') {
    const samples = numeric(frames.samples ?? data.samples);
    add('Замеров FPS', samples);
    add('Средний FPS', samples !== null && samples > 0 ? (frames.fps ?? data.fps) : null);
    add('Изменение FPS', samples !== null && samples > 0 ? frames.fpsChangePercent : null, '%');
    add('Текущий CPU', hardware.fresh === true ? hardware.cpuPercent : null, '%');
    add('Текущий GPU', hardware.fresh === true ? hardware.gpuMaxPercent : null, '%');
    add('Приём сети', network.fresh === true ? network.downloadMbps : null, ' Мбит/с');
  }
  const limits = textList(data.limitations),
    recommendations = textList(data.recommendations);
  return (
    <details className="ai-source">
      <summary>{names[ev.source] || ev.source}</summary>
      {typeof data.at === 'string' && <small>Снимок источника: {date(data.at)}</small>}
      {measurements.length > 0 && (
        <dl className="ai-source-metrics">
          {measurements.map((m) => (
            <div key={m.label}>
              <dt>{m.label}</dt>
              <dd>{m.value}</dd>
            </div>
          ))}
        </dl>
      )}
      {ev.source === 'performance' && numeric(frames.samples ?? data.samples) === 0 && (
        <p>Нет замеров FPS. Это не означает нулевой FPS или нормальную производительность.</p>
      )}
      {limits.length > 0 && (
        <div className="ai-source-notes">
          <strong>Ограничения источника</strong>
          <ul>
            {limits.map((x, i) => (
              <li key={i}>{x}</li>
            ))}
          </ul>
        </div>
      )}
      {recommendations.length > 0 && (
        <div className="ai-source-notes">
          <strong>Правила диагностики сервера</strong>
          <ul>
            {recommendations.map((x, i) => (
              <li key={i}>{x}</li>
            ))}
          </ul>
        </div>
      )}
      <small>Исходные данные сервера (JSON)</small>
      <pre className="ai-evidence">{JSON.stringify(ev.data, null, 2)}</pre>
    </details>
  );
}
export function AdminAiChat(props: PageProps) {
  const { session, onExpire } = props;
  const fleet = useFleet<Station>(props, 10000),
    stations = fleet.data || [];
  const [station, setStation] = useState(''),
    [game, setGame] = useState(''),
    [question, setQuestion] = useState(''),
    [consent, setConsent] = useState(false),
    [turns, setTurns] = useState<Turn[]>([]),
    [busy, setBusy] = useState(false),
    [error, setError] = useState(''),
    [notice, setNotice] = useState('');
  const pending = useRef<AbortController | null>(null),
    sequence = useRef(0);
  useEffect(
    () => () => {
      pending.current?.abort();
      pending.current = null;
    },
    [],
  );
  const target = stations.find((s) => s.id === station),
    validScope = !station || (!!target && stationAvailable(target) && !fleet.error);
  const canSend =
    !busy &&
    validScope &&
    consent &&
    question.trim().length >= 3 &&
    question.trim().length <= 600 &&
    !/[\x00-\x1f\x7f-\x9f]/.test(question.trim());
  function cancel() {
    pending.current?.abort();
    pending.current = null;
    setBusy(false);
    setNotice('Ожидание ответа отменено. Остановка вычислений внутри LM Studio не подтверждена.');
  }
  async function send(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!canSend || pending.current) return;
    const controller = new AbortController();
    pending.current = controller;
    setBusy(true);
    setError('');
    setNotice('');
    const text = question.trim(),
      scope = target
        ? target.name + (game ? ' · ' + (gameOptions.find((x) => x[0] === game)?.[1] || game) : '')
        : 'Весь клуб';
    const id = ++sequence.current;
    setConsent(false);
    try {
      const response = await writeAdmin<Answer>(
        '/diagnostics/ai-ask',
        session,
        {
          question: text,
          confirmLocal: true,
          ...(station ? { stationId: station } : {}),
          ...(station && game ? { gameKey: game } : {}),
        },
        controller.signal,
      );
      if (controller.signal.aborted || pending.current !== controller) return;
      if (
        response.modelGenerated !== true ||
        response.verified !== false ||
        response.readOnly !== true ||
        typeof response.answer !== 'string' ||
        !Array.isArray(response.evidence)
      )
        throw new Error('Неподдерживаемый ответ Admin AI.');
      setTurns((old) =>
        [...old, { id, question: text, scope, response, at: new Date().toISOString() }].slice(-10),
      );
      setQuestion('');
    } catch (e) {
      if (!controller.signal.aborted && pending.current === controller) {
        if (e instanceof ApiError && e.status === 401) onExpire();
        else setError(messageOf(e));
      }
    } finally {
      if (pending.current === controller) {
        pending.current = null;
        setBusy(false);
      }
    }
  }
  return (
    <div className="settings-stack admin-ai-chat">
      <section className="panel">
        <div className="section-heading">
          <div>
            <h2>Локальный помощник</h2>
            <p>Только чтение · ответы не проверены · без запуска команд</p>
          </div>
        </div>
        <div className="toolbar">
          <StationSelect
            stations={stations}
            value={station}
            onChange={(v) => {
              setStation(v);
              setGame('');
              setConsent(false);
            }}
            all
            disabled={busy || !!fleet.error}
          />
          <SelectField
            label="Игра"
            value={game}
            disabled={busy || !station || !validScope}
            onChange={(v) => {
              setGame(v);
              setConsent(false);
            }}
            options={[
              { value: '', label: 'Без выбора игры' },
              ...gameOptions.map(([value, label]) => ({ value, label })),
            ]}
          />
        </div>
        {fleet.error && <p role="alert">Список станций недоступен: {fleet.error}</p>}
        {!validScope && <p role="alert">Выберите зарегистрированную станцию заново.</p>}
        <p>
          Каждый вопрос анализируется отдельно. Вопрос и выбранные измерения передаются локальной модели на
          сервере. Не вводите пароли или персональные данные.
        </p>
      </section>
      <section className="panel ai-conversation" aria-label="История Admin AI">
        <div className="section-heading">
          <h2>Диалог</h2>
          <button
            className="secondary"
            type="button"
            disabled={busy || !turns.length}
            onClick={() => setTurns([])}
          >
            Очистить историю
          </button>
        </div>
        {!turns.length && (
          <p>Спросите о доступности парка, сбоях выбранного ПК или производительности игры.</p>
        )}
        {turns.map((t) => (
          <article key={t.id} className="settings-card ai-turn">
            <small>
              {t.scope} · {date(t.at)}
            </small>
            <h3>Вы</h3>
            <p className="ai-text">{t.question}</p>
            <h3>Admin AI · непроверенный вывод</h3>
            <p className="ai-text">{t.response.answer}</p>
            <h4>Фактические источники</h4>
            <small>
              {t.response.evidence.length} источников · вывод модели не является подтверждённым диагнозом.
            </small>
            {t.response.evidence.map((ev, i) => (
              <EvidenceCard key={i} ev={ev} />
            ))}
            {!t.response.evidence.length && <p>Сервер не вернул свидетельств для этого ответа.</p>}
          </article>
        ))}
        {busy && <p role="status">Локальная модель анализирует данные…</p>}
        {notice && <p role="status">{notice}</p>}
        {error && (
          <p role="alert" className="feedback error">
            {error}
          </p>
        )}
      </section>
      <form className="panel settings-form" onSubmit={send}>
        <label>
          Вопрос
          <textarea
            aria-label="Вопрос"
            rows={3}
            value={question}
            maxLength={600}
            disabled={busy}
            onChange={(e) => {
              setQuestion(e.target.value);
              setConsent(false);
            }}
            placeholder="Например, почему снизился FPS на выбранном ПК?"
          />
        </label>
        <small>{question.length}/600 · одна строка в запросе</small>
        <label className="check-label consent-row">
          <input
            type="checkbox"
            checked={consent}
            disabled={busy}
            onChange={(e) => setConsent(e.target.checked)}
          />{' '}
          Разрешаю передать этот запрос локальной модели на сервере.
        </label>
        <div className="toolbar">
          <button type="submit" disabled={!canSend}>
            Отправить
          </button>
          {busy && (
            <button type="button" className="secondary" onClick={cancel}>
              Отменить запрос
            </button>
          )}
        </div>
      </form>
    </div>
  );
}
