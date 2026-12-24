import { useResource, type PageProps, useFleet } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { DataTable } from '../../shared/ui/DataTable';
import { ActionLink } from '../../shared/ui/PanelCard';
import { useState } from 'react';
import { writeAdmin } from '../../shared/api/api';
import { Metrics, date, StationSelect } from '../../shared/stations/TelemetryUi';
import { Feedback } from '../../shared/ui/AdminUi';
interface TicketRow {
  agentId: string;
  name: string;
  assignee?: string | null;
  ticket: { id: string; category: string; status: string; created: string; updated: string };
}
interface Detail extends TicketRow {
  owner: string | null;
  priority: string;
  priorityReason: string;
  evaluatedAt: string;
  history: {
    at: string;
    kind: string;
    status: string | null;
    actor: string | null;
    assignee: string | null;
  }[];
  diagnostics: {
    code: string;
    severity: string;
    evidence: string;
    action: string;
    observedAt: string | null;
  }[];
}
interface Account {
  id: string;
  name: string;
  enabled: boolean;
}
const categories: Record<string, string> = {
  general: 'Помощь администратора',
  audio: 'Звук / микрофон',
  peripheral: 'Периферия',
  game: 'Игра / приложение',
  network: 'Сеть',
};
const states: Record<string, string> = { new: 'Новое', accepted: 'Принято', closed: 'Закрыто' };
const priority = (x: TicketRow) =>
  x.ticket.status === 'closed'
    ? 0
    : Date.now() - Date.parse(x.ticket.created) >= 900000
      ? 3
      : Date.now() - Date.parse(x.ticket.created) >= 300000
        ? 2
        : 1;
const priorities: Record<string, string> = {
  normal: 'Обычное',
  attention: 'Ожидает от 5 мин',
  high: 'Ожидает от 15 мин',
  closed: 'Закрыто',
};
export function TicketsPanel(props: PageProps) {
  const [pc, setPc] = useState(''),
    fleet = useFleet<Station>(props, 10000);
  const all = useResource<TicketRow[]>('/guest-tickets', props, timing.poll.job),
    [filter, setFilter] = useState(''),
    [query, setQuery] = useState(''),
    [selected, setSelected] = useState(''),
    [assignee, setAssignee] = useState(''),
    m = useMutation(props);
  const detail = useResource<Detail>(
      selected ? '/guest-tickets/' + encodeURIComponent(selected) + '/detail' : null,
      props,
      timing.poll.fleet,
    ),
    accounts = useResource<Account[]>(selected ? '/accounts' : null, props, timing.poll.background),
    d = detail.data;
  const rows = all.data || [],
    visible = rows
      .filter(
        (x) =>
          (!filter || x.ticket.status === filter) &&
          (!pc || x.agentId === pc) &&
          [x.assignee || '', categories[x.ticket.category] || ''].some((v) =>
            v.toLowerCase().includes(query.toLowerCase()),
          ),
      )
      .sort(
        (a, b) => priority(b) - priority(a) || Date.parse(a.ticket.created) - Date.parse(b.ticket.created),
      );
  async function change(row: TicketRow, next: 'accepted' | 'closed') {
    if (
      !(await askConfirm((next === 'accepted' ? 'Принять' : 'Закрыть') + ' обращение ПК ' + row.name + '?'))
    )
      return;
    void m.run(async () => {
      await writeAdmin('/guest-tickets/' + encodeURIComponent(row.ticket.id) + '/status', props.session, {
        expected: row.ticket.status,
        status: next,
        confirmed: true,
      });
      all.refresh();
      detail.refresh();
      m.setNotice('Статус изменён.');
    });
  }
  async function assign() {
    if (
      !d ||
      d.ticket.status !== 'accepted' ||
      !(await askConfirm('Изменить ответственного за обращение ' + d.name + '?'))
    )
      return;
    void m.run(async () => {
      await writeAdmin('/guest-tickets/' + encodeURIComponent(d.ticket.id) + '/assignment', props.session, {
        confirmed: true,
        expectedOwner: d.owner,
        accountId: assignee || null,
      });
      all.refresh();
      detail.refresh();
      setAssignee('');
      m.setNotice('Назначение сохранено.');
    });
  }
  return (
    <div className="settings-stack">
      <Metrics
        items={[
          ...Object.entries(states).map(([k, label]) => ({
            label,
            value: all.data ? String(rows.filter((x) => x.ticket.status === k).length) : '—',
          })),
          {
            label: 'Открыты от 15 мин',
            value: all.data ? String(rows.filter((x) => priority(x) === 3).length) : '—',
          },
        ]}
      />
      <section className="panel">
        <div className="section-heading">
          <div>
            <h2>Центр технической поддержки</h2>
            <p>
              Обращения гостей · обновление каждые 5 секунд · до 500 записей. Приоритет определяется
              длительностью ожидания, не тяжестью поломки.
            </p>
          </div>
        </div>
        <div className="toolbar">
          <StationSelect
            stations={(fleet.data || []).filter((s) => rows.some((x) => x.agentId === s.id))}
            empty="Все ПК"
            value={pc}
            onChange={(v) => {
              setPc(v);
              setSelected('');
            }}
            disabled={!!fleet.error}
          />
          <input
            aria-label="Поиск обращений"
            placeholder="Категория или сотрудник"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
          />
          <select aria-label="Статус" value={filter} onChange={(e) => setFilter(e.target.value)}>
            <option value="">Все статусы</option>
            {Object.entries(states).map(([k, v]) => (
              <option key={k} value={k}>
                {v}
              </option>
            ))}
          </select>
        </div>
        <Feedback error={all.error || m.error} notice={m.notice} />
        {all.loading ? (
          <p role="status">Загрузка…</p>
        ) : (
          <>
            <DataTable
              columns={[
                'ПК',
                'Категория',
                'Приоритет ожидания',
                'Статус',
                'Создано / обновлено',
                'Ответственный',
                'Действия',
              ]}
            >
              {visible.map((x) => (
                <tr key={x.ticket.id}>
                  <td>
                    <button
                      className="secondary"
                      onClick={() => {
                        setSelected(x.ticket.id);
                        setAssignee('');
                      }}
                    >
                      {x.name}
                    </button>
                  </td>
                  <td>{categories[x.ticket.category] || 'Помощь'}</td>
                  <td>{priorities[['closed', 'normal', 'attention', 'high'][priority(x)]]}</td>
                  <td>{states[x.ticket.status] || x.ticket.status}</td>
                  <td>
                    {date(x.ticket.created)}
                    <small className="cell-detail">{date(x.ticket.updated)}</small>
                  </td>
                  <td>{x.assignee || '—'}</td>
                  <td>
                    <div className="toolbar">
                      {x.ticket.status === 'new' && (
                        <button disabled={m.busy} onClick={() => change(x, 'accepted')}>
                          Принять
                        </button>
                      )}
                      {['new', 'accepted'].includes(x.ticket.status) && (
                        <button className="secondary" disabled={m.busy} onClick={() => change(x, 'closed')}>
                          Закрыть
                        </button>
                      )}
                    </div>
                  </td>
                </tr>
              ))}
            </DataTable>
            {!visible.length && <p>Нет обращений по фильтру.</p>}
          </>
        )}
      </section>
      {selected && (
        <section className="panel">
          <div className="section-heading">
            <h3>Карточка обращения</h3>
            <button className="secondary" onClick={() => setSelected('')}>
              Скрыть
            </button>
          </div>
          <Feedback error={detail.error || accounts.error} />
          {detail.loading && <p>Загрузка…</p>}
          {d && (
            <>
              <h4>
                {d.name} · {categories[d.ticket.category] || 'Помощь'}
              </h4>
              <p>
                {states[d.ticket.status]} · {priorities[d.priority]} · {d.priorityReason}
              </p>
              <p>Ответственный: {d.assignee || 'Не назначен'}</p>
              <ActionLink href={'#hardware?pc=' + encodeURIComponent(d.agentId)}>
                Паспорт и мониторинг ПК
              </ActionLink>
              {d.ticket.status === 'accepted' && (
                <div className="toolbar">
                  <label>
                    Новый ответственный
                    <select value={assignee} onChange={(e) => setAssignee(e.target.value)}>
                      <option value="">Снять назначение</option>
                      {(accounts.data || [])
                        .filter((a) => a.enabled)
                        .map((a) => (
                          <option key={a.id} value={a.id}>
                            {a.name}
                          </option>
                        ))}
                    </select>
                  </label>
                  <button disabled={m.busy || !accounts.data} onClick={assign}>
                    Подтвердить назначение
                  </button>
                </div>
              )}
              <h4>Текущая диагностика станции</h4>
              <p>
                Оценка {date(d.evaluatedAt)}. Это текущая телеметрия, не снимок на момент обращения и не
                установленная причина жалобы.
              </p>
              {d.diagnostics.map((x, i) => (
                <div className="diagnostic-row" key={x.code + ':' + i}>
                  <strong>
                    {x.severity} · {x.evidence}
                  </strong>
                  <p>{x.action}</p>
                  <small>{date(x.observedAt)}</small>
                </div>
              ))}
              {d.diagnostics.length === 0 && <p>Нет выявленных признаков по доступным данным.</p>}
              <h4>История обработки</h4>
              <p>
                До 100 событий, записанных после установки этой версии. Старые переходы не реконструируются.
              </p>
              {d.history.map((x, i) => (
                <div className="diagnostic-row" key={i}>
                  <strong>
                    {(
                      {
                        created: 'Создано',
                        status: 'Изменён статус',
                        assigned: 'Изменён ответственный',
                      } as Record<string, string>
                    )[x.kind] || x.kind}{' '}
                    · {date(x.at)}
                  </strong>
                  <p>
                    {x.status ? states[x.status] || x.status : '—'} · {x.actor || '—'}
                    {x.kind === 'assigned' ? ' → ' + (x.assignee || 'Не назначен') : ''}
                  </p>
                </div>
              ))}
            </>
          )}
        </section>
      )}
    </div>
  );
}
