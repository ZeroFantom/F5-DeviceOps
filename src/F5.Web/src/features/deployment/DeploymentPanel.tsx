import { useResource, type PageProps, useFleet } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { ActionLink } from '../../shared/ui/PanelCard';
import { BootstrapPanel } from './BootstrapPanel';
import { RemoteDeploymentPanel } from './RemoteDeploymentPanel';
import { useState } from 'react';
import { writeAdmin } from '../../shared/api/api';
import { StationSelect, date } from '../../shared/stations/TelemetryUi';
import { Feedback } from '../../shared/ui/AdminUi';
interface Club {
  name: string | null;
  conflict: boolean;
  existingClubs?: string[];
}
interface Remote {
  ready: boolean;
  networkOrigin?: string | null;
  tlsPin?: string | null;
  version: string;
  sshReady: boolean;
  updaterFingerprint?: string | null;
  updaterKeyError?: string | null;
  clubPolicy?: { club: string; agentUser: string; sshAdmin: string } | null;
}
interface Acceptance {
  id: string;
  name: string;
  club: string;
  expectedVersion: string;
  checkedAt: string;
  state: string;
  checks: { key: string; state: string; detail: string }[];
}
export function DeploymentPanel(props: PageProps) {
  const club = useResource<Club>('/server-club', props, timing.poll.job),
    remote = useResource<Remote>('/deployment/remote', props, timing.poll.job),
    m = useMutation(props);
  const [name, setName] = useState('');
  return (
    <div className="settings-stack">
      <section className="panel">
        <div className="section-heading">
          <div>
            <h2>Подготовка сервера</h2>
            <p>Клуб: {club.data?.name || 'не выбран'}</p>
          </div>
        </div>
        <Feedback error={club.error || remote.error || m.error} notice={m.notice} />
        {club.data?.conflict && (
          <p role="alert">Конфликт настроек клуба. Проверьте зарегистрированные станции и название клуба.</p>
        )}
        {club.data && !club.data.name && !club.data.conflict && (
          <form
            className="settings-form"
            onSubmit={async (e) => {
              e.preventDefault();
              if (!name.trim() || !(await askConfirm('Закрепить сервер за клубом ' + name.trim() + '?')))
                return;
              void m.run(async () => {
                await writeAdmin('/server-club', props.session, { name: name.trim(), confirm: true });
                club.refresh();
              });
            }}
          >
            <label>
              Название клуба
              <input
                required
                maxLength={80}
                value={name}
                onChange={(e) => setName(e.target.value)}
                disabled={m.busy}
              />
            </label>
            <button disabled={m.busy}>Подтвердить клуб</button>
          </form>
        )}
        <details className="server-kit">
          <summary>
            Комплект v{remote.data?.version || '—'} · {remote.data?.ready ? 'Готов' : 'Требуется настройка'} ·{' '}
            {remote.data?.sshReady ? 'SSH готов' : 'SSH не готов'}
          </summary>
          <div className="settings-columns">
            <article className="settings-card">
              <h3>Серверный комплект</h3>
              <span className={remote.data?.ready ? 'online' : 'muted'}>
                {remote.data?.ready ? 'Готов' : 'Не готов'}
              </span>
              <p>Версия: {remote.data?.version || '—'}</p>
              <p>WinRM HTTPS · {remote.data?.sshReady ? 'SSH готов' : 'SSH не готов'}</p>
            </article>
            <article className="settings-card">
              <h3>Доверие обновлений</h3>
              <code className="break-code">{remote.data?.updaterFingerprint || 'Ключ не настроен'}</code>
              {remote.data?.updaterKeyError && <p role="alert">{remote.data.updaterKeyError}</p>}
              <p>
                SSH-политика:{' '}
                {remote.data?.clubPolicy?.club || 'автоматическая регистрация доступна независимо'}
              </p>
            </article>
          </div>
        </details>
      </section>
      <BootstrapPanel {...props} club={club.data?.name && !club.data.conflict ? club.data.name : ''} />
    </div>
  );
}
export const RemoteInstall = RemoteDeploymentPanel;
export function Acceptance(props: PageProps) {
  const fleet = useFleet<Station>(props, 10000),
    [id, setId] = useState('');
  const selected = fleet.data?.find((s) => s.id === id && (s.online || s.serviceOnline));
  const acceptance = useResource<Acceptance>(
    selected && !fleet.error ? '/deployment/acceptance/' + encodeURIComponent(selected.id) : null,
    props,
  );
  return (
    <section className="panel">
      <h3>Приёмка установки</h3>
      <div className="toolbar">
        <StationSelect stations={fleet.data || []} value={id} onChange={setId} />
        <button className="secondary" disabled={!selected || !!fleet.error} onClick={acceptance.refresh}>
          Проверить
        </button>
      </div>
      <Feedback error={fleet.error || acceptance.error} />
      {acceptance.data && (
        <>
          <p>
            {acceptance.data.name} · ожидается v{acceptance.data.expectedVersion} · {acceptance.data.state} ·{' '}
            {date(acceptance.data.checkedAt)}
          </p>
          {acceptance.data.checks.map((c, i) => (
            <div key={i} className="diagnostic-row">
              <strong>
                {c.key} · {c.state}
              </strong>
              <p>{c.detail}</p>
            </div>
          ))}
        </>
      )}
      <ActionLink href="#network">Обнаружение LAN</ActionLink>
    </section>
  );
}
