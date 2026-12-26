import { SetupHelp } from '../help/HelpDialog';
import { routes } from '../../config/protocol';
import { jsonResponse } from '../../shared/api/http';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { useEffect, useRef, useState } from 'react';
import type { ClipboardEvent, FormEvent, ReactNode } from 'react';
import { HardDrive, Server } from 'lucide-react';
import './initialization.css';
import {
  TelegramProxyFields,
  readTelegramProxy,
  telegramProxyError,
  botTokenError,
} from '../notifications/TelegramProxyFields';
import {
  adminPasswordBounds,
  adminPasswordHint,
  UNC_EXAMPLE,
  uncRootError,
  smbUserError,
  fieldError,
  clearCustomErrors,
} from '../../shared/ui/FormValidation';

interface Grant {
  token: string;
  expiresAt: string;
}
interface LinkStatus {
  id: string;
  expires: string;
  userId: number | null;
  username: string | null;
  delivered: boolean;
}
interface State {
  club: { name: string | null; conflict: boolean };
  owner: { id: string; login: string; name: string; telegramLinked: boolean } | null;
  existingAccounts: number;
  pin: string | null;
  https: { origin: string; fingerprint: string } | null;
  ssh: { client: string; identity: string; reason: string };
  telegram: { id: string; username: string; botId: number }[];
  link: LinkStatus | null;
  nas: string | null;
  storageLocal: boolean;
}
interface Challenge {
  id: string;
  command: string;
  expires: string;
}
type Step = 'club' | 'https' | 'ssh' | 'owner' | 'pin' | 'telegram' | 'link' | 'nas' | 'review';
const steps: { id: Step; title: string; description: string }[] = [
  { id: 'club', title: 'Клуб', description: 'Единственный клуб, обслуживаемый этим сервером.' },
  { id: 'https', title: 'HTTPS', description: 'Проверка защищённого подключения к серверу.' },
  { id: 'ssh', title: 'SSH', description: 'Подготовка индивидуальной ключевой пары F5.' },
  {
    id: 'owner',
    title: 'Старший администратор',
    description: 'Создание или подтверждение личного аккаунта.',
  },
  { id: 'pin', title: 'Единый PIN', description: 'Локальный вход администратора на всех игровых ПК.' },
  { id: 'telegram', title: 'Telegram', description: 'Необязательное подключение бота клуба.' },
  {
    id: 'link',
    title: 'Подтверждение Telegram',
    description: 'Необязательная привязка владельца через личный чат бота.',
  },
  {
    id: 'nas',
    title: 'Хранилище',
    description: 'NAS необязателен. Изменить способ хранения можно в панели управления.',
  },
  { id: 'review', title: 'Завершение', description: 'Повторная проверка обязательных компонентов сервером.' },
];
class SetupError extends Error {
  constructor(
    public status: number,
    message: string,
    public missing: string[] = [],
  ) {
    super(message);
  }
}
async function setup<T>(
  path: string,
  method: 'GET' | 'POST',
  token?: string,
  body?: unknown,
  signal?: AbortSignal,
): Promise<T> {
  const response = await jsonResponse(routes.setup + '/' + path, { method, signal, token, body });
  const raw = await response.text();
  let data: unknown = null;
  if (raw) {
    try {
      data = JSON.parse(raw);
    } catch {
      if (response.ok) throw new Error('Некорректный ответ мастера.');
    }
  }
  if (!response.ok) {
    const e = data as { error?: unknown; missing?: unknown } | null;
    throw new SetupError(
      response.status,
      typeof e?.error === 'string'
        ? e.error
        : response.status === 401
          ? 'Код или сеанс недействителен.'
          : response.status === 429
            ? 'Мастер занят или достигнут лимит попыток.'
            : response.status === 403
              ? 'Откройте мастер локально на ПК сервера.'
              : 'Ошибка HTTP ' + response.status,
      Array.isArray(e?.missing) ? e.missing.filter((v): v is string => typeof v === 'string') : [],
    );
  }
  return data as T;
}
const errorText = (e: unknown) => (e instanceof Error ? e.message : 'Не удалось выполнить запрос.');
const labels: Record<string, string> = {
  club: 'Клуб',
  https: 'HTTPS',
  ssh: 'SSH',
  owner: 'Старший администратор',
  pin: 'Единый PIN',
  nas: 'Хранилище',
};
const codePattern = '[A-Fa-f0-9]{32}';
const codeHint = 'Код должен содержать 32 шестнадцатеричных символа (0–9, A–F).';
function pasteCode(event: ClipboardEvent<HTMLInputElement>) {
  // Validate the entire selection before the browser can truncate it at maxlength.
  event.preventDefault();
  const field = event.currentTarget,
    code = event.clipboardData.getData('text/plain').trim();
  if (!new RegExp('^' + codePattern + '$').test(code)) {
    field.value = '';
    field.setCustomValidity(codeHint);
    field.reportValidity();
    return;
  }
  field.value = code.toUpperCase();
  field.dispatchEvent(new Event('input', { bubbles: true }));
}
function Field({
  label,
  name,
  type = 'text',
  value,
  required = true,
  pattern,
  maxLength,
  minLength,
  placeholder,
  title,
}: {
  label: string;
  name: string;
  type?: string;
  value?: string;
  required?: boolean;
  pattern?: string;
  maxLength?: number;
  minLength?: number;
  placeholder?: string;
  title?: string;
}) {
  return (
    <label>
      {label}
      <input
        name={name}
        type={type}
        defaultValue={value}
        required={required}
        pattern={pattern}
        maxLength={maxLength}
        minLength={minLength}
        placeholder={placeholder}
        title={title}
        autoComplete={type === 'password' ? 'new-password' : 'off'}
        spellCheck={false}
      />
    </label>
  );
}
function Confirm({ children, name = 'confirm' }: { children: ReactNode; name?: string }) {
  return (
    <label className="setup-confirm">
      <input type="checkbox" name={name} required />
      {children}
    </label>
  );
}
function ActionForm({
  busy,
  children,
  submit,
  onSubmit,
}: {
  busy: boolean;
  children: ReactNode;
  submit: string;
  onSubmit: (data: FormData) => Promise<void>;
}) {
  async function send(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (busy) return;
    const form = e.currentTarget;
    const data = new FormData(form);
    const fail = (name: string, error: string) => fieldError(form, name, error);
    if (data.has('proxyMode')) {
      const issue = telegramProxyError(data);
      if (issue && fail(issue.field, issue.message)) return;
      const token = form.elements.namedItem('token');
      if (
        token instanceof HTMLInputElement &&
        fail('token', botTokenError(str(data, 'token'), token.required))
      )
        return;
    }
    if (
      data.has('root') &&
      (fail('root', uncRootError(str(data, 'root'))) || fail('user', smbUserError(str(data, 'user'))))
    )
      return;
    if (
      data.has('repeatPassword') &&
      str(data, 'password') !== str(data, 'repeatPassword') &&
      fail('repeatPassword', 'Пароли не совпадают.')
    )
      return;
    if (
      data.has('repeatPin') &&
      str(data, 'pin') !== str(data, 'repeatPin') &&
      fail('repeatPin', 'PIN не совпадают.')
    )
      return;
    if (data.has('name') && !str(data, 'name').trim() && fail('name', 'Введите непустое название или имя.'))
      return;
    for (const field of form.querySelectorAll<HTMLInputElement>('input[type=password]')) field.value = '';
    await onSubmit(data);
  }
  return (
    <form
      className="setup-fields"
      onInput={(e) => clearCustomErrors(e.currentTarget)}
      onChange={(e) => clearCustomErrors(e.currentTarget)}
      onSubmit={send}
    >
      <fieldset disabled={busy}>
        {children}
        <button>{busy ? 'Проверяем…' : submit}</button>
      </fieldset>
    </form>
  );
}
const str = (data: FormData, key: string) => String(data.get(key) || '');
const checked = (data: FormData, key: string) => data.has(key);

export function InitializationWizard({ onComplete }: { onComplete: () => void }) {
  const [grant, setGrant] = useState<Grant | null>(null),
    [state, setState] = useState<State | null>(null),
    [step, setStep] = useState<Step>('club'),
    [busy, setBusy] = useState(false),
    [error, setError] = useState(''),
    [notice, setNotice] = useState(''),
    [challenge, setChallenge] = useState<Challenge | null>(null),
    [link, setLink] = useState<LinkStatus | null>(null),
    [verified, setVerified] = useState<string[]>([]),
    [missing, setMissing] = useState<string[] | null>(null),
    [sshKey, setSshKey] = useState(''),
    [existing, setExisting] = useState(false);
  const [editNas, setEditNas] = useState(false);
  const active = useRef(false),
    version = useRef(0);
  function reset(message = '') {
    window.dispatchEvent(new Event('f5:clear-validation'));
    version.current++;
    setEditNas(false);
    setGrant(null);
    setState(null);
    setChallenge(null);
    setLink(null);
    setVerified([]);
    setMissing(null);
    setSshKey('');
    setError(message);
    setNotice('');
    setStep('club');
  }
  async function refresh(token: string) {
    const next = await setup<State>('state', 'GET', token);
    setState(next);
    setLink(next.link);
    setExisting(next.existingAccounts > 0);
    return next;
  }
  useEffect(() => {
    if (!grant) return;
    const timer = window.setTimeout(
      () => reset('Сеанс мастера истёк. Получите новый локальный код.'),
      Math.max(0, Date.parse(grant.expiresAt) - Date.now()),
    );
    return () => clearTimeout(timer);
  }, [grant]);
  useEffect(() => {
    if (!grant || step !== 'link') return;
    const c = new AbortController();
    let polling = false;
    const tick = async () => {
      if (polling || active.current) return;
      polling = true;
      try {
        const result = await setup<LinkStatus | null>(
          'telegram/link',
          'GET',
          grant.token,
          undefined,
          c.signal,
        );
        if (!c.signal.aborted) setLink(result);
      } catch (e) {
        if (!c.signal.aborted && e instanceof SetupError && e.status === 401) reset('Сеанс мастера истёк.');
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
  }, [grant, step]);
  async function run(action: () => Promise<void>) {
    if (active.current) return;
    active.current = true;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      await action();
    } catch (e) {
      if (e instanceof SetupError && e.status === 401 && grant) reset(e.message);
      else {
        setError(errorText(e));
        if (e instanceof SetupError && e.missing.length) setMissing(e.missing);
      }
    } finally {
      active.current = false;
      setBusy(false);
    }
  }
  async function exchange(data: FormData) {
    await run(async () => {
      const g = await setup<Grant>('session', 'POST', undefined, {
        code: str(data, 'code').trim().toUpperCase(),
      });
      if (!g?.token || !Number.isFinite(Date.parse(g.expiresAt)))
        throw new Error('Некорректный сеанс мастера.');
      await refresh(g.token);
      setGrant(g);
    });
  }
  async function operation(path: string, body: unknown, success: string, mark?: string) {
    if (!grant) return;
    const v = version.current;
    await run(async () => {
      await setup(path, 'POST', grant.token, body);
      if (version.current !== v) return;
      await refresh(grant.token);
      if (version.current !== v) return;
      setMissing(null);
      if (mark === 'nas') setEditNas(false);
      if (mark) setVerified((old) => [...new Set([...old, mark])]);
      setNotice(success);
    });
  }
  const index = steps.findIndex((s) => s.id === step),
    current = steps[index];
  function navigate(next: Step) {
    window.dispatchEvent(new Event('f5:clear-validation'));
    setStep(next);
    setEditNas(false);
    setError('');
    setNotice('');
  }
  const shell = (content: ReactNode) => (
    <main className="setup-shell">
      <header className="setup-header">
        <div className="brand">
          <b>F5</b>
          <div>
            DeviceOps<small>SERVER INITIALIZATION</small>
          </div>
        </div>
        <span className="setup-local">Локальная настройка сервера</span>
      </header>
      {content}
      <SetupHelp />
    </main>
  );
  if (!grant || !state)
    return shell(
      <section className="setup-entry panel">
        <span className="eyebrow">ПЕРВЫЙ ЗАПУСК</span>
        <h1>Настройте F5 Server</h1>
        <p>Введите одноразовый код с компьютера, на котором запущен F5 Server.</p>
        <p>
          В консоли Windows нажмите клавишу <kbd>C</kbd>. Если буфер обмена недоступен, выделите код в
          терминале и скопируйте его вручную.
        </p>
        <ActionForm busy={busy} submit="Подтвердить локальный доступ" onSubmit={exchange}>
          <label>
            Одноразовый код
            <input
              name="code"
              type="password"
              autoComplete="one-time-code"
              required
              pattern={codePattern}
              title={codeHint}
              maxLength={32}
              onPaste={pasteCode}
            />
          </label>
        </ActionForm>
        {error && (
          <p role="alert" className="feedback error">
            {error}
          </p>
        )}
      </section>,
    );
  const local = state.storageLocal ?? !state.nas;
  const storageLabel = local ? 'Диск сервера' : 'NAS';
  let content: ReactNode;
  switch (step) {
    case 'club':
      content = (
        <ActionForm
          busy={busy}
          submit="Сохранить клуб"
          onSubmit={(d) => operation('club', { name: str(d, 'name'), confirm: true }, 'Клуб подтверждён.')}
        >
          <Field label="Название клуба" name="name" value={state.club.name || ''} maxLength={80} />
          {state.club.conflict && (
            <p role="alert">Конфликт существующих регистраций. Не меняйте название автоматически.</p>
          )}
          <Confirm>Подтверждаю название клуба.</Confirm>
        </ActionForm>
      );
      break;
    case 'https':
      content = (
        <>
          <p>
            {state.https
              ? state.https.origin
              : 'HTTPS listener не настроен. Подготовьте LAN HTTPS на сервере и при необходимости перезапустите его.'}
          </p>
          {state.https && (
            <p className="setup-fingerprint">
              SHA-256: <code>{state.https.fingerprint}</code>
            </p>
          )}
          <button
            disabled={busy}
            onClick={() =>
              void operation('https', undefined, 'HTTPS подтверждён фактическим соединением.', 'https')
            }
          >
            Проверить HTTPS
          </button>
        </>
      );
      break;
    case 'ssh':
      content = (
        <>
          <p>
            OpenSSH: {state.ssh.client === 'ready' ? 'доступен' : 'не подтверждён'}. Ключ:{' '}
            {state.ssh.identity === 'available' ? 'найден' : 'требует подготовки'}.
          </p>
          <p>В Windows подготовьте OpenSSH Client через меню «Пуск». Сохраните существующие ключи.</p>
          <ActionForm
            busy={busy}
            submit="Подготовить и проверить SSH"
            onSubmit={async () => {
              await run(async () => {
                const r = await setup<{ publicKey: string; fingerprint: string }>(
                  'ssh',
                  'POST',
                  grant.token,
                  { confirm: true },
                );
                setSshKey(r.publicKey);
                setVerified((v) => [...new Set([...v, 'ssh'])]);
                await refresh(grant.token);
                setNotice('SSH-пара подтверждена.');
              });
            }}
          >
            <Confirm>Подтверждаю подготовку управляемой пары SSH.</Confirm>
          </ActionForm>
          {sshKey && <pre className="setup-fingerprint">{sshKey}</pre>}
        </>
      );
      break;
    case 'owner':
      content = (
        <>
          <p>
            {state.owner
              ? 'Выбран: ' + state.owner.name + ' (' + state.owner.login + ').'
              : 'Выберите старшего администратора. При миграции используйте действующий аккаунт.'}
          </p>
          <label className="setup-confirm">
            <input
              type="checkbox"
              checked={existing}
              disabled={busy || !!state.owner}
              onChange={(e) => setExisting(e.target.checked)}
            />
            Использовать существующий аккаунт
          </label>
          <ActionForm
            busy={busy}
            submit="Подтвердить владельца"
            onSubmit={(d) =>
              operation(
                'owner',
                {
                  login: str(d, 'login'),
                  password: str(d, 'password'),
                  name: str(d, 'name'),
                  repeatPassword: str(d, 'repeatPassword'),
                  existing: existing || !!state.owner,
                  confirm: true,
                },
                'Владелец подтверждён.',
              )
            }
          >
            <Field
              label="Логин"
              name="login"
              value={state.owner?.login}
              pattern={'[A-Za-z0-9_.\\-]{3,48}'}
              title="От 3 до 48 символов: латинские буквы, цифры, точка, дефис или подчёркивание."
            />
            {!existing && !state.owner && <Field label="Имя" name="name" maxLength={80} />}
            <Field label="Пароль" name="password" type="password" {...adminPasswordBounds} />
            <p>Длина пароля — {adminPasswordHint}.</p>
            {!existing && !state.owner && (
              <Field label="Повтор пароля" name="repeatPassword" type="password" {...adminPasswordBounds} />
            )}
            <Confirm>Подтверждаю выбор старшего администратора.</Confirm>
          </ActionForm>
        </>
      );
      break;
    case 'pin':
      content = (
        <>
          <p>
            {state.pin
              ? 'Единый PIN уже настроен. Не меняйте его без необходимости.'
              : 'Задайте 6–10 цифр. Настройка распространяется на новые ПК автоматически.'}
          </p>
          <ActionForm
            busy={busy}
            submit="Сохранить единый PIN"
            onSubmit={(d) =>
              operation(
                'pin',
                { pin: str(d, 'pin'), repeatPin: str(d, 'repeatPin'), confirm: true },
                'PIN сохранён, прежние сеансы отозваны.',
              )
            }
          >
            <Field
              label="PIN"
              name="pin"
              type="password"
              pattern="[0-9]{6,10}"
              title="Введите от 6 до 10 цифр."
              maxLength={10}
            />
            <Field
              label="Повтор PIN"
              name="repeatPin"
              type="password"
              pattern="[0-9]{6,10}"
              title="Введите от 6 до 10 цифр."
              maxLength={10}
            />
            <Confirm>Подтверждаю PIN для всех ПК клуба.</Confirm>
          </ActionForm>
        </>
      );
      break;
    case 'telegram':
      content = (
        <>
          <p>
            {state.telegram.length === 1
              ? 'Подключён @' +
                state.telegram[0].username +
                '. Для повторной проверки можно оставить токен пустым.'
              : 'Создайте отдельного бота через BotFather.'}
          </p>
          <ActionForm
            busy={busy}
            submit="Проверить и подключить бота"
            onSubmit={(d) =>
              operation(
                'telegram',
                {
                  token: str(d, 'token'),
                  removeWebhook: checked(d, 'removeWebhook'),
                  proxy: readTelegramProxy(d),
                  confirm: true,
                },
                'Бот подключён.',
              )
            }
          >
            <Field
              label="Токен BotFather"
              name="token"
              type="password"
              required={state.telegram.length !== 1}
              maxLength={128}
            />
            <TelegramProxyFields
              key={String(state.telegram.length)}
              existing={state.telegram.length === 1}
              busy={busy}
            />
            <label className="setup-confirm">
              <input type="checkbox" name="removeWebhook" />
              Разрешаю отключить существующий webhook этого бота.
            </label>
            <Confirm>Подтверждаю подключение бота клуба.</Confirm>
          </ActionForm>
          <button className="secondary" disabled={busy} onClick={() => navigate('nas')}>
            Пропустить Telegram — настроить позднее
          </button>
        </>
      );
      break;
    case 'link':
      content = (
        <>
          <p>
            {state.owner?.telegramLinked
              ? 'У аккаунта есть привязка. Финальная проверка требует подтверждения именно этим ботом.'
              : 'Подтвердите личный аккаунт владельца.'}
          </p>
          <ActionForm
            busy={busy}
            submit="Получить одноразовый код"
            onSubmit={async (d) => {
              await run(async () => {
                const c = await setup<Challenge>('telegram/link', 'POST', grant.token, {
                  target: str(d, 'target'),
                });
                setChallenge(c);
                setLink(null);
                setMissing(null);
                setNotice('Откройте личный чат бота и отправьте команду.');
              });
            }}
          >
            <Field
              label="Telegram ID или @username (необязательно)"
              name="target"
              required={false}
              maxLength={40}
            />
          </ActionForm>
          {challenge && (
            <section className="setup-proof">
              <p>Отправьте боту команду до {new Date(challenge.expires).toLocaleTimeString()}.</p>
              <pre>{challenge.command}</pre>
            </section>
          )}
          {link?.delivered && link.userId != null ? (
            <ActionForm
              busy={busy}
              submit="Подтвердить привязку"
              onSubmit={() =>
                operation(
                  'telegram/confirm',
                  { challengeId: link.id, userId: link.userId, confirm: true },
                  'Telegram владельца подтверждён.',
                  'telegram',
                )
              }
            >
              <Confirm>
                Подтверждаю Telegram {link.username ? '@' + link.username : ''} (ID {link.userId}).
              </Confirm>
            </ActionForm>
          ) : (
            <p role="status">
              {link?.userId ? 'Ожидается подтверждение доставки.' : 'Ожидается сообщение в личном чате бота.'}
            </p>
          )}
          <button className="secondary" disabled={busy} onClick={() => navigate('nas')}>
            Пропустить привязку
          </button>
        </>
      );
      break;
    case 'nas':
      content = (
        <>
          <div className="setup-proof setup-storage">
            <strong>
              {local ? <HardDrive size={19} /> : <Server size={19} />} {storageLabel}
            </strong>
            <p>
              {local
                ? 'F5 автоматически создаст служебную папку на этом сервере.'
                : 'Сохранённое подключение останется активным.'}
            </p>
            <div className="toolbar">
              <button disabled={busy} onClick={() => navigate('review')}>
                {local ? 'Продолжить без NAS' : 'Продолжить с NAS'}
              </button>
              <button
                className="secondary"
                disabled={busy}
                onClick={() =>
                  void operation('nas/verify', undefined, 'Чтение, запись и удаление проверены.', 'nas')
                }
              >
                {local ? 'Проверить папку' : 'Проверить сохранённый NAS'}
              </button>
            </div>
          </div>
          <div className="toolbar">
            <button
              className="secondary"
              disabled={busy}
              aria-expanded={editNas}
              onClick={() => setEditNas(!editNas)}
            >
              {editNas ? 'Отменить настройку' : local ? 'Подключить NAS' : 'Изменить подключение'}
            </button>
            {!local && (
              <button
                className="secondary"
                disabled={busy}
                onClick={async () => {
                  if (
                    await askConfirm(
                      'Перейти на диск сервера? Сервер удалит настройки подключения. Файлы останутся на NAS.',
                    )
                  )
                    void operation(
                      'nas/local',
                      { confirm: true },
                      'Выбран диск сервера. Файлы остались на NAS.',
                      'nas',
                    );
                }}
              >
                Перейти на диск сервера
              </button>
            )}
          </div>
          {editNas && (
            <>
              <p>
                Укажите отдельную сетевую папку и учётную запись с правом записи. При смене хранилища файлы
                останутся на прежнем месте.
              </p>
              <ActionForm
                busy={busy}
                submit="Проверить и сохранить NAS"
                onSubmit={(d) =>
                  operation(
                    'nas',
                    {
                      root: str(d, 'root').trim(),
                      user: str(d, 'user').trim(),
                      password: str(d, 'password'),
                      confirm: true,
                    },
                    'NAS проверен и сохранён.',
                    'nas',
                  )
                }
              >
                <Field
                  label="UNC-путь"
                  name="root"
                  placeholder={UNC_EXAMPLE}
                  title="Два обратных слеша перед сервером, один перед именем общей папки."
                  maxLength={260}
                />
                <Field label="Логин SMB" name="user" maxLength={256} />
                <Field label="Пароль SMB" name="password" type="password" maxLength={512} />
                <Confirm>Подтверждаю сетевой ресурс и реквизиты.</Confirm>
              </ActionForm>
            </>
          )}
        </>
      );
      break;
    case 'review':
      content = (
        <>
          <p>
            Файлы будут храниться {local ? 'на диске сервера' : 'на NAS'}. Сервер проверит доступ к папке и
            остальные настройки.
          </p>
          <button
            className="secondary"
            disabled={busy}
            onClick={() =>
              void run(async () => {
                const result = await setup<{ ready: boolean; missing: string[] }>(
                  'check',
                  'POST',
                  grant.token,
                );
                setMissing(result.missing);
                setNotice(result.ready ? 'Все проверки пройдены.' : 'Есть незавершённые проверки.');
              })
            }
          >
            Проверить готовность
          </button>
          {missing && (
            <ul className="setup-checks">
              {Object.entries(labels).map(([id, label]) => (
                <li key={id}>
                  {missing.includes('club') && id !== 'club' ? '○ ' : missing.includes(id) ? '✕ ' : '✓ '}
                  {id === 'nas' ? storageLabel : label}
                </li>
              ))}
            </ul>
          )}
          <ActionForm
            busy={busy}
            submit="Завершить инициализацию"
            onSubmit={() =>
              run(async () => {
                await setup('complete', 'POST', grant.token, { confirm: true });
                reset();
                onComplete();
              })
            }
          >
            <Confirm>Подтверждаю завершение настройки. Сервер выполнит окончательную проверку.</Confirm>
          </ActionForm>
        </>
      );
      break;
  }
  return shell(
    <div className="setup-layout">
      <nav className="setup-steps panel" aria-label="Шаги настройки">
        <span className="eyebrow">ШАГИ НАСТРОЙКИ</span>
        {steps.map((s, i) => (
          <button
            type="button"
            className="secondary"
            aria-current={s.id === step ? 'step' : undefined}
            disabled={busy}
            key={s.id}
            onClick={() => navigate(s.id)}
          >
            <span className="setup-number">{i + 1}</span>
            <span>
              {s.title}
              {verified.includes(s.id) && <small> · Проверено</small>}
            </span>
          </button>
        ))}
      </nav>
      <section className="setup-main panel" key={step}>
        <span className="eyebrow">
          ШАГ {index + 1} ИЗ {steps.length}
        </span>
        <h1>{current.title}</h1>
        <p>{current.description}</p>
        {content}
        {error && (
          <p className="feedback error" role="alert">
            {error}
          </p>
        )}
        {notice && (
          <p className="feedback" role="status">
            {notice}
          </p>
        )}
        <footer className="setup-actions">
          <button
            className="secondary"
            disabled={busy || index === 0}
            onClick={() => navigate(steps[index - 1].id)}
          >
            Назад
          </button>
          {step !== 'nas' && index < steps.length - 1 && (
            <button className="secondary" disabled={busy} onClick={() => navigate(steps[index + 1].id)}>
              Следующий шаг
            </button>
          )}
          <button className="secondary" disabled={busy} onClick={() => reset()}>
            Закрыть сеанс
          </button>
        </footer>
      </section>
    </div>,
  );
}
