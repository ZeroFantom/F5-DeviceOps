import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { SshConsole, sshConflict, type SshEvidence } from '../network/SshConsole';
import { NavAction, SelectField } from '../../shared/ui/WorkspaceUi';
import { ChevronDown, CircleHelp } from 'lucide-react';
import { Pagination } from '../../shared/ui/Pagination';
import './remote-deployment.css';
import { useEffect, useRef, useState } from 'react';
import { writeAdmin } from '../../shared/api/api';
import { date } from '../../shared/stations/TelemetryUi';
import { Feedback, BlockReason } from '../../shared/ui/AdminUi';
interface Host {
  stationId?: string | null;
  stationName?: string | null;
  ip: string;
  hostname: string | null;
  nameSource: string;
  reachable: boolean;
  deviceType: string;
  ports: string[];
  checkedAt: string;
}
interface Plan {
  id: string;
  ip: string;
  machine: string;
  club: string;
  channel: string;
  state: string;
  expiresAt: string;
  agentId?: string | null;
  detail?: string;
}
interface Remote {
  ready: boolean;
  networkOrigin?: string | null;
  version: string;
  sshReady: boolean;
  sshTrusted: string[];
  signedUpdateReady?: boolean;
  updaterFingerprint?: string | null;
  clubPolicy?: { club: string; agentUser: string; sshAdmin: string } | null;
}
interface Preflight {
  ip: string;
  hostname: string;
  checkedAt: string;
  winRm: string;
  ssh: string;
  wmi: string;
  smb: string;
  deviceType: string;
}
interface Result {
  id: string;
  state: string;
  detail: string;
}
interface Club {
  name: string | null;
  conflict: boolean;
}
interface Operation {
  id: string;
  stage: string;
  status: string;
  percent: number | null;
}
interface SshObservation extends SshEvidence {
  state: string;
  at?: string | null;
  ip?: string | null;
  probeState?: string | null;
  lastProbe?: string | null;
  autoPending?: boolean;
}
const probeLabels: Record<string, string> = {
  checking: 'Проверяется',
  verified: 'Вход и права подтверждены',
  'read-only': 'Нет прав администратора',
  'windows-server': 'Обнаружен Windows Server',
  'trust-review': 'Требуется проверка доверия',
  unsupported: 'Клиент или ключ недоступен',
  denied: 'Вход или личность ПК не подтверждены',
  invalidated: 'Условия изменились',
  unconfirmed: 'Нет нового подтверждения от службы',
};
const hostLabel = (h: Host) => [h.stationName || h.hostname, h.ip].filter(Boolean).join(' · ');
function sshReason(h: Host, r: Remote) {
  if (!r.clubPolicy) return 'Не задана политика SSH';
  if (!r.sshReady) return 'SSH сервера не готов';
  if (!h.stationId && !r.sshTrusted.includes(h.ip)) return 'Нет допуска к первичной установке по SSH';
  return '';
}
function connection(h: Host, r: Remote | null) {
  const ssh = h.ports.includes('SSH'),
    winrm = h.ports.includes('WinRM HTTPS');
  const dns = !!h.hostname && h.nameSource === 'dns';
  const hasSshName = dns || (!!h.hostname && h.nameSource === 'netbios');
  // Selection requires a discovered channel and a compatible LAN name. Authority to deploy is checked separately.
  const disabled = !((winrm && dns) || (ssh && hasSshName));
  const reason =
    !ssh && !winrm
      ? 'Нет ответа по SSH (22) и WinRM HTTPS (5986)'
      : !hasSshName
        ? 'Нет подтверждённого имени ПК'
        : disabled
          ? 'Для WinRM HTTPS нужно имя DNS'
          : !r
            ? ''
            : !r.ready
              ? 'Сервер не готов к установке'
              : winrm && dns
                ? ''
                : sshReason(h, r);
  return {
    disabled,
    reason,
    detail: reason || [dns && winrm ? 'WinRM HTTPS' : '', ssh ? 'SSH' : ''].filter(Boolean).join(' / '),
  };
}

function SshReport({
  observation,
  error,
  ip,
}: {
  observation: SshObservation | null;
  error: string;
  ip: string;
}) {
  if (error) return <small role="alert">Сведения о SSH недоступны. {error}</small>;
  if (!observation) return <small role="status">Загрузка отчёта службы…</small>;
  if (observation.state === 'not-observed')
    return <small>Служба ещё не подтвердила настройку OpenSSH.</small>;
  if (observation.state === 'conflict')
    return <small className="remote-warning">{sshConflict(observation)}</small>;
  if (observation.ip && observation.ip !== ip)
    return <small>Последний отчёт SSH получен с другого адреса.</small>;
  const status =
    probeLabels[observation.probeState || ''] ||
    (observation.autoPending ? 'Ожидается проверка' : 'Проверки ещё не было');
  return (
    <div className="remote-report">
      <small>Отчёт службы · {date(observation.at)}</small>
      <span>
        Последняя проверка SSH · {status}
        {observation.lastProbe ? ' · ' + date(observation.lastProbe) : ''}
      </span>
    </div>
  );
}

function HostStatus({ host: h, remote: r, ...props }: PageProps & { host: Host; remote: Remote | null }) {
  const ssh = h.ports.includes('SSH'),
    winrm = h.ports.includes('WinRM HTTPS');
  const nameSource =
    h.hostname && (h.nameSource === 'dns' ? 'DNS' : h.nameSource === 'netbios' ? 'NetBIOS' : '');
  const sshReady = r?.sshReady && !!r.clubPolicy;
  // The fresh-install allowlist omits existing SSH bindings. It cannot describe the current trust of a registered station.
  const listed = r && ssh ? r.sshTrusted.includes(h.ip) : null;
  const report = useResource<SshObservation>(
    h.stationId ? '/agents/' + encodeURIComponent(h.stationId) + '/ssh-candidate' : null,
    props,
    timing.poll.fleet,
  );
  const observation = report.error ? null : report.data;
  const trust = h.stationId
    ? !observation
      ? 'Нет данных'
      : observation.state === 'conflict'
        ? 'Конфликт'
        : observation.state === 'not-observed'
          ? 'Нет отчёта'
          : observation.ip !== h.ip
            ? 'Адрес изменился'
            : observation.probeState === 'verified'
              ? 'Вход подтверждался'
              : 'Вход не подтверждён'
    : listed == null
      ? 'Нет данных'
      : listed
        ? 'Ключ в списке сервера'
        : 'Нужна проверка';
  return (
    <section className="remote-status" aria-label={'Диагностика ' + hostLabel(h)}>
      <dl>
        <div>
          <dt>Имя Windows</dt>
          <dd>{nameSource ? h.hostname + ' · ' + nameSource : 'Не подтверждено'}</dd>
        </div>
        <div>
          <dt>SSH · 22</dt>
          <dd data-ok={ssh}>{ssh ? 'Есть ответ' : 'Нет ответа'}</dd>
        </div>
        <div>
          <dt>WinRM HTTPS · 5986</dt>
          <dd data-ok={winrm}>{winrm ? 'Есть ответ' : 'Нет ответа'}</dd>
        </div>
        <div>
          <dt>SSH сервера</dt>
          <dd data-ok={sshReady}>
            {!r ? 'Нет данных' : sshReady ? 'Готов' : !r.clubPolicy ? 'Нет политики клуба' : 'Не готов'}
          </dd>
        </div>
        <div>
          <dt>Доверие к ПК</dt>
          <dd>{trust}</dd>
        </div>
      </dl>
      <small>Обнаружение в сети · {date(h.checkedAt)}</small>
      {h.stationId && observation && (
        <SshConsole
          {...props}
          stationId={h.stationId}
          data={observation}
          ip={h.ip}
          unavailable={!ssh || !h.reachable ? 'Нет ответа SSH' : !sshReady ? 'SSH сервера не готов' : ''}
        />
      )}
      {listed === false && (
        <small>
          Первичная установка по SSH недоступна.
          {h.stationId ? ' Для проверки привязки откройте подготовку ПК.' : ''}
        </small>
      )}
      {winrm && nameSource !== 'DNS' && <small>Для WinRM HTTPS требуется имя DNS.</small>}
      {!winrm && h.ports.includes('WinRM HTTP') && (
        <small>Обнаружен WinRM HTTP (5985). Для установки нужен HTTPS (5986).</small>
      )}
      {h.stationId ? (
        <div className="remote-connected">
          <div>
            <strong>Служба F5 уже на связи</strong>
            <SshReport observation={observation} error={report.error} ip={h.ip} />
          </div>
          <NavAction to={'#hardware?pc=' + encodeURIComponent(h.stationId) + '&section=preparation'}>
            Подготовка ПК
          </NavAction>
        </div>
      ) : (
        <div className="remote-connected">
          <small>Если удалённый канал недоступен, запустите Updater на станции.</small>
          <NavAction to="#deployment">Первое подключение</NavAction>
        </div>
      )}
    </section>
  );
}

function ConnectionIssues({ rows, remote, ...props }: PageProps & { rows: Host[]; remote: Remote | null }) {
  const [open, setOpen] = useState(false),
    [selected, setSelected] = useState(''),
    [page, setPage] = useState(0);
  const size = 6,
    current = Math.min(page, Math.max(0, Math.ceil(rows.length / size) - 1));
  if (!rows.length) return null;
  return (
    <div className="remote-issues">
      <button
        type="button"
        className="secondary remote-toggle"
        aria-expanded={open}
        onClick={() => setOpen(!open)}
      >
        <CircleHelp size={16} />
        Причины недоступности · {rows.length}
        <ChevronDown size={16} />
      </button>
      {open && (
        <div className="remote-list">
          {rows.slice(current * size, (current + 1) * size).map((h) => {
            const key = JSON.stringify([h.ip, h.hostname, h.stationId]),
              expanded = key === selected;
            return (
              <article key={key}>
                <button
                  type="button"
                  className="secondary remote-row"
                  aria-expanded={expanded}
                  aria-label={'Состояние ' + hostLabel(h)}
                  onClick={() => setSelected(expanded ? '' : key)}
                >
                  <b>{hostLabel(h)}</b>
                  <span>{connection(h, remote).reason}</span>
                  <ChevronDown size={16} />
                </button>
                {expanded && <HostStatus {...props} host={h} remote={remote} />}
              </article>
            );
          })}
          {rows.length > size && (
            <Pagination
              total={rows.length}
              page={current}
              size={size}
              onPage={setPage}
              label="ПК с недоступными каналами"
            />
          )}
        </div>
      )}
    </div>
  );
}

const localAdmin = ['localhost', '127.0.0.1', '[::1]'].includes(location.hostname);
export function RemoteDeploymentPanel(props: PageProps) {
  const lan = useResource<{
      hosts: Host[];
      approvals: Plan[];
      enabled: boolean;
      state: string;
      lastCycle: string | null;
    }>('/lan', props, 2000),
    remote = useResource<Remote>('/deployment/remote', props, timing.poll.fleet),
    m = useMutation(props),
    club = useResource<Club>('/server-club', props),
    operations = useResource<Operation[]>('/operations?limit=100', props, timing.poll.active);
  const [selected, setSelected] = useState(''),
    [preflight, setPreflight] = useState<Preflight | null>(null),
    [policy, setPolicy] = useState(true),
    [updater, setUpdater] = useState(false),
    [agentUser, setAgentUser] = useState(''),
    [ip, setIp] = useState(() => new URLSearchParams(location.hash.split('?')[1] || '').get('pc') || ''),
    [transport, setTransport] = useState('');
  const user = useRef<HTMLInputElement>(null),
    password = useRef<HTMLInputElement>(null);
  const secure =
    (location.protocol === 'https:' && !localAdmin) || (localAdmin && !!remote.data?.networkOrigin);
  const plans = lan.data?.approvals || [],
    plan =
      plans.find((p) => p.id === selected) ||
      plans.find((p) => p.ip === ip && ['running', 'review'].includes(p.state)),
    host = lan.data?.hosts.find((h) => h.ip === (plan?.ip || ip)),
    r = remote.data;
  const candidates = (lan.data?.hosts || []).filter(
    (h) => h.reachable && ['windows-workstation', 'windows-candidate'].includes(h.deviceType),
  );
  const status = remote.error ? null : r;
  const issues = candidates.filter((h) => connection(h, status).reason);
  const available =
    !!lan.data?.enabled &&
    !lan.error &&
    !!host?.reachable &&
    !!host.hostname &&
    ['windows-workstation', 'windows-candidate'].includes(host.deviceType);
  const fresh =
    available &&
    !!host &&
    (host.nameSource === 'dns' || ((plan?.channel || transport) === 'SSH' && host.nameSource === 'netbios'));
  useEffect(() => {
    if (host && !transport && !selected)
      setTransport(
        host.nameSource === 'dns' && host.ports.includes('WinRM HTTPS')
          ? 'WinRM HTTPS'
          : host.ports.includes('SSH')
            ? 'SSH'
            : '',
      );
  }, [host, transport, selected]);
  const existing =
    host &&
    plans.find(
      (p) =>
        p.ip === host.ip &&
        (p.state === 'running' ||
          p.state === 'review' ||
          (p.state === 'approved' && Date.parse(p.expiresAt) > Date.now())),
    );
  const op = operations.data?.find((x) => x.id === plan?.id);
  const activeChannel = plan?.channel || transport,
    ssh = activeChannel === 'SSH',
    eligible =
      !!plan &&
      plan.state === 'approved' &&
      Date.parse(plan.expiresAt) > Date.now() &&
      fresh &&
      !!host?.hostname &&
      host.hostname.split('.')[0].toLowerCase() === plan.machine.toLowerCase() &&
      host.ports.includes(plan.channel) &&
      ['SSH', 'WinRM HTTPS'].includes(plan.channel);
  const updateId = host?.stationId || null;
  const action = updateId ? 'Обновить через F5' : plan ? 'Запустить установку' : 'Развернуть ПК';
  const trusted =
    !!r?.ready &&
    (!updateId || (!!r.signedUpdateReady && !!r.updaterFingerprint)) &&
    (!ssh || (r.sshReady && !!host && (!!updateId || r.sshTrusted.includes(host.ip)) && !!r.clubPolicy));
  const direct =
    !!host &&
    fresh &&
    !plan &&
    !existing &&
    !!club.data?.name &&
    !club.data.conflict &&
    ['SSH', 'WinRM HTTPS'].includes(transport) &&
    host.ports.includes(transport);
  const valid =
    secure &&
    (eligible || direct) &&
    trusted &&
    !lan.error &&
    !remote.error &&
    preflight?.deviceType !== 'windows-server';
  const deployReason = m.busy
    ? 'Выполняется запрос.'
    : !secure
      ? 'Требуется доверенный HTTPS.'
      : lan.error || remote.error
        ? 'Нет актуальных данных LAN или сервера.'
        : !fresh
          ? 'Не подтверждено имя или доступность станции.'
          : preflight?.deviceType === 'windows-server'
            ? 'Установка на Windows Server запрещена.'
            : !activeChannel
              ? 'Выберите канал подключения.'
              : !trusted
                ? !r?.ready
                  ? 'Сервер не подтвердил готовность удалённой установки.'
                  : updateId && (!r.signedUpdateReady || !r.updaterFingerprint)
                    ? 'Сервер ещё не подтвердил подписанный выпуск F5.'
                    : (host && sshReason(host, r)) || 'Нет допуска к установке.'
                : !eligible && !direct
                  ? 'План просрочен, уже выполняется или не подтверждён клуб/канал.'
                  : null;
  function choose(h: Host) {
    const p = plans.find(
      (p) =>
        p.ip === h.ip &&
        (p.state === 'running' ||
          p.state === 'review' ||
          (p.state === 'approved' && Date.parse(p.expiresAt) > Date.now())),
    );
    select(p?.id || '');
    setIp(h.ip);
    setTransport(
      p?.channel ||
        (h.nameSource === 'dns' && h.ports.includes('WinRM HTTPS')
          ? 'WinRM HTTPS'
          : h.ports.includes('SSH')
            ? 'SSH'
            : ''),
    );
  }
  function select(id: string) {
    if (user.current) user.current.value = '';
    if (password.current) password.current.value = '';
    setSelected(id);
    setPreflight(null);
    setPolicy(true);
    setUpdater(false);
    setAgentUser('');
  }
  async function check() {
    if (
      !host?.hostname ||
      !fresh ||
      !secure ||
      !(await askConfirm(
        'Проверить каналы управления ' + host.hostname + ' · ' + host.ip + ' без установки?',
      ))
    )
      return;
    await m.run(async () => {
      setPreflight(
        await writeAdmin<Preflight>('/deployment/preflight', props.session, {
          ip: host.ip,
          hostname: host.hostname,
          confirmed: true,
        }),
      );
      lan.refresh();
    });
  }
  async function execute() {
    if (!valid || !host?.hostname) return;
    if (updateId) {
      const fingerprint = r?.updaterFingerprint;
      if (
        !fingerprint ||
        !(await askConfirm(
          'Назначить обновление F5 ' +
            r?.version +
            ' для ' +
            hostLabel(host) +
            '? Регистрация сохранится.\nОтпечаток ключа выпуска · ' +
            fingerprint,
        ))
      )
        return;
      await submit({
        hostname: host.hostname,
        confirmed: true,
        useClubPolicy: true,
        updaterFingerprint: fingerprint,
        updateStationId: updateId,
      });
      return;
    }
    const username = ssh ? '' : user.current?.value.trim() || '',
      secret = ssh ? '' : password.current?.value || '',
      useClubPolicy = ssh || (policy && !!r?.clubPolicy),
      account = useClubPolicy ? '' : agentUser.trim(),
      fingerprint = !ssh && updater ? r?.updaterFingerprint : null;
    if (Boolean(username) !== Boolean(secret)) {
      m.setError(
        username
          ? 'Введите пароль Windows либо оставьте оба поля пустыми для Kerberos.'
          : 'Введите пользователя Windows либо оставьте оба поля пустыми для Kerberos.',
      );
      (username ? password.current : user.current)?.focus();
      return;
    }
    if (
      !useClubPolicy &&
      (account.length > 20 || !/^[\p{L}\p{Nd}_-](?:[\p{L}\p{Nd}_. -]*[\p{L}\p{Nd}_-])?$/u.test(account))
    ) {
      m.setError(
        'Укажите локальное имя пользователя агента длиной до 20 символов. Пробелы и точки допустимы только внутри имени.',
      );
      return;
    }
    const machine = host.hostname.split('.')[0];
    if (!/^[A-Za-z0-9][A-Za-z0-9-]{0,14}$/.test(machine)) {
      m.setError('Некорректное имя Windows.');
      return;
    }
    if (!(await askConfirm('Установить F5 на ' + machine + ' (' + host.ip + ') по ' + activeChannel + '?')))
      return;
    if (fingerprint && !(await askConfirm('Подтвердите доверенный отпечаток ключа: ' + fingerprint))) return;
    if (user.current) user.current.value = '';
    if (password.current) password.current.value = '';
    await submit({
      hostname: host.hostname,
      username,
      password: secret,
      confirmed: true,
      agentUser: account || null,
      updaterFingerprint: fingerprint || null,
      useClubPolicy,
    });
  }
  async function submit(request: Record<string, unknown>) {
    if (!host) return;
    await m.run(async () => {
      try {
        const result = plan
          ? await writeAdmin<Result>(
              '/lan/approvals/' + encodeURIComponent(plan.id) + '/execute',
              props.session,
              request,
            )
          : await writeAdmin<Result>('/deployment/remote/execute', props.session, {
              ip: host.ip,
              club: club.data!.name,
              channel: activeChannel,
              request,
            });
        setSelected(result.id);
        if (result.state === 'completed') m.setNotice(result.detail);
        else m.setError(result.detail);
      } finally {
        lan.refresh();
      }
    });
  }
  return (
    <section className="panel settings-form">
      <div className="section-heading">
        <div>
          <h2>Удалённая установка</h2>
          <p>Agent и Service через SSH или WinRM HTTPS.</p>
        </div>
        <span className={lan.data?.enabled ? 'online' : 'muted'} role="status">
          {lan.data?.enabled ? '● Автообнаружение' : 'LAN отключено'}
        </span>
      </div>
      <Feedback error={lan.error || remote.error || club.error || m.error} notice={m.notice} />
      {!secure && <p role="alert">Откройте панель по доверенному сетевому HTTPS. Публичный IP не нужен.</p>}
      <div className="wizard-next">
        <span className="eyebrow">01 / ВЫБОР ПК</span>
        <h3>Выберите компьютер</h3>
        <div className="toolbar">
          <SelectField
            label="ПК для установки"
            value={host?.ip || ''}
            disabled={m.busy || !!lan.error || !lan.data?.enabled}
            onChange={(value) => {
              const candidate = candidates.find((h) => h.ip === value);
              if (candidate) choose(candidate);
              else {
                select('');
                setIp('');
                setTransport('');
              }
            }}
            options={[
              { value: '', label: 'Выберите ПК' },
              ...candidates.map((h) => ({
                value: h.ip,
                label: hostLabel(h),
                ...connection(h, status),
              })),
            ]}
          />
          <small>
            {lan.data?.state === 'ready' ? 'Обнаружение завершено' : lan.data?.state || 'Поиск устройств…'} ·{' '}
            {date(lan.data?.lastCycle)}
          </small>
        </div>
        {!candidates.length && <p>Нет доступных Windows-ПК. Список обновляется автоматически.</p>}
        {lan.data?.enabled && !lan.error && <ConnectionIssues {...props} rows={issues} remote={status} />}
      </div>
      {host && !plan && (
        <div className="settings-card settings-form">
          <span className="eyebrow">02 / ПРОВЕРКА КАНАЛА</span>
          <h3>
            {host.hostname || 'Неизвестный ПК'} · {host.ip}
          </h3>
          {!fresh && (
            <p className="feedback error">
              Для WinRM требуется DNS-имя; для SSH — имя Windows и доверенный ключ ПК. Сервер перепроверяет
              станцию перед установкой.
            </p>
          )}
          <label>
            Канал подключения
            <select
              value={transport}
              disabled={m.busy}
              onChange={(e) => {
                setTransport(e.target.value);
                setPreflight(null);
              }}
            >
              <option value="">Выберите канал</option>
              {['WinRM HTTPS', 'SSH']
                .filter((c) => host.ports.includes(c) && (c === 'SSH' || host.nameSource === 'dns'))
                .map((c) => (
                  <option key={c}>{c}</option>
                ))}
            </select>
          </label>
          {host.stationId && host.reachable && !lan.error ? (
            <div className="remote-connected">
              <strong>Служба F5 уже на связи</strong>
              <small>Подписанный выпуск получит установленный Updater. Регистрация сохранится.</small>
              <NavAction to={'#hardware?pc=' + encodeURIComponent(host.stationId) + '&section=preparation'}>
                Подготовка ПК
              </NavAction>
            </div>
          ) : (
            !host.ports.some((c) => c === 'SSH' || c === 'WinRM HTTPS') && (
              <p>Канал управления не отвечает. Используйте «Первое подключение» через Updater.</p>
            )
          )}
          <button className="secondary" disabled={m.busy || !secure || !fresh} onClick={() => void check()}>
            Проверить канал без установки
          </button>
          {preflight && (
            <p>
              {preflight.deviceType} · WinRM {preflight.winRm} · SSH {preflight.ssh} ·{' '}
              {date(preflight.checkedAt)}
            </p>
          )}
          {!updateId && activeChannel === 'WinRM HTTPS' && (
            <>
              <label>
                Пользователь Windows (пусто — Kerberos)
                <input ref={user} autoComplete="off" disabled={m.busy} />
              </label>
              <label>
                Пароль
                <input ref={password} type="password" autoComplete="new-password" disabled={m.busy} />
              </label>
              {!r?.clubPolicy && (
                <label>
                  Пользователь агента
                  <input value={agentUser} onChange={(e) => setAgentUser(e.target.value)} disabled={m.busy} />
                </label>
              )}
            </>
          )}
          <BlockReason reason={deployReason} />
          <button disabled={m.busy || !valid} onClick={() => void execute()}>
            {action}
          </button>
        </div>
      )}
      {plan && (
        <div className="settings-card settings-form">
          <span className="eyebrow">УСТАНОВКА</span>
          <h3>
            {plan.machine} · {plan.ip}
          </h3>
          <p>
            {plan.club} · {plan.channel} · {plan.state} · до {date(plan.expiresAt)}
          </p>
          <p>{plan.detail}</p>
          {op && (
            <div className="diagnostic-row">
              <strong>
                {op.stage} · {op.status}
              </strong>
              {op.percent != null && <progress value={op.percent} max={100} />}
            </div>
          )}
          {!valid && plan.state === 'approved' && (
            <p className="feedback">
              {!secure
                ? 'Нужен сетевой HTTPS.'
                : !eligible
                  ? 'Выбранный канал или имя больше недоступны; список обновляется автоматически.'
                  : !trusted
                    ? 'Комплект или доверие SSH ещё не готовы.'
                    : 'Сервер автоматически перепроверяет состояние.'}
            </p>
          )}
          <p>
            DNS: {host?.hostname || 'нет свежих данных'} · комплект {r?.version || '—'}
          </p>
          <button
            className="secondary"
            disabled={m.busy || !secure || !host?.reachable || !fresh || !host.hostname}
            onClick={() => void check()}
          >
            Предварительная проверка
          </button>
          {preflight && (
            <p>
              {preflight.deviceType} · WinRM {preflight.winRm} · SSH {preflight.ssh} · WMI {preflight.wmi} ·
              SMB {preflight.smb} · {date(preflight.checkedAt)}
            </p>
          )}
          {plan.state === 'approved' && (
            <>
              {updateId ? (
                <p>Станция зарегистрирована. Подписанный выпуск получит установленный Updater.</p>
              ) : (
                <>
                  <label className="check-label">
                    <input
                      type="checkbox"
                      checked={!!ssh || (policy && !!r?.clubPolicy)}
                      disabled={m.busy || !!ssh || !r?.clubPolicy}
                      onChange={(e) => setPolicy(e.target.checked)}
                    />
                    Использовать общую политику клуба
                  </label>
                  {ssh ? (
                    <p>
                      SSH: пароль не принимается. Необходимы настроенная политика, ключ администратора и
                      подтверждённый ключ станции.
                    </p>
                  ) : (
                    <>
                      <label>
                        Пользователь Windows (пусто для Kerberos)
                        <input ref={user} autoComplete="off" disabled={m.busy} />
                      </label>
                      <label>
                        Пароль
                        <input ref={password} type="password" autoComplete="new-password" disabled={m.busy} />
                      </label>
                      <label>
                        Пользователь агента
                        <input
                          value={agentUser}
                          onChange={(e) => setAgentUser(e.target.value)}
                          disabled={m.busy || (policy && !!r?.clubPolicy)}
                        />
                      </label>
                      <label className="check-label">
                        <input
                          type="checkbox"
                          checked={updater}
                          disabled={m.busy || !r?.updaterFingerprint}
                          onChange={(e) => setUpdater(e.target.checked)}
                        />
                        Настроить доверенный updater
                      </label>
                      {updater && <code className="break-code">{r?.updaterFingerprint}</code>}
                    </>
                  )}
                </>
              )}
              <BlockReason reason={deployReason} />
              <button
                disabled={m.busy || !valid || preflight?.deviceType === 'windows-server'}
                onClick={() => void execute()}
              >
                {action}
              </button>
            </>
          )}
          {plan.state === 'review' && (
            <button
              className="secondary"
              disabled={m.busy}
              onClick={async () => {
                if (await askConfirm('Подтвердить ручную проверку результата ' + plan.machine + '?'))
                  void m.run(async () => {
                    await writeAdmin(
                      '/lan/approvals/' + encodeURIComponent(plan.id) + '/reviewed',
                      props.session,
                    );
                    lan.refresh();
                  });
              }}
            >
              Проверено вручную
            </button>
          )}
          {['completed', 'reviewed'].includes(plan.state) && plan.agentId && (
            <p className="feedback">
              Agent подключается через подготовленную учётную запись Windows. Проверьте его отдельный
              heartbeat после входа пользователя.
            </p>
          )}
        </div>
      )}
    </section>
  );
}
