import { WorkspacePicker } from '../../app/workspace/Workspace';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { adminPasswordBounds, adminPasswordHint } from '../../shared/ui/FormValidation';
import { WorkspaceTabs, WorkspaceTabPanel } from '../../shared/ui/WorkspaceUi';
import { ContactRound, UserRoundPlus, Send, UserRoundCog } from 'lucide-react';
import { useEffect, useState, useRef } from 'react';
import type { FormEvent } from 'react';
import { readAdmin, writeAdmin, deleteAdmin, ApiError, messageOf } from '../../shared/api/api';
import type { Session } from '../../shared/api/api';
import type { Bot } from '../notifications/TelegramPanel';
interface Account {
  id: string;
  login: string;
  name: string;
  enabled: boolean;
  telegramId?: number | null;
  role: string;
}
interface Profile {
  personal: boolean;
  owner?: boolean;
  id?: string;
  name?: string;
  login?: string;
  telegramId?: number | null;
}
interface Audit {
  at: string;
  code: string;
}
interface Invitation {
  id: string;
  login: string;
  name: string;
  target: string;
  expires: string;
  userId: number | null;
  username: string | null;
  delivered: boolean;
}
interface Challenge {
  id: string;
  command: string;
  expires: string;
}
interface Props {
  session: Session;
  onExpire: () => void;
}
const invitePath = '/accounts/invitations';
export function StaffPanel({ session, onExpire }: Props) {
  const [accounts, setAccounts] = useState<Account[]>([]),
    [bots, setBots] = useState<Bot[]>([]),
    [me, setMe] = useState<Profile | null>(null),
    [events, setEvents] = useState<Audit[] | null>(null),
    [invitations, setInvitations] = useState<Invitation[]>([]),
    [challenge, setChallenge] = useState<Challenge | null>(null);
  const [ownerChallenge, setOwnerChallenge] = useState<Challenge | null>(null),
    [ownerTarget, setOwnerTarget] = useState(''),
    [ownerStatus, setOwnerStatus] = useState<{
      id: string;
      userId: number | null;
      username: string | null;
      delivered: boolean;
    } | null>(null);
  const [busy, setBusy] = useState(false),
    [loading, setLoading] = useState(true),
    [error, setError] = useState(''),
    [notice, setNotice] = useState(''),
    [reset, setReset] = useState<Account | null>(null);
  const secret = useRef<HTMLInputElement>(null),
    newSecret = useRef<HTMLInputElement>(null),
    current = useRef<HTMLInputElement>(null),
    next = useRef<HTMLInputElement>(null),
    active = useRef(false);
  const tabFromHash = () => new URLSearchParams(location.hash.split('?')[1]).get('tab') || 'list';
  const [requested, setRequested] = useState(tabFromHash);
  useEffect(() => {
    const update = () => {
      setRequested(tabFromHash());
      setReset(null);
      setNotice('');
    };
    window.addEventListener('hashchange', update);
    return () => window.removeEventListener('hashchange', update);
  }, []);
  const bot = bots.length === 1 ? bots[0] : null,
    isOwner = me?.personal === true && me.owner === true;
  const tabs = [
    ['list', 'Сотрудники', ContactRound],
    ...(isOwner
      ? ([
          ['create', 'Локальный аккаунт', UserRoundPlus],
          ['invite', 'Приглашения Telegram', Send],
        ] as const)
      : []),
    ...(me?.personal ? ([['profile', 'Мой профиль', UserRoundCog]] as const) : []),
  ] as const;
  const tab = tabs.find(([id]) => id === requested)?.[0] ?? 'list';
  async function refresh(signal?: AbortSignal) {
    const [a, b, p] = await Promise.all([
      readAdmin<Account[]>('/accounts', session, signal),
      readAdmin<Bot[]>('/telegram', session, signal),
      readAdmin<Profile>('/accounts/me', session, signal),
    ]);
    if (signal?.aborted) return;
    setAccounts(a);
    setBots(b);
    setMe(p);
    if (p.personal && p.owner) {
      const pending = await readAdmin<Invitation[]>(invitePath, session, signal);
      if (!signal?.aborted) setInvitations(pending);
    } else {
      setInvitations([]);
      setChallenge(null);
    }
  }
  useEffect(() => {
    const c = new AbortController();
    void refresh(c.signal)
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
  useEffect(() => {
    if (tab !== 'list' || loading || busy) return;
    const c = new AbortController();
    let pending = false;
    async function poll() {
      if (document.hidden || pending || active.current) return;
      pending = true;
      try {
        const rows = await readAdmin<Account[]>('/accounts', session, c.signal);
        if (!c.signal.aborted && !active.current) setAccounts(rows);
      } catch (e) {
        if (!c.signal.aborted && e instanceof ApiError && e.status === 401) onExpire();
      } finally {
        pending = false;
      }
    }
    const timer = window.setInterval(poll, 10000);
    return () => {
      c.abort();
      window.clearInterval(timer);
    };
  }, [tab, loading, busy, session, onExpire]);
  useEffect(() => {
    if (!isOwner || tab !== 'invite') return;
    const c = new AbortController();
    let polling = false;
    const tick = async () => {
      if (polling || active.current) return;
      polling = true;
      try {
        const rows = await readAdmin<Invitation[]>(invitePath, session, c.signal);
        if (!c.signal.aborted) {
          setInvitations(rows);
          setChallenge((old) => (old && rows.some((r) => r.id === old.id) ? old : null));
        }
      } catch (e) {
        if (!c.signal.aborted && e instanceof ApiError && e.status === 401) onExpire();
      } finally {
        polling = false;
      }
    };
    void tick();
    const timer = window.setInterval(tick, 2500);
    return () => {
      c.abort();
      clearInterval(timer);
    };
  }, [isOwner, session, onExpire, tab]);
  async function run(action: () => Promise<void>) {
    if (active.current) return;
    active.current = true;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      await action();
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) onExpire();
      else setError(messageOf(e));
    } finally {
      active.current = false;
      setBusy(false);
    }
  }
  const path = (a: Account) => '/accounts/' + encodeURIComponent(a.id);
  async function create(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const form = e.currentTarget,
      data = new FormData(form);
    const password = String(data.get('password') || '');
    if (secret.current) secret.current.value = '';
    if (!isOwner) return;
    await run(async () => {
      const result = await writeAdmin<Challenge>(invitePath, session, {
        name: String(data.get('name') || '').trim(),
        login: String(data.get('login') || '').trim(),
        target: String(data.get('target') || '').trim(),
        password,
        confirm: data.has('confirm'),
      });
      form.reset();
      setChallenge(result);
      await refresh();
      setNotice('Приглашение создано. Передайте одноразовую команду сотруднику лично.');
    });
  }
  async function createLocal(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const form = e.currentTarget,
      data = new FormData(form);
    const password = String(data.get('password') || '');
    const field = form.querySelector<HTMLInputElement>('[name="password"]');
    if (field) field.value = '';
    if (!isOwner) return;
    await run(async () => {
      await writeAdmin('/accounts', session, {
        name: String(data.get('name') || ''),
        login: String(data.get('login') || ''),
        password,
      });
      form.reset();
      await refresh();
      setNotice('Локальный аккаунт создан.');
    });
  }
  async function submitReset(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!reset || !isOwner) return;
    if (!(await askConfirm('Сбросить пароль и завершить сессии аккаунта?'))) return;
    await run(async () => {
      const newPassword = newSecret.current?.value || '';
      if (newSecret.current) newSecret.current.value = '';
      await writeAdmin(path(reset) + '/reset-password', session, { newPassword, confirm: true });
      setReset(null);
      await refresh();
      setNotice('Пароль изменён.');
    });
  }
  return (
    <div className="section-workspace staff-workspace">
      <WorkspaceTabs
        id="staff"
        label="Администраторы"
        tabs={tabs}
        value={tab}
        onChange={(v) => {
          if (!busy) location.hash = v === 'list' ? 'staff' : 'staff?tab=' + v;
        }}
      />
      {error && (
        <p role="alert" className="feedback error">
          {error}
        </p>
      )}
      {notice && (
        <p role="status" className="online">
          {notice}
        </p>
      )}
      <WorkspaceTabPanel id="staff" value={tab}>
        <div className="settings-stack">
          {tab === 'list' && (
            <section className="panel">
              <div className="section-heading">
                <div>
                  <h2>Администраторы клуба</h2>
                  <p>Личные аккаунты, доступ и подтверждённая привязка Telegram.</p>
                </div>
              </div>
              {!loading && !isOwner && (
                <p>
                  Управление персоналом доступно только старшему администратору. Рабочие права администраторов
                  равны.
                </p>
              )}
              {loading ? (
                <p role="status">Загрузка…</p>
              ) : accounts.length === 0 ? (
                <p>Аккаунтов нет.</p>
              ) : (
                <div className="account-list staff-cards">
                  {accounts.map((a) => (
                    <article className="settings-card" key={a.id}>
                      <div className="section-heading">
                        <div className="staff-identity">
                          <span className="avatar" aria-hidden="true">
                            {Array.from(a.name || a.login)[0]?.toLocaleUpperCase('ru')}
                          </span>
                          <div>
                            <strong>
                              {a.name}
                              {isOwner && a.id === me?.id ? ' · Старший администратор' : ''}
                            </strong>
                            <p>
                              {a.login} · {a.telegramId ? 'Telegram ' + a.telegramId : 'Telegram не привязан'}
                            </p>
                          </div>
                        </div>
                        <span className={a.enabled ? 'online' : 'muted'}>
                          {a.enabled ? 'Активен' : 'Заблокирован'}
                        </span>
                      </div>
                      {isOwner && a.id !== me?.id && (
                        <div className="toolbar">
                          <button
                            className="secondary"
                            disabled={busy}
                            onClick={async () => {
                              if (
                                await askConfirm(
                                  a.enabled
                                    ? 'Заблокировать аккаунт и завершить его сессии?'
                                    : 'Восстановить доступ?',
                                )
                              )
                                void run(async () => {
                                  if (a.enabled) await deleteAdmin(path(a), session);
                                  else await writeAdmin(path(a) + '/enable', session);
                                  await refresh();
                                });
                            }}
                          >
                            {a.enabled ? 'Заблокировать' : 'Восстановить'}
                          </button>
                          <button className="secondary" disabled={busy} onClick={() => setReset(a)}>
                            Сбросить пароль
                          </button>
                        </div>
                      )}
                    </article>
                  ))}
                </div>
              )}
              {reset && isOwner && (
                <form className="settings-card settings-form" onSubmit={submitReset}>
                  <h3>Сброс пароля · {reset.login}</h3>
                  <label>
                    Новый пароль
                    <input
                      ref={newSecret}
                      type="password"
                      autoComplete="new-password"
                      {...adminPasswordBounds}
                      placeholder={adminPasswordHint}
                      required
                      disabled={busy}
                    />
                  </label>
                  <div className="toolbar">
                    <button disabled={busy}>Подтвердить</button>
                    <button
                      type="button"
                      className="secondary"
                      disabled={busy}
                      onClick={() => setReset(null)}
                    >
                      Отмена
                    </button>
                  </div>
                </form>
              )}
            </section>
          )}
          {tab === 'create' && isOwner && (
            <section className="panel">
              <h2>Локальные аккаунты</h2>
              <p>Для входа в веб-панель Telegram не требуется.</p>
              <form className="settings-card settings-form" onSubmit={createLocal}>
                <label>
                  Имя
                  <input name="name" required maxLength={80} disabled={busy} />
                </label>
                <label>
                  Логин
                  <input
                    name="login"
                    required
                    pattern={'[A-Za-z0-9_.\\-]{3,48}'}
                    title="От 3 до 48 символов: латинские буквы, цифры, точка, дефис или подчёркивание."
                    disabled={busy}
                  />
                </label>
                <label>
                  Пароль ({adminPasswordHint})
                  <input
                    name="password"
                    type="password"
                    required
                    {...adminPasswordBounds}
                    autoComplete="new-password"
                    disabled={busy}
                  />
                </label>
                <label>
                  <input type="checkbox" required disabled={busy} />
                  Подтверждаю создание локального администратора.
                </label>
                <button disabled={busy}>Создать локальный аккаунт</button>
              </form>
            </section>
          )}
          {tab === 'profile' && me?.personal && (
            <section className="panel section-heading">
              <h2>Рабочее пространство</h2>
              <WorkspacePicker profile />
            </section>
          )}
          {tab === 'profile' && isOwner && bot && (
            <section className="panel">
              <h2>Telegram старшего администратора</h2>
              <label>
                Telegram ID или @username (необязательно)
                <input
                  value={ownerTarget}
                  onChange={(e) => setOwnerTarget(e.target.value)}
                  maxLength={40}
                  disabled={busy}
                />
              </label>
              <button
                disabled={busy}
                onClick={() =>
                  void run(async () => {
                    setOwnerStatus(null);
                    setOwnerChallenge(
                      await writeAdmin<Challenge>('/telegram/owner/link', session, { target: ownerTarget }),
                    );
                  })
                }
              >
                Получить код привязки
              </button>
              {ownerChallenge && (
                <>
                  <p>
                    Отправьте боту команду до {new Date(ownerChallenge.expires).toLocaleTimeString('ru-RU')}.
                  </p>
                  <pre>{ownerChallenge.command}</pre>
                  <button
                    disabled={busy}
                    onClick={() =>
                      void run(async () => {
                        setOwnerStatus(
                          await readAdmin<{
                            id: string;
                            userId: number | null;
                            username: string | null;
                            delivered: boolean;
                          } | null>('/telegram/owner/link', session),
                        );
                      })
                    }
                  >
                    Проверить подтверждение
                  </button>
                </>
              )}
              {ownerStatus?.delivered && ownerStatus.userId != null && (
                <button
                  disabled={busy}
                  onClick={async () => {
                    if (await askConfirm('Подтвердить Telegram ID ' + ownerStatus.userId + '?'))
                      void run(async () => {
                        await writeAdmin('/telegram/owner/confirm', session, {
                          challengeId: ownerStatus.id,
                          userId: ownerStatus.userId,
                          confirm: true,
                        });
                        setOwnerChallenge(null);
                        setOwnerStatus(null);
                        await refresh();
                        setNotice('Telegram владельца подтверждён.');
                      });
                  }}
                >
                  Подтвердить {ownerStatus.userId}
                </button>
              )}
            </section>
          )}
          {tab === 'invite' && isOwner && (
            <section className="panel">
              <h2>Приглашения администраторов в Telegram</h2>
              <p>
                Доступ через бота предоставляется только после подтверждения личного Telegram и окончательной
                активации владельцем. Незавершённое приглашение действует 10 минут и не сохраняется после
                перезапуска.
              </p>
              {!bot ? (
                <p role="status">Сначала подключите Telegram-бота клуба.</p>
              ) : (
                <form className="settings-card settings-form" onSubmit={create}>
                  <h3>Новый администратор</h3>
                  <label>
                    Имя
                    <input name="name" required maxLength={80} disabled={busy} />
                  </label>
                  <label>
                    Логин
                    <input
                      name="login"
                      required
                      pattern={'[A-Za-z0-9_.\\-]{3,48}'}
                      title="От 3 до 48 символов: латинские буквы, цифры, точка, дефис или подчёркивание."
                      autoComplete="off"
                      disabled={busy}
                    />
                  </label>
                  <label>
                    Пароль
                    <input
                      name="password"
                      ref={secret}
                      type="password"
                      required
                      {...adminPasswordBounds}
                      placeholder={adminPasswordHint}
                      autoComplete="new-password"
                      disabled={busy}
                    />
                  </label>
                  <label>
                    Telegram ID или @username
                    <input name="target" required maxLength={40} disabled={busy} />
                  </label>
                  <label className="check">
                    <input name="confirm" type="checkbox" required disabled={busy} />
                    Подтверждаю создание приглашения сотрудника.
                  </label>
                  <button disabled={busy}>Создать приглашение</button>
                </form>
              )}
              {challenge && (
                <section className="settings-card">
                  <h3>Одноразовая команда</h3>
                  <p>
                    Сотрудник должен отправить эту команду в личный чат бота {bot ? '@' + bot.username : ''}.
                    Действует до {new Date(challenge.expires).toLocaleTimeString('ru-RU')}. Не публикуйте
                    команду.
                  </p>
                  <pre>{challenge.command}</pre>
                </section>
              )}
              <div className="account-list">
                {invitations.map((i) => (
                  <article className="settings-card" key={i.id}>
                    <div className="section-heading">
                      <div>
                        <strong>
                          {i.name} · {i.login}
                        </strong>
                        <p>
                          {i.target} · до {new Date(i.expires).toLocaleTimeString('ru-RU')}
                        </p>
                      </div>
                      <span>
                        {i.delivered
                          ? 'Telegram подтверждён'
                          : i.userId
                            ? 'Ожидается доставка'
                            : 'Ожидается сообщение'}
                      </span>
                    </div>
                    {i.userId != null && (
                      <p>
                        Подтверждённый ID: {i.userId}
                        {i.username ? ' · @' + i.username : ''}
                      </p>
                    )}
                    <div className="toolbar">
                      {i.delivered && i.userId != null && (
                        <button
                          disabled={busy}
                          onClick={async () => {
                            if (
                              await askConfirm('Активировать ' + i.login + ' с Telegram ID ' + i.userId + '?')
                            )
                              void run(async () => {
                                await writeAdmin(
                                  invitePath + '/' + encodeURIComponent(i.id) + '/confirm',
                                  session,
                                  { userId: i.userId, confirm: true },
                                );
                                setChallenge((old) => (old?.id === i.id ? null : old));
                                await refresh();
                                setNotice('Администратор активирован.');
                              });
                          }}
                        >
                          Активировать
                        </button>
                      )}
                      <button
                        className="secondary"
                        disabled={busy}
                        onClick={() =>
                          void run(async () => {
                            await deleteAdmin(invitePath + '/' + encodeURIComponent(i.id), session);
                            setChallenge((old) => (old?.id === i.id ? null : old));
                            await refresh();
                            setNotice('Приглашение отменено.');
                          })
                        }
                      >
                        Отменить
                      </button>
                    </div>
                  </article>
                ))}
              </div>
              {!invitations.length && <p>Нет ожидающих приглашений.</p>}
            </section>
          )}
          {tab === 'profile' && me?.personal && (
            <form
              className="settings-card settings-form"
              onSubmit={async (e) => {
                e.preventDefault();
                if (!(await askConfirm('Изменить пароль и завершить свои сессии?'))) return;
                void run(async () => {
                  const currentPassword = current.current?.value || '',
                    newPassword = next.current?.value || '';
                  if (current.current) current.current.value = '';
                  if (next.current) next.current.value = '';
                  await writeAdmin('/accounts/me/password', session, { currentPassword, newPassword });
                  onExpire();
                });
              }}
            >
              <h3>Мой профиль</h3>
              <p>
                {me.name} · {me.login}
              </p>
              <label>
                Текущий пароль
                <input
                  ref={current}
                  type="password"
                  required
                  autoComplete="current-password"
                  disabled={busy}
                />
              </label>
              <label>
                Новый пароль
                <input
                  ref={next}
                  type="password"
                  required
                  {...adminPasswordBounds}
                  placeholder={adminPasswordHint}
                  autoComplete="new-password"
                  disabled={busy}
                />
              </label>
              <button disabled={busy}>Сменить пароль</button>
              <button
                className="secondary"
                type="button"
                disabled={busy}
                onClick={() =>
                  void run(async () => setEvents(await readAdmin<Audit[]>('/accounts/me/events', session)))
                }
              >
                Мои события
              </button>
              {events && (
                <div className="audit-list">
                  {events.length ? (
                    events.map((x, i) => (
                      <p key={i}>
                        {new Date(x.at).toLocaleString('ru-RU')} · {x.code}
                      </p>
                    ))
                  ) : (
                    <p>Нет событий.</p>
                  )}
                </div>
              )}
            </form>
          )}
        </div>
      </WorkspaceTabPanel>
    </div>
  );
}
