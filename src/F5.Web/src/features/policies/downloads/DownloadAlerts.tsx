import { useResource, type PageProps } from '../../../shared/hooks/useResource';
import { useMutation } from '../../../shared/hooks/useMutation';
import { timing } from '../../../config/runtime';
import { askConfirm } from '../../../shared/ui/ActionDialog';
import { createContext, useContext, useMemo, type ReactNode } from 'react';
import { ShieldAlert } from 'lucide-react';
import { date } from '../../../shared/stations/TelemetryUi';
import { Feedback } from '../../../shared/ui/AdminUi';
import { writeAdmin } from '../../../shared/api/api';
import './downloadAlerts.css';

type Alert = {
  id: string;
  name: string;
  game: string;
  reason: string;
  extension: string;
  at: string;
  browserRename: boolean;
  evidence: number;
  count: number;
};
const Alerts = createContext<{ byPc: Map<string, Alert[]>; refresh: () => void; error: string }>({
  byPc: new Map(),
  refresh: () => {},
  error: '',
});

export function DownloadAlertsProvider({ children, ...props }: PageProps & { children: ReactNode }) {
  const { data, refresh, error } = useResource<Alert[]>('/download-alerts', props, timing.poll.fleet);
  const byPc = useMemo(() => {
    const map = new Map<string, Alert[]>();
    for (const a of data || []) {
      const list = map.get(a.id) || [];
      list.push(a);
      map.set(a.id, list);
    }
    return map;
  }, [data]);
  return <Alerts.Provider value={{ byPc, refresh, error }}>{children}</Alerts.Provider>;
}

export function DownloadNotice() {
  const { byPc, error } = useContext(Alerts);
  if (!byPc.size && !error) return null;
  return (
    <aside className="download-notice" role="alert">
      <ShieldAlert size={18} aria-hidden="true" />
      {error && <span>Не удалось обновить предупреждения о загрузках</span>}
      {byPc.size > 0 && (
        <>
          <strong>Подозрение на чит · ПК {byPc.size}</strong>
          <div className="download-stations">
            {Array.from(byPc, ([id, [a]]) => (
              <button
                className="secondary"
                key={id}
                onClick={() => {
                  location.hash = 'stations?pc=' + encodeURIComponent(id);
                }}
              >
                {a.name} · {a.game} · {a.reason}
              </button>
            ))}
          </div>
        </>
      )}
    </aside>
  );
}

export function DownloadBadge({ id }: { id: string }) {
  const { byPc } = useContext(Alerts);
  return byPc.has(id) ? <span className="download-badge">Подозрение на чит</span> : null;
}

export function DownloadReview({ id, ...props }: PageProps & { id: string }) {
  const { byPc, refresh } = useContext(Alerts),
    m = useMutation(props);
  const matches = byPc.get(id);
  if (!matches) return null;
  async function dismiss(a: Alert) {
    if (!(await askConfirm('Снять отметку «' + a.reason + '» на ' + a.name + ' после проверки?'))) return;
    void m.run(async () => {
      try {
        await writeAdmin('/agents/' + encodeURIComponent(id) + '/download-alerts/dismiss', props.session, {
          evidence: a.evidence,
        });
      } finally {
        refresh();
      }
    });
  }
  return (
    <section className="download-review" aria-label="Проверка загрузок">
      <h3>Подозрение на чит</h3>
      <p>Совпало имя файла в «Загрузках». Содержимое и запуск не проверялись.</p>
      {matches.map((a) => (
        <div key={a.evidence} className="download-match">
          <div>
            <strong>
              {a.game} · {a.reason} · {a.extension}
            </strong>
            <small>
              {a.browserRename ? 'Вероятная загрузка из браузера' : 'Файл в папке загрузок'} · {date(a.at)} ·
              Совпадений {a.count}
            </small>
          </div>
          <button className="secondary" disabled={m.busy} onClick={() => dismiss(a)}>
            Снять отметку
          </button>
        </div>
      ))}
      <Feedback error={m.error} />
    </section>
  );
}
