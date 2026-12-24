import { askConfirm } from '../../shared/ui/ActionDialog';
import { useEffect, useState, useRef } from 'react';
import type { FormEvent } from 'react';
import { readAdmin, writeAdmin, deleteAdmin, ApiError, messageOf } from '../../shared/api/api';
import type { Session } from '../../shared/api/api';
import { HardDrive, Server, Settings2, ShieldCheck } from 'lucide-react';
import { NasFiles } from './NasFiles';
import { uncRootError, smbUserError, fieldError, clearCustomErrors } from '../../shared/ui/FormValidation';

interface NasProfile {
  root: string;
  user: string;
  serverPasswordAvailable: boolean;
}
interface NasConfig {
  club: string;
  root: string;
  user: string;
  updated: string;
  local: boolean;
}
interface Club {
  name: string | null;
  conflict: boolean;
}
interface Discovery {
  address: string | null;
  candidates: string[];
}
type SearchState =
  | { kind: 'idle' | 'searching' }
  | { kind: 'found'; address: string }
  | { kind: 'candidates'; addresses: string[] }
  | { kind: 'missing' }
  | { kind: 'error'; message: string };
interface Props {
  session: Session;
  onExpire: () => void;
}

export function NasStoragePanel({ session, onExpire }: Props) {
  const [filesBusy, setFilesBusy] = useState(false);
  const [expanded, setExpanded] = useState(false),
    [defaultsLoading, setDefaultsLoading] = useState(false);
  const [profile, setProfile] = useState<NasProfile | null>(null),
    [club, setClub] = useState<Club | null>(null),
    [saved, setSaved] = useState<NasConfig | null>(null);
  const [root, setRoot] = useState(''),
    [user, setUser] = useState(''),
    [search, setSearch] = useState<SearchState>({ kind: 'idle' });
  const [error, setError] = useState(''),
    [notice, setNotice] = useState(''),
    [busy, setBusy] = useState(false),
    [loading, setLoading] = useState(true),
    [retry, setRetry] = useState(0);
  const password = useRef<HTMLInputElement>(null),
    request = useRef<AbortController | null>(null);
  useEffect(() => {
    if (!notice) return;
    const id = window.setTimeout(() => setNotice(''), 4500);
    return () => window.clearTimeout(id);
  }, [notice]);
  function handleError(e: unknown) {
    if (e instanceof ApiError && e.status === 401) onExpire();
    else setError(messageOf(e));
  }
  useEffect(() => {
    const c = new AbortController();
    Promise.all([
      readAdmin<NasConfig[]>('/storage', session, c.signal),
      readAdmin<Club>('/server-club', session, c.signal),
    ])
      .then(([rows, identity]) => {
        if (c.signal.aborted) return;
        setClub(identity);
        setSaved(rows.find((x) => x.club === identity.name) || null);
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
  useEffect(() => {
    if (!expanded) return;
    const c = new AbortController();
    setRoot(saved && !saved.local ? saved.root : '');
    setUser(saved && !saved.local ? saved.user : '');
    if (saved && !saved.local) return;
    setDefaultsLoading(true);
    readAdmin<NasProfile>('/storage/defaults', session, c.signal)
      .then((p) => {
        if (!c.signal.aborted) {
          setProfile(p);
          setRoot(p.root);
          setUser(p.user);
        }
      })
      .catch((e) => {
        if (!c.signal.aborted) {
          if (e instanceof ApiError && e.status === 401) onExpire();
          else setError(messageOf(e));
        }
      })
      .finally(() => {
        if (!c.signal.aborted) setDefaultsLoading(false);
      });
    return () => c.abort();
  }, [expanded, saved, session, onExpire]);
  useEffect(() => {
    request.current?.abort();
    if (!expanded || ((!saved || saved.local) && !retry) || uncRootError(root)) {
      setSearch({ kind: 'idle' });
      return;
    }
    const c = new AbortController();
    request.current = c;
    setSearch({ kind: 'searching' });
    const timer = window.setTimeout(async () => {
      try {
        const result = await readAdmin<Discovery>(
          '/storage/discovery?' + new URLSearchParams({ root: root.trim() }),
          session,
          c.signal,
        );
        if (c.signal.aborted) return;
        setSearch(
          result.address
            ? { kind: 'found', address: result.address }
            : result.candidates.length
              ? { kind: 'candidates', addresses: result.candidates }
              : { kind: 'missing' },
        );
      } catch (e) {
        if (!c.signal.aborted) {
          if (e instanceof ApiError && e.status === 401) onExpire();
          else setSearch({ kind: 'error', message: messageOf(e) });
        }
      }
    }, 300);
    return () => {
      window.clearTimeout(timer);
      c.abort();
    };
  }, [root, retry, session, onExpire, saved, expanded]);
  async function choose(address: string) {
    if (
      search.kind !== 'candidates' ||
      !search.addresses.includes(address) ||
      !(await askConfirm('Подтвердите, что ' + address + ' принадлежит NAS вашего клуба.'))
    )
      return;
    const [, , host, share] = root.trim().split('\\');
    if (!host || !share) return;
    if (!user.includes('\\') && !user.includes('@')) setUser(host + '\\' + user);
    setRoot('\\\\' + address + '\\' + share);
  }
  async function changeStorage(action: () => Promise<unknown>, message: string) {
    setBusy(true);
    setError('');
    setNotice('');
    try {
      await action();
      setSaved(null);
      setExpanded(false);
      const rows = await readAdmin<NasConfig[]>('/storage', session);
      setSaved(rows.find((x) => x.club === club?.name) || null);
      setNotice(message);
    } catch (e) {
      handleError(e);
    } finally {
      setBusy(false);
    }
  }
  function toggleSettings() {
    setError('');
    setNotice('');
    setProfile(null);
    setDefaultsLoading(false);
    setRetry(0);
    setSearch({ kind: 'idle' });
    setExpanded(!expanded);
  }
  async function useLocal() {
    if (busy || filesBusy || !club?.name || club.conflict || !saved || saved.local) return;
    if (
      !(await askConfirm(
        'Перейти на диск сервера? Сервер удалит настройки подключения. Файлы и личные сохранения гостей останутся на NAS.',
      ))
    )
      return;
    const query = new URLSearchParams({ club: club.name });
    void changeStorage(
      () => deleteAdmin('/storage?' + query, session),
      'Выбран диск сервера. Файлы остались на NAS.',
    );
  }
  async function save(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (busy || !club?.name || club.conflict) return;
    if (
      fieldError(e.currentTarget, 'root', uncRootError(root)) ||
      fieldError(e.currentTarget, 'user', smbUserError(user))
    )
      return;
    const secret = password.current?.value || '';
    if (password.current) password.current.value = '';
    const payload = { club: club.name, root: root.trim(), user: user.trim(), password: secret };
    await changeStorage(
      () => writeAdmin('/storage', session, payload),
      'Подключение и права записи подтверждены. Настройки сохранены.',
    );
  }
  const canUseDefault =
    (!saved || saved.local) &&
    profile?.serverPasswordAvailable &&
    root === profile.root &&
    user === profile.user;
  function useDefault() {
    if (busy || !club?.name || club.conflict || !canUseDefault) return;
    void changeStorage(
      () => writeAdmin('/storage/default', session),
      'NAS подключён с защищённым серверным паролем.',
    );
  }
  return (
    <div className="settings-stack">
      <section className="panel nas-panel nas-connection">
        <div className="nas-head">
          <h2>
            {saved && !saved.local ? <Server size={19} /> : <HardDrive size={19} />}{' '}
            {saved ? saved.root : 'Хранилище'}
          </h2>
          {!loading && club?.name && !club.conflict && (
            <div className="nas-actions">
              {saved && !saved.local && (
                <button className="secondary" disabled={busy || filesBusy} onClick={useLocal}>
                  Перейти на диск сервера
                </button>
              )}
              <button
                className="secondary"
                disabled={busy || filesBusy}
                aria-expanded={expanded}
                onClick={toggleSettings}
              >
                <Settings2 size={16} />
                {expanded ? 'Отмена' : saved && !saved.local ? 'Изменить подключение' : 'Подключить NAS'}
              </button>
            </div>
          )}
        </div>
        {!loading && !busy && saved && club?.name && !club.conflict && (
          <aside className="nas-saves" aria-label="Сохранения GTA 6">
            <ShieldCheck size={18} aria-hidden="true" />
            <div>
              <div className="nas-saves-title">
                <strong>Личные сохранения GTA 6</strong>
                <span>{saved.local ? 'Диск сервера' : 'NAS'}</span>
              </div>
              <p>
                После расширенного запуска гость решает, сохранить ли прогресс. При первом согласии F5
                автоматически создаёт защищённый архив профиля.
              </p>
              <p>
                Стартовый слот <code>gta6-base.zip</code> входит в установку сервера. Файловый менеджер
                скрывает его и личные архивы гостей.
              </p>
            </div>
          </aside>
        )}
        {loading || defaultsLoading ? (
          <p role="status">Загрузка настроек…</p>
        ) : (
          expanded && (
            <form
              onSubmit={save}
              onInput={(e) => clearCustomErrors(e.currentTarget)}
              onChange={(e) => clearCustomErrors(e.currentTarget)}
              className="nas-form"
            >
              <p>
                Клуб {club?.name} · При смене хранилища файлы и личные сохранения гостей останутся на прежнем
                месте.
              </p>
              <label>
                Сетевая папка
                <input
                  name="root"
                  maxLength={260}
                  value={root}
                  onChange={(e) => {
                    setRetry(0);
                    setRoot(e.target.value);
                  }}
                  placeholder="\\truenas\SMBAdmin"
                  required
                  disabled={busy}
                />
              </label>
              <div className="nas-detection" aria-live="polite">
                {search.kind === 'searching' && <p role="status">Определяем адрес NAS через LAN…</p>}
                {search.kind === 'found' && (
                  <p className="online">Найден локальный IP: {search.address}. TCP 445 доступен.</p>
                )}
                {search.kind === 'candidates' && (
                  <>
                    <p>Найдены устройства с нужным именем. Подтвердите свой NAS:</p>
                    {search.addresses.map((ip) => (
                      <button
                        type="button"
                        className="secondary"
                        key={ip}
                        disabled={busy}
                        onClick={() => choose(ip)}
                      >
                        {ip}
                      </button>
                    ))}
                  </>
                )}
                {search.kind === 'missing' && (
                  <p>Адрес автоматически не найден. Повторите поиск или используйте исходное имя.</p>
                )}
                {search.kind === 'error' && <p role="alert">{search.message}</p>}
                <button
                  type="button"
                  className="secondary"
                  disabled={busy || !!uncRootError(root) || search.kind === 'searching'}
                  onClick={() => setRetry((x) => x + 1)}
                >
                  Найти NAS
                </button>
              </div>
              <label>
                Пользователь SMB
                <input
                  name="user"
                  maxLength={256}
                  value={user}
                  onChange={(e) => setUser(e.target.value)}
                  required
                  disabled={busy}
                />
              </label>
              <label>
                Пароль
                <input ref={password} type="password" autoComplete="new-password" required disabled={busy} />
              </label>
              <div className="toolbar">
                <button disabled={busy || !club?.name || club.conflict}>
                  {busy ? 'Подключение…' : 'Проверить и сохранить'}
                </button>
                {canUseDefault && (
                  <button
                    type="button"
                    className="secondary"
                    onClick={useDefault}
                    disabled={busy || !club?.name || club.conflict}
                  >
                    Использовать серверный пароль
                  </button>
                )}
              </div>
            </form>
          )
        )}
        {notice && (
          <p role="status" className="online">
            {notice}
          </p>
        )}
        {error && <p role="alert">{error}</p>}
      </section>
      {!expanded && !busy && saved && club?.name && !club.conflict && (
        <NasFiles
          key={saved.updated}
          local={saved.local}
          busy={filesBusy}
          setBusy={setFilesBusy}
          club={club.name}
          session={session}
          onExpire={onExpire}
        />
      )}
    </div>
  );
}
