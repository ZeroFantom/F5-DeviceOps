import { askConfirm } from '../../shared/ui/ActionDialog';
import { ActionLink } from '../../shared/ui/PanelCard';
import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { readAdmin, writeAdmin, deleteAdmin, ApiError, messageOf } from '../../shared/api/api';
import type { Session } from '../../shared/api/api';
import {
  TelegramProxyFields,
  readTelegramProxy,
  telegramProxyError,
  botTokenError,
} from './TelegramProxyFields';
import { fieldError, clearCustomErrors } from '../../shared/ui/FormValidation';
export interface Employee {
  userId: number;
  name: string;
  role: string;
  permissions: string[];
}
interface AlertPolicy {
  enabled: boolean;
  recipients: number[] | null;
  threshold?: number;
  minimumCoverage?: number;
  cooldownMinutes?: number;
}
export interface Bot {
  id: string;
  club: string;
  username: string;
  employees: Employee[];
  healthAlerts?: AlertPolicy;
  equipmentAlerts?: AlertPolicy;
  guestAlerts?: AlertPolicy;
  setupWarnings?: string[];
  connection?: { at: string; state: string; detail?: string } | null;
  delivery?: { at: string; state: string; detail?: string } | null;
}
interface Diagnostic {
  at: string;
  steps: { key: string; state: string; detail: string }[];
}
const checkNames: Record<string, string> = {
  token: 'Хранилище токена',
  getMe: 'Токен и HTTPS',
  webhook: 'Режим получения',
  poll: 'Получение обновлений',
  delivery: 'Ответ в личный чат',
  'alert-health': 'Уведомления: состояние ПК',
  'alert-equipment': 'Уведомления: комплектация',
  'alert-guest': 'Уведомления: обращения',
  'alert-jobs': 'Уведомления: результаты операций',
};
const stamp = (at?: string) =>
  at && Number.isFinite(Date.parse(at)) ? new Date(at).toLocaleString('ru-RU') : '—';
interface Club {
  name: string | null;
  conflict: boolean;
}
interface Props {
  session: Session;
  onExpire: () => void;
}
const validId = (id: number) => Number.isSafeInteger(id) && id > 0 && id <= 4503599627370495;
type Draft = { userId: string; name: string; key: number };
type AlertKind = 'health' | 'equipment' | 'guest';
function Alerts({
  kind,
  bot,
  busy,
  onSave,
}: {
  kind: AlertKind;
  bot: Bot;
  busy: boolean;
  onSave: (kind: AlertKind, policy: AlertPolicy) => Promise<void>;
}) {
  const policy =
    kind === 'health' ? bot.healthAlerts : kind === 'equipment' ? bot.equipmentAlerts : bot.guestAlerts;
  const [enabled, setEnabled] = useState(!!policy?.enabled),
    [recipients, setRecipients] = useState<number[]>(policy?.recipients || []);
  const [threshold, setThreshold] = useState(policy?.threshold ?? 60),
    [coverage, setCoverage] = useState(policy?.minimumCoverage ?? 60),
    [cooldown, setCooldown] = useState(policy?.cooldownMinutes ?? (kind === 'health' ? 360 : 10));
  useEffect(() => {
    setEnabled(!!policy?.enabled);
    setRecipients(policy?.recipients || []);
    setThreshold(policy?.threshold ?? 60);
    setCoverage(policy?.minimumCoverage ?? 60);
    setCooldown(policy?.cooldownMinutes ?? (kind === 'health' ? 360 : 10));
  }, [policy, kind]);
  const eligible = bot.employees.filter((e) =>
    e.permissions.includes(kind === 'guest' ? 'guest-tickets' : 'hardware'),
  );
  const selected = recipients.filter((id) => eligible.some((e) => e.userId === id));
  const alertReason = busy
    ? 'Выполняется запрос.'
    : selected.length > 10
      ? 'Выберите не более 10 получателей.'
      : enabled && !selected.length
        ? 'Для включения уведомлений выберите хотя бы одного получателя с активной привязкой.'
        : '';
  const title =
    kind === 'health'
      ? 'Состояние компьютеров'
      : kind === 'equipment'
        ? 'Изменения комплектации'
        : 'Обращения гостей';
  return (
    <form
      className="settings-card"
      onSubmit={async (e) => {
        e.preventDefault();
        if (alertReason || !(await askConfirm('Сохранить правила уведомлений?'))) return;
        void onSave(kind, {
          enabled,
          recipients: selected,
          ...(kind === 'health'
            ? { threshold, minimumCoverage: coverage, cooldownMinutes: cooldown }
            : kind === 'equipment'
              ? { cooldownMinutes: cooldown }
              : {}),
        });
      }}
    >
      <h3>{title}</h3>
      <label className="check-label">
        <input
          type="checkbox"
          checked={enabled}
          onChange={(e) => setEnabled(e.target.checked)}
          disabled={busy}
        />
        Включить уведомления
      </label>
      {kind === 'health' && (
        <div className="form-grid">
          <label>
            Оценка ниже, %
            <input
              type="number"
              min={1}
              max={85}
              value={threshold}
              onChange={(e) => setThreshold(e.target.valueAsNumber)}
              required
              disabled={busy}
            />
          </label>
          <label>
            Полнота диагностики, %
            <input
              type="number"
              min={40}
              max={100}
              value={coverage}
              onChange={(e) => setCoverage(e.target.valueAsNumber)}
              required
              disabled={busy}
            />
          </label>
        </div>
      )}
      {kind !== 'guest' && (
        <label>
          Интервал, мин.
          <input
            type="number"
            min={kind === 'health' ? 30 : 1}
            max={1440}
            required
            value={cooldown}
            onChange={(e) => setCooldown(e.target.valueAsNumber)}
            disabled={busy}
          />
        </label>
      )}
      <p>Получатели должны открыть чат с ботом и иметь активную привязку аккаунта.</p>
      {eligible.map((e) => (
        <label key={e.userId} className="check-label">
          <input
            type="checkbox"
            disabled={busy}
            checked={selected.includes(e.userId)}
            onChange={(v) =>
              setRecipients((ids) =>
                v.target.checked ? [...ids, e.userId] : ids.filter((x) => x !== e.userId),
              )
            }
          />
          {e.name || 'Администратор'} · {e.userId}
        </label>
      ))}
      {alertReason && (
        <p className="action-block-reason" role="status">
          {alertReason}
        </p>
      )}
      <button className="secondary" disabled={!!alertReason}>
        Сохранить правила
      </button>
    </form>
  );
}
export function TelegramPanel({ session, onExpire }: Props) {
  const [bots, setBots] = useState<Bot[]>([]),
    [club, setClub] = useState<Club | null>(null),
    [draft, setDraft] = useState<Draft[]>([]);
  const [busy, setBusy] = useState(false),
    [loading, setLoading] = useState(true),
    [error, setError] = useState(''),
    [notice, setNotice] = useState(''),
    [diagnostic, setDiagnostic] = useState<Diagnostic | null>(null),
    [readError, setReadError] = useState('');
  const token = useRef<HTMLInputElement>(null),
    nextKey = useRef(0);
  const [removeWebhook, setRemoveWebhook] = useState(false);
  const bot = bots.length === 1 ? bots[0] : null;
  useEffect(() => {
    const c = new AbortController();
    const timer = window.setInterval(() => {
      if (!document.hidden && !busy)
        void readAdmin<Bot[]>('/telegram', session, c.signal)
          .then((b) => {
            if (!c.signal.aborted) {
              setBots(b);
              setReadError('');
            }
          })
          .catch((e) => {
            if (!c.signal.aborted) {
              if (e instanceof ApiError && e.status === 401) onExpire();
              else setReadError(messageOf(e));
            }
          });
    }, 5000);
    return () => {
      c.abort();
      window.clearInterval(timer);
    };
  }, [session, onExpire, busy]);
  function apply(rows: Bot[]) {
    setDiagnostic(null);
    setBots(rows);
    setDraft(
      rows.length === 1
        ? rows[0].employees.map((e) => ({ userId: String(e.userId), name: e.name, key: ++nextKey.current }))
        : [],
    );
  }
  useEffect(() => {
    const c = new AbortController();
    Promise.all([
      readAdmin<Bot[]>('/telegram', session, c.signal),
      readAdmin<Club>('/server-club', session, c.signal),
    ])
      .then(([b, id]) => {
        if (!c.signal.aborted) {
          apply(b);
          setClub(id);
        }
      })
      .catch((e) => {
        if (!c.signal.aborted) {
          if (e instanceof ApiError && e.status === 401) onExpire();
          else setError(messageOf(e));
        }
      })
      .finally(() => {
        if (!c.signal.aborted) setLoading(false);
      });
    return () => c.abort();
  }, [session, onExpire]);
  async function run(action: () => Promise<void>) {
    if (busy) return;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      await action();
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) onExpire();
      else setError(messageOf(e));
    } finally {
      setBusy(false);
    }
  }
  function employees() {
    if (draft.length > 100) throw Error('Максимум 100 приглашений.');
    const seen = new Set<number>();
    return draft.map((d, i) => {
      const userId = Number(d.userId),
        name = d.name.trim();
      if (!/^[0-9]+$/.test(d.userId.trim()) || !validId(userId))
        throw Error('Строка ' + (i + 1) + ': Telegram ID — положительное целое число до 4503599627370495.');
      if (seen.has(userId)) throw Error('Строка ' + (i + 1) + ': Telegram ID уже указан выше.');
      if (name.length > 80) throw Error('Строка ' + (i + 1) + ': имя не должно превышать 80 символов.');
      seen.add(userId);
      return { userId, name, role: 'admin', permissions: [] };
    });
  }
  async function configure(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const form = e.currentTarget,
      data = new FormData(form);
    const problem = telegramProxyError(data);
    if (problem && fieldError(form, problem.field, problem.message)) return;
    const tokenError = botTokenError(token.current?.value || '', !bot);
    if (tokenError && fieldError(form, 'token', tokenError)) return;
    if (!club?.name || club.conflict || bots.length > 1) {
      setError('Сначала подтвердите клуб и оставьте только одно подключение Telegram.');
      return;
    }
    const proxy = readTelegramProxy(data);
    const password = form.querySelector<HTMLInputElement>('[name="proxyPassword"]');
    if (password) password.value = '';
    await run(async () => {
      const secret = token.current?.value.trim() || '';
      if (token.current) token.current.value = '';
      if (bot && !(await askConfirm('Обновить подключение Telegram?'))) return;
      const result = await writeAdmin<Bot>('/telegram', session, {
        club: club.name,
        token: secret,
        userIds: [],
        removeWebhook,
        proxy,
      });
      setRemoveWebhook(false);
      apply([result]);
      setNotice('Бот сохранён. Подтвердите личную привязку в разделе «Администраторы».');
    });
  }
  async function saveEmployees() {
    if (!bot) return;
    let rows: ReturnType<typeof employees>;
    try {
      rows = employees();
    } catch (e) {
      setError(messageOf(e));
      return;
    }
    if (!(await askConfirm('Сохранить приглашения? Удалённые ID потеряют доступ.'))) return;
    await run(async () => {
      const result = await writeAdmin<Bot>(
        '/telegram/' + encodeURIComponent(bot.id) + '/employees',
        session,
        { employees: rows },
      );
      apply([result]);
      setNotice('Приглашения сохранены.');
    });
  }
  async function saveAlert(kind: AlertKind, policy: AlertPolicy) {
    if (!bot) return;
    await run(async () => {
      const result = await writeAdmin<Bot>(
        '/telegram/' + encodeURIComponent(bot.id) + '/' + kind + '-alerts',
        session,
        policy,
      );
      setBots([result]);
      setNotice('Правила сохранены.');
    });
  }
  const pollOnline =
    !readError && bot?.connection?.state === 'online' && Date.now() - Date.parse(bot.connection.at) < 45000;
  return (
    <div className="settings-stack">
      <section className="panel">
        <div className="section-heading">
          <div>
            <h2>Telegram-бот</h2>
            <p>Локальный сервер · исходящие запросы к Telegram. Публичный IP и URL не нужны.</p>
          </div>
          <span className={pollOnline ? 'online' : 'muted'}>
            {bot
              ? pollOnline
                ? '● Получение обновлений работает'
                : readError
                  ? 'Нет свежих данных'
                  : bot.connection?.state === 'error'
                    ? 'Ошибка получения обновлений'
                    : 'Бот сохранён · ожидание API'
              : 'Не подключён'}
          </span>
        </div>
        {readError && (
          <p className="feedback error" role="alert">
            Не удалось обновить состояние: {readError}
          </p>
        )}
        {bot && (
          <div className="telegram-diagnostic">
            <div className="section-heading">
              <div>
                <h3>Диагностика подключения</h3>
                <p>Проверка без смены токена, webhook и настроек бота.</p>
              </div>
              <button
                type="button"
                className="secondary"
                disabled={busy}
                onClick={() =>
                  void run(async () => {
                    setDiagnostic(null);
                    setDiagnostic(
                      await writeAdmin<Diagnostic>(
                        '/telegram/' + encodeURIComponent(bot.id) + '/diagnose',
                        session,
                      ),
                    );
                  })
                }
              >
                Проверить API
              </button>
            </div>
            <div className="telegram-check-grid">
              <article>
                <small>Получение обновлений</small>
                <strong className={pollOnline ? 'online' : 'muted'}>
                  {pollOnline ? 'Работает' : bot.connection?.state === 'error' ? 'Ошибка' : 'Ожидание'}
                </strong>
                <small>{stamp(bot.connection?.at)}</small>
              </article>
              <article>
                <small>Ответ бота в чат</small>
                <strong className={bot.delivery?.state === 'online' ? 'online' : 'muted'}>
                  {bot.delivery?.state === 'online'
                    ? 'Подтверждён'
                    : bot.delivery?.state === 'error'
                      ? 'Ошибка отправки'
                      : 'Не проверен'}
                </strong>
                <small>{stamp(bot.delivery?.at)}</small>
              </article>
            </div>
            {bot.delivery?.detail && <p className="feedback">{bot.delivery.detail}</p>}
            {diagnostic && (
              <div className="telegram-check-results" aria-live="polite">
                <small>Проверено: {stamp(diagnostic.at)}</small>
                {diagnostic.steps.map((s) => (
                  <article key={s.key}>
                    <strong>{checkNames[s.key] || s.key}</strong>
                    <span
                      className={
                        s.state === 'ok' ? 'online' : s.state === 'error' ? 'feedback error' : 'muted'
                      }
                    >
                      {s.state === 'ok' ? 'Готово' : s.state === 'error' ? 'Ошибка' : 'Ожидание'}
                    </span>
                    <p>{s.detail}</p>
                  </article>
                ))}
              </div>
            )}
          </div>
        )}
        {bot?.connection?.detail && (
          <p role="alert" className="feedback error">
            {bot.connection.detail}
          </p>
        )}
        {bot?.setupWarnings?.map((w) => (
          <p key={w} className="feedback">
            {w}
          </p>
        ))}
        {loading ? (
          <p role="status">Загрузка…</p>
        ) : bots.length > 1 ? (
          <p role="alert">
            Обнаружены несколько старых подключений. Удалите лишние подключения через настройки Telegram API.
          </p>
        ) : (
          <form
            className="settings-form"
            onInput={(e) => clearCustomErrors(e.currentTarget)}
            onChange={(e) => clearCustomErrors(e.currentTarget)}
            onSubmit={configure}
          >
            <p>
              Клуб: {club?.name || 'не выбран'}
              {bot ? ' · @' + bot.username : ''}
            </p>
            <label>
              Токен BotFather
              <input
                name="token"
                ref={token}
                maxLength={128}
                type="password"
                autoComplete="new-password"
                placeholder={bot ? 'Пусто — оставить сохранённый' : 'Токен бота'}
                required={!bot}
                disabled={busy}
              />
            </label>
            <TelegramProxyFields key={bot?.id || 'new'} existing={!!bot} busy={busy} />
            <label>
              <input
                type="checkbox"
                checked={removeWebhook}
                onChange={(e) => setRemoveWebhook(e.target.checked)}
                disabled={busy}
              />{' '}
              Если webhook уже настроен, разрешить его отключение для локального long polling
            </label>
            <h3>Приглашённые администраторы</h3>
            {draft.map((d) => (
              <div className="form-grid employee-editor" key={d.key}>
                <label>
                  Telegram ID
                  <input
                    inputMode="numeric"
                    value={d.userId}
                    disabled={busy}
                    onChange={(e) =>
                      setDraft((old) =>
                        old.map((x) => (x.key === d.key ? { ...x, userId: e.target.value } : x)),
                      )
                    }
                  />
                </label>
                <label>
                  Имя
                  <input
                    value={d.name}
                    maxLength={80}
                    disabled={busy}
                    onChange={(e) =>
                      setDraft((old) =>
                        old.map((x) => (x.key === d.key ? { ...x, name: e.target.value } : x)),
                      )
                    }
                  />
                </label>
                <button
                  type="button"
                  className="secondary"
                  disabled={busy}
                  onClick={() => setDraft((old) => old.filter((x) => x.key !== d.key))}
                >
                  Удалить
                </button>
              </div>
            ))}
            <div className="toolbar">
              <button
                type="button"
                className="secondary"
                disabled={busy || draft.length >= 100}
                onClick={() => setDraft((old) => [...old, { userId: '', name: '', key: ++nextKey.current }])}
              >
                Добавить ID
              </button>
              {bot && (
                <button type="button" className="secondary" disabled={busy} onClick={saveEmployees}>
                  Сохранить приглашения
                </button>
              )}
            </div>
            <div className="toolbar">
              <button disabled={busy || !club?.name || club.conflict}>
                {busy ? 'Выполняется…' : bot ? 'Обновить подключение' : 'Подключить бота'}
              </button>
              {bot && (
                <button
                  type="button"
                  className="secondary"
                  disabled={busy}
                  onClick={async () => {
                    if (await askConfirm('Отключить бота от сервера?'))
                      void run(async () => {
                        await deleteAdmin('/telegram/' + encodeURIComponent(bot.id), session);
                        apply([]);
                        setNotice('Бот отключён.');
                      });
                  }}
                >
                  Отключить
                </button>
              )}
              <ActionLink href="#staff?tab=invite">Привязать аккаунты</ActionLink>
            </div>
          </form>
        )}
        {bot && (
          <section className="settings-card">
            <h3>Telegram Widgets · F5 Pocket Control</h3>
            <p>
              Откройте личный чат с ботом и отправьте /panel. Панель работает через long polling без
              публичного адреса, домена или входящих портов. /status — текстовая сводка.
            </p>
          </section>
        )}
        {error && <p role="alert">{error}</p>}
        {notice && (
          <p className="online" role="status">
            {notice}
          </p>
        )}
      </section>
      {bot && (
        <div className="settings-columns">
          {(['health', 'equipment', 'guest'] as const).map((kind) => (
            <Alerts key={bot.id + kind} kind={kind} bot={bot} busy={busy} onSave={saveAlert} />
          ))}
        </div>
      )}
      <section className="settings-card">
        <h3>Команды в Telegram</h3>
        <p>/start · /help · /status. Управление рабочими станциями остаётся в локальной веб-панели.</p>
      </section>
    </div>
  );
}
