import { useResource, type PageProps, useFleet } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { Monitor, ChevronRight } from 'lucide-react';
import { SelectField, choices } from '../../shared/ui/WorkspaceUi';
import { useState } from 'react';
import { writeAdmin } from '../../shared/api/api';
import { Metrics, date, StationSelect } from '../../shared/stations/TelemetryUi';
import { Feedback } from '../../shared/ui/AdminUi';
interface GuestSession {
  id: string;
  stationId: string;
  station: string;
  started: string;
  expires: string;
  stationOnline: boolean;
}
interface Guest {
  id: string;
  nick: string;
  created?: string | null;
  lastLogin?: string | null;
  session?: GuestSession | null;
}
const PAGE = 20;
export function GuestAccountsPanel(props: PageProps) {
  const [pc, setPc] = useState(''),
    fleet = useFleet<Station>(props, 10000);
  const resource = useResource<Guest[]>('/guest-accounts', props, timing.poll.job),
    m = useMutation(props);
  const [search, setSearch] = useState(''),
    [filter, setFilter] = useState('all'),
    [page, setPage] = useState(0);
  const rows = resource.data || [],
    fresh = !!resource.data && !resource.error,
    online = rows.filter((g) => g.session).length;
  const visible = rows.filter(
    (g) =>
      (filter === 'all' || (filter === 'active' ? !!g.session : !g.session)) &&
      (!pc || g.session?.stationId === pc) &&
      g.nick.toLowerCase().includes(search.trim().toLowerCase()),
  );
  const pages = Math.max(1, Math.ceil(visible.length / PAGE)),
    index = Math.min(page, pages - 1);
  async function end(g: Guest) {
    if (
      !fresh ||
      !g.session ||
      !(await askConfirm(
        'Завершить гостевой сеанс ' +
          g.nick +
          ' на ' +
          g.session.station +
          '? Игровой процесс Windows не будет закрыт.',
      ))
    )
      return;
    const sessionId = g.session.id;
    await m.run(async () => {
      await writeAdmin('/guest-accounts/end-session', props.session, {
        profileId: g.id,
        sessionId,
        confirmed: true,
      });
      resource.refresh();
      m.setNotice('Гостевой сеанс завершён.');
    });
  }
  return (
    <div className="settings-stack">
      <section className="fleet-hero">
        <div>
          <h2>Профили гостей</h2>
          <p>Один профиль на весь клуб. Выберите станцию или укажите ник гостя.</p>
        </div>
      </section>
      <Metrics
        items={[
          { label: 'Зарегистрировано', value: fresh ? String(rows.length) : '—' },
          { label: 'Активные сеансы', value: fresh ? String(online) : '—' },
          { label: 'Без сеанса', value: fresh ? String(rows.length - online) : '—' },
        ]}
      />
      <section className="panel">
        <div className="section-heading">
          <div>
            <h3>Гости клуба</h3>
          </div>
        </div>
        <div className="toolbar">
          <StationSelect
            stations={(fleet.data || []).filter((s) => rows.some((g) => g.session?.stationId === s.id))}
            value={pc}
            onChange={(v) => {
              setPc(v);
              setPage(0);
            }}
            disabled={!!fleet.error}
            empty="Все ПК"
            available={(s) => s.online}
          />
          <input
            aria-label="Поиск гостя"
            placeholder="Ник гостя"
            value={search}
            onChange={(e) => {
              setSearch(e.target.value);
              setPage(0);
            }}
          />
          <SelectField
            label="Состояние гостя"
            value={filter}
            onChange={(v) => {
              setFilter(v);
              setPage(0);
            }}
            options={choices([
              ['all', 'Все профили'],
              ['active', 'Активный сеанс'],
              ['offline', 'Без сеанса'],
            ])}
          />
        </div>
        <Feedback error={resource.error || m.error} notice={m.notice} />
        {!fresh && <p role="status">Нет актуальных данных о сеансах.</p>}
        <div className="guest-directory">
          {visible.slice(index * PAGE, (index + 1) * PAGE).map((g) => (
            <article key={g.id} className="guest-directory-row">
              <div className="guest-initial">{g.nick.slice(0, 2).toUpperCase()}</div>
              <div>
                <strong>{g.nick}</strong>
                <small>Создан: {g.created ? date(g.created) : '—'}</small>
                <small>Последний вход: {g.lastLogin ? date(g.lastLogin) : '—'}</small>
              </div>
              <div>
                {g.session ? (
                  <>
                    <a
                      className="guest-seat"
                      data-live={g.session.stationOnline}
                      href={'#stations?pc=' + encodeURIComponent(g.session.stationId)}
                    >
                      <Monitor size={15} />
                      {g.session.station}
                      <ChevronRight size={14} />
                    </a>
                    <small>{g.session.stationOnline ? 'Agent в сети' : 'Agent не на связи'}</small>
                    <small>Вход: {date(g.session.started)}</small>
                  </>
                ) : (
                  <span className="muted">Без активного сеанса</span>
                )}
              </div>
              <div>
                {g.session && (
                  <button
                    className="secondary"
                    disabled={!fresh || m.busy}
                    aria-label={'Завершить сеанс ' + g.nick}
                    onClick={() => void end(g)}
                  >
                    Завершить сеанс
                  </button>
                )}
              </div>
            </article>
          ))}
        </div>
        {fresh && !visible.length && <p>Нет профилей по фильтру.</p>}
        <div className="toolbar">
          <small>
            Найдено: {visible.length} · страница {index + 1} / {pages}
          </small>
          <button className="secondary" disabled={index === 0} onClick={() => setPage(index - 1)}>
            Назад
          </button>
          <button className="secondary" disabled={index + 1 >= pages} onClick={() => setPage(index + 1)}>
            Далее
          </button>
        </div>
        <p>
          Завершение сеанса закрывает гостевые функции F5 при следующей проверке авторизации; Windows и
          запущенные игры не завершаются.
        </p>
      </section>
    </div>
  );
}
