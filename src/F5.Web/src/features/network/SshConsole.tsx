import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { timing } from '../../config/runtime';
import { useEffect, useRef, useState } from 'react';
import { Copy, Terminal } from 'lucide-react';
import { ApiError, readAdmin } from '../../shared/api/api';
import { date } from '../../shared/stations/TelemetryUi';
import './ssh-console.css';

interface SshMaintenance {
  at: string;
  decision: string;
  attempts: string[];
  service: string;
}
export function MaintenanceState({ evidence, unavailable }: { evidence: SshEvidence; unavailable?: string }) {
  const [now, tick] = useState(Date.now);
  useEffect(() => {
    const timer = window.setInterval(() => tick(Date.now()), 1000);
    return () => window.clearInterval(timer);
  }, []);
  const check = evidence.maintenance;
  if (!check) return null;
  const conflict = evidence.state === 'conflict' || !!evidence.conflict || !!evidence.conflictObservation;
  const labels: Record<string, string> = {
    observed: 'На момент отчёта служба работала, ключ станции совпадал. Вход проверяется отдельно.',
    unmanaged: 'Служба работает. Подтвердить управление через F5 не удалось.',
    review: 'Нужно сверить привязку станции. Автоматическая замена ключа запрещена.',
    busy: 'Проверка отложена до освобождения ПК.',
    cooldown: 'Повторная проверка по расписанию. F5 не получил подтверждения восстановления.',
    provision: 'Выдана команда установки OpenSSH. Ожидаем подтверждение от станции.',
    resume: 'Выдана команда запуска службы SSH. Ожидаем подтверждение от станции.',
    unknown: 'Состояние службы определить не удалось.',
  };
  const decision = conflict ? 'review' : check.decision;
  const at = Date.parse(check.at);
  const stale = !Number.isFinite(at) || now - at > 25 * 60000 || at > now + 120000;
  const station = Date.parse(evidence.at || '');
  const login = Date.parse(evidence.lastProbe || '');
  // Old maintenance receipts remain historical when both distinct, newer proofs are current.
  const historical = Number.isFinite(at) && !unavailable && !conflict &&
    evidence.state === 'candidate' && !evidence.evidenceIssue && evidence.probeState === 'verified' &&
    station > at && login > at && station <= now + 120000 && login <= now &&
    now - station < 600000 && now - login < 600000;
  if (historical) return null;
  return (
    <div
      className="ssh-maintenance"
      data-tone={
        conflict
          ? 'warn'
          : stale
          ? 'muted'
          : decision === 'observed'
            ? 'ok'
            : ['busy', 'provision', 'resume'].includes(decision)
              ? 'waiting'
              : 'warn'
      }
    >
      <div>
        <strong>Плановая проверка службы SSH</strong>
        <small>{date(check.at)}</small>
      </div>
      <span>
        {conflict
          ? labels.review
          : stale
          ? 'Отчёт устарел. Следующая проверка пройдёт при доступном рабочем столе.'
          : labels[decision] || labels.unknown}
      </span>
      {!!check.attempts.length && (
        <small>Команд за 24 ч на момент проверки · {check.attempts.length} из 3</small>
      )}
    </div>
  );
}

export interface SshEvidence {
  maintenance?: SshMaintenance | null;
  state: string;
  ip?: string | null;
  machine?: string | null;
  at?: string | null;
  probeState?: string | null;
  lastProbe?: string | null;
  lastEvidenceAt?: string | null;
  autoRefreshEnabled?: boolean;
  nextAutoProbeAt?: string | null;
  probeOrigin?: string | null;
  fingerprint?: string | null;
  conflictObservation?: { ip: string; machine: string; fingerprint: string; at: string } | null;
  conflict?: { reason: string; otherMachine?: string | null; blocked: boolean } | null;
  evidenceIssue?: string | null;
  console?: { adminUser: string; ip: string; machine: string; expiresAt: string } | null;
}
interface Props extends PageProps {
  stationId: string;
  machine?: string | null;
  ip?: string;
  unavailable?: string;
}

export function sshConflict(r: SshEvidence) {
  const current = r.conflictObservation;
  const other = r.conflict?.otherMachine || 'другой ПК';
  switch (r.conflict?.reason) {
    case 'duplicate-key':
      return (
        'Один ключ хоста у двух станций. Вторая станция · ' +
        other +
        '. Проверьте уникальность ключей Windows.'
      );
    case 'duplicate-ip':
      return 'IP ' + (current?.ip || r.ip) + ' также указан у ' + other + '. Проверьте адреса обеих станций.';
    case 'ip':
      return 'Изменился IP · ' + r.ip + ' → ' + current?.ip + '. Ключ ПК совпадает.';
    case 'machine':
      return 'Изменилось имя ПК · ' + r.machine + ' → ' + current?.machine + '.';
    case 'host-key':
      return (
        'Изменился ключ хоста ' + (current?.machine || r.machine || '') + '. Сверьте новый отпечаток на ПК.'
      );
    case 'server-key':
      return 'Сменился ключ сервера управления. Проверьте политику SSH.';
    case 'admin':
      return 'Изменилась учётная запись SSH. Проверьте политику клуба.';
    default:
      return 'Нужен свежий отчёт о ключе и адресе станции.';
  }
}
export function sshEvidenceIssue(r: SshEvidence) {
  const issues: Record<string, string> = {
    'host-unavailable': 'Станция не подтвердила ключ хоста. Проверьте службу sshd.',
    'policy-unavailable': 'Настройки SSH клуба недоступны.',
    'address-unavailable': 'Не удалось проверить локальный IP станции.',
    'server-key': 'Ключ сервера на ПК отличается от ключа в политике клуба.',
    admin: 'Учётная запись SSH на ПК отличается от указанной в политике клуба.',
  };
  return issues[r.evidenceIssue || ''] || 'Нужный ключ и вход пока не подтверждены.';
}
export function sshRefresh(data: SshEvidence, now: number) {
  if (
    data.state !== 'candidate' ||
    data.evidenceIssue ||
    data.conflict ||
    data.conflictObservation ||
    data.probeState === 'checking' ||
    data.probeState === 'unconfirmed'
  )
    return null;
  const stale = (value?: string | null) => {
    const at = Date.parse(value || '');
    return !Number.isFinite(at) || now - at >= 600000 || at - now > 120000;
  };
  if (stale(data.at)) return 'station';
  return data.probeState === 'verified' && (stale(data.lastProbe)||Date.parse(data.lastProbe||'')>now) ? 'login' : null;
}
function privateIp(ip: string) {
  if (!/^(?:\d{1,3}\.){3}\d{1,3}$/.test(ip)) return false;
  const bytes = ip.split('.').map(Number),
    [a, b] = bytes;
  return (
    bytes.join('.') === ip &&
    bytes.every((v) => v <= 255) &&
    (a === 10 || (a === 172 && b >= 16 && b <= 31) || (a === 192 && b === 168))
  );
}
function command(r: SshEvidence | null, props: Props, now: number) {
  const c = r?.console;
  if (
    !c ||
    !r ||
    props.unavailable ||
    r.state !== 'candidate' ||
    r.probeState !== 'verified' ||
    r.conflictObservation ||
    r.conflict ||
    r.evidenceIssue ||
    typeof c.adminUser !== 'string' ||
    !/^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,19}$/.test(c.adminUser) ||
    typeof c.ip !== 'string' ||
    !privateIp(c.ip) ||
    r.ip !== c.ip ||
    (props.ip && c.ip !== props.ip) ||
    typeof c.machine !== 'string' ||
    !c.machine ||
    c.machine !== r.machine ||
    (props.machine && props.machine.toUpperCase() !== c.machine.toUpperCase()) ||
    !/^SHA256:[A-Za-z0-9+/]{43}$/.test(r.fingerprint || '')
  )
    return null;
  const at = Date.parse(r.at || ''),
    probe = Date.parse(r.lastProbe || ''),
    expiry = Date.parse(c.expiresAt);
  if (!(at <= now + 120000 && probe <= now && now < Math.min(expiry, at + 600000, probe + 600000)))
    return null;
  return 'ssh -o StrictHostKeyChecking=yes -o PasswordAuthentication=no ' + c.adminUser + '@' + c.ip;
}
const path = (id: string) => '/agents/' + encodeURIComponent(id) + '/ssh-candidate';
export function StationConsole(props: Props) {
  const result = useResource<SshEvidence>(path(props.stationId), props, timing.poll.fleet);
  return (
    <>
      {!result.error && result.data?.maintenance && (
        <MaintenanceState evidence={result.data} unavailable={props.unavailable} />
      )}
      <SshConsole
        {...props}
        data={result.data}
        unavailable={props.unavailable || (result.error ? 'Нет свежих данных SSH' : '')}
      />
    </>
  );
}

export function SshConsole({ data, ...props }: Props & { data: SshEvidence | null }) {
  const field = useRef<HTMLInputElement>(null);
  const [now, tick] = useState(Date.now),
    [feedback, setFeedback] = useState(''),
    [busy, setBusy] = useState(false);
  const [revoked, revoke] = useState(false);
  useEffect(() => {
    setFeedback('');
    revoke(false);
    tick(Date.now());
  }, [data]);
  useEffect(() => {
    if (!data) return;
    const timer = window.setInterval(() => tick(Date.now()), 1000);
    return () => window.clearInterval(timer);
  }, [data]);
  const line = revoked ? null : command(data, props, now);
  const refresh = data && sshRefresh(data, now);
  const observed=Date.parse(data?.at||'');
  const stationFresh=!!data&&data.state==='candidate'&&!data.evidenceIssue&&!data.conflict&&!data.conflictObservation&&!props.unavailable&&
    Number.isFinite(observed)&&observed<=now+120000&&now-observed<600000;
  const reason =
    props.unavailable ||
    (revoked
      ? 'Сведения изменились. Дождитесь обновления.'
      : !data
        ? 'Получаем сведения…'
        : data.state === 'conflict'
          ? sshConflict(data)
          : data.state === 'not-observed'
            ? 'Нет привязки ключа станции'
            : refresh === 'station'
              ? 'Сведения о станции устарели. Дождитесь свежего отчёта либо выполните ручную проверку в разделе «Подготовка».'
              : refresh === 'login'
                ? data.autoRefreshEnabled&&data.nextAutoProbeAt
                  ? 'Проверка входа устарела. Ожидается автоматическая проверка, если станция и политика доступны. Можно проверить вручную в «Подготовке».'
                  : 'Проверка входа устарела. В разделе «Подготовка» нажмите «Проверить SSH-подключение».'
                : data.probeState === 'unconfirmed'
                  ? sshEvidenceIssue(data)
                  : data.probeState === 'checking'
                    ? Date.now()-Date.parse(data.lastProbe||'')>=30000
                      ? 'Предыдущая проверка не завершена. В «Подготовке» можно проверить вход вручную.'
                      : 'Идёт проверка входа'
                    : data.probeState !== 'verified'
                      ? 'Вход не подтверждён'
                      : 'Нужны действующая политика SSH и свежая проверка станции');
  async function copy() {
    const target = field.current;
    if (!line || busy || !target) return;
    setBusy(true);
    setFeedback('');
    try {
      // A previous verified report is not enough if the station changed while the page was open.
      const latest = await readAdmin<SshEvidence>(path(props.stationId), props.session);
      if (target !== field.current) return;
      if (
        command(latest, props, Date.now()) !== line ||
        latest.fingerprint !== data?.fingerprint ||
        latest.machine !== data?.machine
      ) {
        revoke(true);
        return;
      }
      try {
        await navigator.clipboard.writeText(line);
        setFeedback('Команда скопирована');
      } catch {
        target.focus();
        target.select();
        setFeedback('Строка выделена. Нажмите Ctrl+C.');
      }
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) props.onExpire();
      else setFeedback('Не удалось перепроверить привязку. Повторите позже.');
    } finally {
      setBusy(false);
    }
  }
  return (
    <section aria-label="Консоль SSH" className="station-ssh" data-state={line ? 'verified' : data?.state}>
      <div className="station-ssh-line">
        <strong>
          <Terminal size={16} aria-hidden="true" />
          SSH
        </strong>
        {line ? (
          <>
            <input
              aria-label="Команда SSH"
              readOnly
              ref={field}
              value={line}
              onFocus={(e) => e.currentTarget.select()}
            />
            <button
              type="button"
              className="secondary"
              disabled={busy}
              onClick={() => void copy()}
              aria-label="Копировать команду SSH"
            >
              <Copy size={14} aria-hidden="true" />
              {busy ? 'Проверяем…' : 'Копировать'}
            </button>
          </>
        ) : (
          <small>{reason}</small>
        )}
      </div>
      {data&&data.state!=='not-observed'&&<div className="ssh-evidence-times">
        <small>Отчёт станции · {date(data.lastEvidenceAt??data.at)} · {stationFresh?'служба и ключ подтверждены отчётом':'текущая связь не подтверждена'}</small>
        <small>Проверка входа · {date(data.lastProbe)}{data.probeOrigin==='refresh'?' · автоматически':data.probeOrigin==='manual'?' · вручную':data.probeOrigin==='initial'?' · при установке':''}</small>
        <small>{data.autoRefreshEnabled?(data.nextAutoProbeAt?`Автопроверка входа не раньше ${date(data.nextAutoProbeAt)}`:data.probeState==='checking'?'Вход проверяется':'Автопроверка разрешена; нужен явный успешный вход'):'Автообновление входа выключено или недоступно'}</small>
      </div>}
      {!line &&
        !props.unavailable &&
        data &&
        (data.state === 'conflict' || data.probeState === 'unconfirmed') && (
          <small>
            Оборудование → Подготовка →{' '}
            {data.conflict?.blocked || !data.conflictObservation
              ? 'Перепроверить конфигурацию'
              : 'Вход по SSH'}
          </small>
        )}
      {line && (
        <details>
          <summary>Сервер подтвердил ключ и вход · {date(data?.lastProbe)}</summary>
          <code>{data?.fingerprint}</code>
          <small>
            Выполните на административном ПК с настроенным ключом и проверенной записью known_hosts. Если
            клиент не знает ключ хоста, сверьте отпечаток.
          </small>
        </details>
      )}
      {line && feedback && <small role="status">{feedback}</small>}
    </section>
  );
}
