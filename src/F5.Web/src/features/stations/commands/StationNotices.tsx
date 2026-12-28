import { type useMutation } from '../../../shared/hooks/useMutation';
import { type Station } from '../../../shared/stations/types';
import { minimum, supportsVersion } from '../../../config/compatibility';
import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { ArrowLeft, Check, LockKeyhole, RotateCcw, Send, X } from 'lucide-react';
import { readAdmin, writeAdmin, type Session } from '../../../shared/api/api';
import { linuxIssue } from '../../../shared/stations/LinuxStation';
import { DataTable } from '../../../shared/ui/DataTable';
import { useCommandScope } from './useCommandScope';
import './station-notices.css';

const modes = {
  toast: { label: 'Обычное уведомление', hint: 'Справа вверху · без блокировки', max: 300 },
  center: { label: 'Важное уведомление', hint: 'Поверх приложения · условная блокировка до 30 с', max: 30 },
};
export type NoticeKind = keyof typeof modes;
interface Recipient extends Station {
  snapshot?: { agentVersion?: string; os?: string } | null;
}
interface Props {
  value: NoticeKind | null;
  change: (mode: NoticeKind | null) => void;
  session: Session;
  targets: Recipient[];
  recipients: ReactNode;
  fresh: boolean;
  missing: number;
  action: ReturnType<typeof useMutation>;
}
type Outcome = { id: string; status: string; batch?: string };
type Report = { receivedAt: string; mode: NoticeKind; seconds: number; rows: (Outcome & { name: string })[] };
const statuses: Record<string, string> = {
  linux: 'Режим агента Linux не поддерживает показ',
  queued: 'В очереди',
  shown: 'Показано · отчёта о вводе пока нет',
  blocked: 'Показано · Windows приняла ограничение, ждём возврата управления',
  released: 'Показано · Windows подтвердила ограничение и его снятие',
  'release-unknown': 'Показано · снятие ограничения не подтверждено',
  denied: 'Показано · Windows отклонила ограничение ввода',
  focus: 'Показано без ограничения · фокус остался у другого окна',
  scroll: 'Показано без ограничения · текст требует прокрутки',
  desktop: 'Показано без ограничения · изменился рабочий стол или сеанс',
  timeout: 'Показано без ограничения · время ожидания истекло',
  unavailable: 'Показано · состояние ввода неизвестно',
  expired: 'Срок доставки истёк · показ не подтверждён',
  offline: 'Агент не в сети',
  busy: 'Очередь уведомлений заполнена',
  cooldown: 'Важное уведомление уже отправляли за последнюю минуту',
  skipped: 'Обновите агент до ' + minimum.noticeDuration,
  unknown: 'Нет подтверждения сервера',
};
function supportsDuration(version = '') {
  return supportsVersion(version, minimum.noticeDuration, true);
}

export function StationNotices(props: Props) {
  const { value, change, action } = props;
  return (
    <div className="station-notices">
      <div className="notice-modes" role="group" aria-label="Уведомления для гостей">
        {(['toast', 'center'] as const).map((mode) => (
          <button
            type="button"
            className="secondary notice-choice"
            key={mode}
            aria-label={modes[mode].label}
            data-mode={mode}
            aria-pressed={value === mode}
            disabled={action.busy}
            onClick={() => change(mode)}
          >
            <span className="notice-icon" aria-hidden="true">
              <i />
            </span>
            <span>
              <strong>{modes[mode].label}</strong>
              <small>{modes[mode].hint}</small>
            </span>
            {mode === value && <Check size={18} aria-hidden="true" />}
          </button>
        ))}
      </div>
      {value && <NoticeComposer {...props} mode={value} />}
    </div>
  );
}

function NoticePreview({ mode, text, seconds }: { mode: NoticeKind; text: string; seconds: number }) {
  const [repeat, replay] = useState(0),
    [remaining, remainingMs] = useState(0);
  useEffect(() => {
    if (!seconds) {
      remainingMs(0);
      return;
    }
    const deadline = performance.now() + seconds * 1000;
    remainingMs(seconds * 1000);
    const timer = window.setInterval(() => {
      const ms = Math.max(0, deadline - performance.now());
      remainingMs(ms);
      if (!ms) window.clearInterval(timer);
    }, 100);
    return () => window.clearInterval(timer);
  }, [seconds, repeat, mode, text]);
  return (
    <section className="notice-preview" aria-label="Предпросмотр уведомления">
      <div className="notice-line">
        <strong>Предпросмотр</strong>
        <button type="button" className="secondary" disabled={!seconds} onClick={() => replay((n) => n + 1)}>
          <RotateCcw aria-hidden="true" size={14} />
          Повторить просмотр
        </button>
      </div>
      <div className="notice-screen" data-mode={mode} data-active={remaining > 0}>
        {remaining > 0 ? (
          <div className="notice-example">
            <div>
              <b>F5</b>
              <strong>Администратор</strong>
              <span>{Math.ceil(remaining / 1000)} с</span>
              {mode === 'toast' && <X aria-hidden="true" size={14} />}
            </div>
            <p>{text || 'Здесь появится ваше сообщение'}</p>
            <progress
              max={seconds * 1000}
              value={remaining}
              aria-label="Оставшееся время показа"
              aria-valuetext={Math.ceil(remaining / 1000) + ' с'}
            />
          </div>
        ) : (
          <span>{seconds ? 'Показ завершён' : 'Укажите время показа'}</span>
        )}
      </div>
      <small>
        {mode === 'center' ? (
          <>
            <LockKeyhole size={13} aria-hidden="true" />
            Возможна блокировка до 30 с при подтверждённом переднем плане · не чаще раза в минуту.
          </>
        ) : (
          'Уведомление можно закрыть сразу.'
        )}
      </small>
    </section>
  );
}

function NoticeComposer({
  mode,
  change,
  targets,
  recipients: recipientPicker,
  fresh,
  missing,
  session,
  action,
}: Props & { mode: NoticeKind }) {
  const [draft, setDraft] = useState(''),
    [times, setTimes] = useState({ toast: '5', center: '5' });
  const [report, setReport] = useState<Report | null>(null),
    [review, setReview] = useState<{ ids: string[]; scope: ReturnType<typeof useCommandScope> } | null>(null);
  const dialog = useRef<HTMLDialogElement>(null),
    inputId = useId(),
    lengthId = useId();
  const max = modes[mode].max,
    raw = times[mode],
    seconds = /^[1-9]\d{0,2}$/.test(raw) && Number(raw) <= max ? Number(raw) : 0;
  const text = draft.trim();
  const invalid = /[\x00-\x08\x0B\x0C\x0E-\x1F\x7F-\x9F]/.test(text);
  const recipients = targets.map((p) => ({
    id: p.id,
    name: p.name,
    unsupported: linuxIssue(p, mode),
    legacy: !supportsDuration(p.snapshot?.agentVersion),
    online: p.online,
  }));
  const rows = recipients.map((p) => ({
    ...p,
    skip: !p.online
      ? 'offline'
      : p.unsupported
        ? 'linux'
        : p.legacy && seconds > 0 && seconds !== 5
          ? 'skipped'
          : '',
  }));
  const ready = rows.filter((r) => !r.skip),
    legacy = rows.filter((r) => r.online && r.legacy),
    offline = rows.filter((r) => !r.online);
  const eligible = ready.map((p) => p.id);
  const reason = !fresh
    ? 'Нет свежих данных о станциях.'
    : missing
      ? 'Снимите выбор удалённых ПК.'
      : !targets.length
        ? 'Отметьте компьютеры в разделе «Выбор ПК».'
        : targets.length > 100
          ? 'Выберите не более 100 ПК.'
          : !ready.length
            ? 'Нет подходящих получателей.'
            : invalid
              ? 'Удалите управляющие символы.'
              : !seconds
                ? 'Укажите целое число от 1 до ' + max + ' с.'
                : text.length > 1000
                  ? 'Сократите сообщение до 1000 символов.'
                  : '';
  const disabled = action.busy || !!reason || !text;
  const form = useCommandScope(session, JSON.stringify([mode, text, seconds, recipients.map((r) => [r.id, r.name])]));
  const scope = useCommandScope(session, JSON.stringify([fresh, missing, mode, text, seconds, rows]));
  useEffect(() => setReport(null), [form]);
  const batch = report?.rows.find((r) => r.batch)?.batch;
  useEffect(() => {
    if (!batch || !/^[a-f0-9]{32}$/.test(batch)) return;
    const abort = new AbortController();
    const until = Date.now() + 155000;
    let timer: ReturnType<typeof setTimeout>;
    async function refresh() {
      try {
        const updated = await readAdmin<Outcome[]>('/guest-support/notice/' + batch, session, abort.signal);
        if (!Array.isArray(updated) || abort.signal.aborted) return;
        const states = new Map(updated.map((r) => [r.id, r.status]));
        setReport((old) => old && ({ ...old, rows: old.rows.map((r) => {
          const status = states.get(r.id);
          return r.batch === batch && status && Object.hasOwn(statuses, status) ? { ...r, status } : r;
        }) }));
        if (updated.length && updated.every((x) => !['queued', 'shown', 'blocked'].includes(x.status))) return;
      } catch {
        // Only read the existing receipt. Never resubmit the notice.
      }
      if (!abort.signal.aborted && Date.now() < until) timer = setTimeout(refresh, 2000);
    }
    timer = setTimeout(refresh, 900);
    return () => { abort.abort(); clearTimeout(timer); };
  }, [batch, session]);
  const changed = review?.scope !== scope;
  function setDuration(value: string) {
    setTimes((prev) => ({ ...prev, [mode]: value }));
  }
  function confirm() {
    if (disabled) return;
    setReview({ ids: eligible, scope });
    dialog.current?.showModal();
  }
  async function send() {
    if (disabled || !review || changed || !scope.active || !dialog.current?.open) return;
    dialog.current.close();
    setReport(null);
    await action.run(async () => {
      const response = await writeAdmin<Outcome[]>('/guest-support/notice', session, {
        confirmed: true,
        kind: mode,
        text,
        durationSeconds: seconds,
        agentIds: review.ids,
        ...(mode === 'center' ? { track: true } : {}),
      });
      // Never infer delivery from a missing or ambiguous receipt.
      const outcomes = rows.map(({ id, name, skip }) => {
        const matches = Array.isArray(response) ? response.filter((r) => r?.id === id) : [];
        const status =
          skip ||
          (matches.length === 1 && Object.hasOwn(statuses, matches[0].status)
            ? matches[0].status
            : 'unknown');
        return { id, name, status, batch: status === 'queued' ? matches[0]?.batch : undefined };
      });
      if (form.active) setReport({ mode, seconds, rows: outcomes, receivedAt: new Date().toLocaleString('ru-RU') });
    });
  }
  return (
    <>
      <div className="notice-composer">
        <div className="notice-fields">
          <div className="notice-line">
            <label htmlFor={inputId}>Сообщение гостю</label>
            <small id={lengthId}>{draft.length} / 1000</small>
          </div>
          <textarea
            id={inputId}
            value={draft}
            aria-describedby={lengthId}
            rows={4}
            maxLength={1000}
            disabled={action.busy}
            aria-invalid={invalid}
            placeholder="Например, турнир начнётся через 10 минут"
            onChange={(e) => setDraft(e.target.value)}
          />
          <div className="notice-line">
            <strong>Время показа</strong>
            <small>1–{max} с</small>
          </div>
          <div className="notice-times" role="group" aria-label="Время показа">
            {[5, 10, 15, 30].map((n) => (
              <button
                type="button"
                className="secondary"
                aria-pressed={seconds === n}
                key={n}
                disabled={action.busy}
                onClick={() => setDuration(String(n))}
              >
                {n} с
              </button>
            ))}
            <label>
              <input
                aria-label="Длительность в секундах"
                type="number"
                inputMode="numeric"
                min={1}
                max={max}
                step={1}
                value={raw}
                disabled={action.busy}
                aria-invalid={!seconds}
                onChange={(e) => setDuration(e.target.value)}
              />
              с
            </label>
          </div>
        </div>
        <NoticePreview mode={mode} seconds={seconds} text={text} />
        <div className="notice-recipients">
          {recipientPicker}
          <div className="notice-audience">
            <strong>
              Получатели · {fresh ? ready.length : '—'} из {targets.length}
            </strong>
            {fresh && !!ready.length && <small>{ready.map((p) => p.name).join(' · ')}</small>}
            {fresh &&
              rows
                .filter((p) => p.skip === 'linux')
                .map((p) => (
                  <small className="notice-warning" key={p.id}>
                    {p.name} · {p.unsupported}
                  </small>
                ))}
            {fresh && !!offline.length && (
              <small>Агент не в сети · {offline.map((p) => p.name).join(', ')}</small>
            )}
            {fresh && seconds > 0 && !!legacy.length && (
              <small className="notice-warning">
                {seconds === 5
                  ? mode === 'center'
                    ? 'У старых агентов через 5 с снимается блокировка, само сообщение остаётся дольше'
                    : 'Старые агенты покажут сообщение только на рабочем столе на 5 с'
                  : 'Пропущены · для смены времени нужен агент ' + minimum.noticeDuration}{' '}
                · {legacy.map((p) => p.name).join(', ')}
              </small>
            )}
            {reason && (
              <small role="status" className="notice-warning">
                {reason}
              </small>
            )}
          </div>
          <div className="notice-line">
            <button type="button" className="secondary" disabled={action.busy} onClick={() => change(null)}>
              <ArrowLeft size={15} aria-hidden="true" />К каталогу
            </button>
            <button type="button" disabled={disabled} onClick={confirm}>
              <Send size={15} aria-hidden="true" />
              {action.busy ? 'Отправляем…' : 'Отправить · ' + ready.length + ' ПК'}
            </button>
          </div>
        </div>
      </div>
      {report && (
        <section aria-label="Результат уведомления" className="notice-report">
          <div className="notice-line">
            <strong>
              {modes[report.mode].label} · {report.seconds} с · Ответ получен {report.receivedAt}
            </strong>
            <span role="status">
              {batch && <>Показано · {report.rows.filter((r) => r.batch && !['queued', 'expired'].includes(r.status)).length} · </>}
              В очереди · {report.rows.filter((r) => r.status === 'queued').length} из {report.rows.length}
            </span>
          </div>
          <DataTable listOnly columns={['ПК', 'Результат']}>
            {report.rows.map((r) => (
              <tr key={r.id}>
                <td>{r.name}</td>
                <td className={['queued', 'shown', 'released'].includes(r.status) ? 'online' : 'notice-warning'}>{statuses[r.status]}</td>
              </tr>
            ))}
          </DataTable>
        </section>
      )}
      <dialog ref={dialog} className="notice-confirm" aria-label="Подтверждение уведомления">
        <h3>
          {modes[mode].label} · {seconds} с
        </h3>
        {mode === 'center' && (
          <strong className="notice-warning">
            Сообщение запрашивает показ на мониторе активного приложения на {seconds} с. Только если Windows разрешит, окно действительно на переднем плане и текст целиком виден,
            ввод может быть заблокирован не более чем на 30 с; Ctrl+Alt+Del остаётся способом безопасного выхода.
            Windows может ограничить показ поверх эксклюзивного полноэкранного режима.
          </strong>
        )}
        <p>{text}</p>
        <small>{ready.map((p) => p.name).join(' · ')}</small>
        {changed || !fresh ? <p role="alert">Состав получателей изменился. Проверьте выбор ПК.</p> : null}
        <div className="notice-line">
          <button type="button" className="secondary" onClick={() => dialog.current?.close()}>
            Назад
          </button>
          <button type="button" disabled={disabled || changed} onClick={() => void send()}>
            {mode === 'center' ? 'Показать важное уведомление с блокировкой' : 'Подтвердить отправку'}
          </button>
        </div>
      </dialog>
    </>
  );
}
