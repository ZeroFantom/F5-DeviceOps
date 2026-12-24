import { useMutation } from '../../shared/hooks/useMutation';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { timing } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { History } from 'lucide-react';
import { writeAdmin } from '../../shared/api/api';
import { Feedback } from '../../shared/ui/AdminUi';
import { date } from '../../shared/stations/TelemetryUi';
interface Observation {
  observedAt: string;
  serviceScanComplete: boolean;
  products: { product: string; running: boolean }[];
  uwfCurrent: boolean | null;
  uwfNext: boolean | null;
}
interface Compatibility {
  id: string;
  name: string;
  serviceOnline: boolean;
  protection: string;
  guestSession: string;
  observation: Observation | null;
  stationState?: string;
  firstMarkerAnomaly?: { kind: string; at: string } | null;
}
const names: Record<string, string> = { langame: 'LANGAME', gizmo: 'Gizmo', ccboot: 'CCBOOT' };
export function ClubCompatibilityPanel(props: PageProps & { pcId: string }) {
  const resource = useResource<Compatibility[]>('/station-compatibility', props, timing.poll.fleet);
  const row = resource.error ? null : resource.data?.find((x) => x.id === props.pcId),
    obs = row?.observation;
  const path = '/station-compatibility/' + encodeURIComponent(props.pcId);
  const settings = useResource<{
    policy: { revision: number; mode: string };
    maintenance: { id: string; until: string } | null;
    sessionState: string;
    releaseEvidence?: {
      state: string;
      expected: string | null;
      agent: string | null;
      service: string | null;
      completedAt: string | null;
    } | null;
  }>(path + '/policy', props, timing.poll.fleet);
  const m = useMutation(props);
  const session = useResource<{
    profile: { profileId: string; nick: string; sessionId: string; started: string; expires: string } | null;
    clubSession: string;
  }>('/guest-accounts/stations/' + encodeURIComponent(props.pcId) + '/session', props, timing.poll.job);
  const profile = session.error ? null : session.data?.profile;
  async function endGuest() {
    const current = profile;
    if (
      !current ||
      !(await askConfirm(
        'Завершить F5-профиль ' +
          current.nick +
          ' на этом ПК? Это не завершает оплаченный сеанс LANGAME/Gizmo и не закрывает игру.',
      ))
    )
      return;
    await m.run(async () => {
      try {
        await writeAdmin('/guest-accounts/end-session', props.session, {
          profileId: current.profileId,
          sessionId: current.sessionId,
          confirmed: true,
        });
        m.setNotice('Гостевой F5-сеанс завершён.');
      } finally {
        session.refresh();
      }
    });
  }

  const release = settings.error ? null : settings.data?.releaseEvidence;
  const marker = row?.stationState || 'unknown';
  const anomaly = marker === 'foreign-marker' || marker === 'changed-marker';
  const markers: Record<string, string> = {
    'not-configured': 'Каталог StationState не подготовлен',
    unavailable: 'Маркер недоступен или каталог не прошёл проверку',
    'foreign-marker': 'Маркер принадлежит другому ПК',
    'baseline-created': 'Сохранён первый маркер',
    'same-marker': 'Маркер совпадает с исходным',
    'changed-marker': 'Маркер изменился. Возможен откат или замена состояния',
    unknown: 'Нет свежих данных',
  };
  const versions: Record<string, string> = {
    'no-completed-target': 'Нет завершённого назначения',
    incomplete: 'Недостаточно свежих данных Agent и Service',
    'reported-match': 'Версии совпадают',
    'version-mismatch': 'Версии расходятся',
  };
  return (
    <section className="settings-card compat-panel">
      <div className="section-heading">
        <div>
          <h3>Состояние станции</h3>
          <p>
            {row?.serviceOnline ? 'Service на связи' : row ? 'Service недоступен' : 'Нет данных Service'}
            {obs && ' · ' + date(obs.observedAt)}
          </p>
        </div>
        <div className="compat-actions">
          <a className="incident-pc" href={'#incidents?pc=' + encodeURIComponent(props.pcId)}>
            <History size={16} />
            Инциденты ПК
          </a>
        </div>
      </div>
      {resource.error ? (
        <p role="alert">{resource.error}</p>
      ) : resource.loading && !row ? (
        <p role="status">Получаем наблюдения…</p>
      ) : null}
      <dl className="compat-summary">
        <div>
          <dt>Клубное ПО</dt>
          <dd>
            {obs?.products.length
              ? obs.products.map((p) => (
                  <span key={p.product}>
                    {names[p.product] || p.product} · {p.running ? 'работает' : 'служба найдена'}
                  </span>
                ))
              : obs?.serviceScanComplete
                ? 'Службы не найдены'
                : 'Нет полного отчёта'}
          </dd>
        </div>
        <div>
          <dt>Профиль F5</dt>
          <dd>
            {session.error
              ? 'Нет данных'
              : profile
                ? profile.nick
                : session.data
                  ? 'Нет активного входа'
                  : 'Проверяем…'}
          </dd>
        </div>
      </dl>
      {session.error && <p role="alert">{session.error}</p>}
      {profile && (
        <div className="compat-profile">
          <div>
            <strong>{profile.nick}</strong>
            <p>
              Вход {date(profile.started)} · токен действует до {date(profile.expires)}
            </p>
            <p>Вход по PIN сохраняет профиль. Завершайте его при смене гостя.</p>
          </div>
          <button className="secondary" disabled={m.busy || session.loading} onClick={() => void endGuest()}>
            Завершить гостевой F5-сеанс
          </button>
        </div>
      )}
      {anomaly && <p role="alert">{markers[marker]}</p>}
      {row?.firstMarkerAnomaly && (
        <p role="alert">
          Первый конфликт ·{' '}
          {row.firstMarkerAnomaly.kind === 'foreign-marker' ? 'чужая станция' : 'изменение маркера'} ·{' '}
          {date(row.firstMarkerAnomaly.at)}. История сохраняется после восстановления маркера.
        </p>
      )}
      {release?.state === 'version-mismatch' && (
        <p role="alert">
          Версии расходятся. Ожидается {release.expected}, Agent {release.agent || '—'}, Service{' '}
          {release.service || '—'}. Проверьте обновление и возможный откат образа.
        </p>
      )}
      {settings.error && <p role="alert">{settings.error}</p>}
      <Feedback error={m.error} notice={m.notice} />
      <details className="compat-details">
        <summary>Состояние образа и версии компонентов</summary>
        <h4>Маркер StationState</h4>
        <p>{markers[marker] || markers.unknown}</p>
        <p>
          Совпадение маркера не доказывает сохранность всего образа. Сверьте результат после контролируемого
          холодного старта.
        </p>
        {release && (
          <>
            <h4>{versions[release.state] || 'Версии неизвестны'}</h4>
            <p>
              Ожидалось {release.expected || '—'} · Agent {release.agent || '—'} · Service{' '}
              {release.service || '—'}
            </p>
            {release.completedAt && <p>Завершение назначения · {date(release.completedAt)}</p>}
          </>
        )}
      </details>
    </section>
  );
}
