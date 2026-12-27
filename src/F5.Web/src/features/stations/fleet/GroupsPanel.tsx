import { useResource, type PageProps } from '../../../shared/hooks/useResource';
import { type Station } from '../../../shared/stations/types';
import { useMutation } from '../../../shared/hooks/useMutation';
import { askConfirm } from '../../../shared/ui/ActionDialog';
import { useState, useLayoutEffect, useRef } from 'react';
import { writeAdmin } from '../../../shared/api/api';
import { StationPicker, Feedback, BlockReason } from '../../../shared/ui/AdminUi';
import { DataTable } from '../../../shared/ui/DataTable';
import type { Group, Groups } from '../../../shared/stations/types';
interface Club {
  name: string | null;
  conflict: boolean;
}
interface Props extends PageProps {
  stations: Station[];
  canSelect: (id: string) => boolean;
  onShow: (groupId: string) => void;
  selected: string[];
  onSelect: (ids: string[], command: 'commands' | 'rollout') => void;
  state: ReturnType<typeof useResource<Groups>>;
}
interface Draft {
  group: Group;
  revision: number;
  original: Group[];
}
export function GroupsPanel(props: Props) {
  const { state, stations } = props,
    club = useResource<Club>('/server-club', props),
    m = useMutation(props),
    [draft, setDraft] = useState<Draft | null>(null);
  const editor = useRef<HTMLDialogElement>(null);
  const [query, search] = useState('');
  const rows = state.data?.groups || [],
    name = club.data?.name;
  const open = !!draft;
  useLayoutEffect(() => {
    if (!open) return;
    const dialog = editor.current!;
    dialog.showModal();
    return () => dialog.close();
  }, [open]);
  const filtered = rows.filter((g) =>
    [g.name, g.tariffZone, ...stations.filter((s) => s.club === g.club && g.agentIds.includes(s.id)).map((s) => s.name)].some(
      (v) => v?.toLowerCase().includes(query.trim().toLowerCase()),
    ),
  ).sort((a,b) => a.name.localeCompare(b.name, 'ru', { numeric: true }) || a.id.localeCompare(b.id));
  const allowed = !!name && !club.data?.conflict && !!state.data && !state.error && !club.error;
  function edit(g?: Group) {
    if (!allowed || !state.data || !name) return;
    const occupied = new Set(rows.filter((x) => x.id !== g?.id).flatMap((x) => x.agentIds));
    const group = g || {
      id: Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) => b.toString(16).padStart(2, '0')).join(
        '',
      ),
      name: '',
      club: name,
      agentIds: props.selected.filter(
        (id) => !occupied.has(id) && stations.some((s) => s.id === id && s.club === name),
      ),
      tariffZone: null,
    };
    setDraft({
      group: { ...group, agentIds: [...group.agentIds] },
      revision: state.data.revision,
      original: rows,
    });
  }
  async function save(groups: Group[], revision: number, label: string) {
    if (!allowed || !(await askConfirm(label))) return;
    await m.run(async () => {
      await writeAdmin('/station-groups', props.session, { confirm: true, revision, groups });
      setDraft(null);
      state.refresh();
      m.setNotice('Группы сохранены.');
    });
  }
  const available = draft
    ? stations.filter(
        (s) =>
          s.club === draft.group.club &&
          !draft.original.some((g) => g.id !== draft.group.id && g.agentIds.includes(s.id)),
      )
    : [];
  return (
    <section className="panel station-groups">
      <div className="section-heading">
        <div>
          <h2>Группы ПК</h2>
          <p>Состав групп и тарифы</p>
        </div>
        <div className="toolbar">
          <input
            type="search"
            aria-label="Поиск групп"
            placeholder="Группа, тариф или ПК"
            value={query}
            onChange={(e) => search(e.target.value)}
          />
          <button disabled={m.busy || !allowed || rows.length >= 200} onClick={() => edit()}>
            Создать группу
          </button>
        </div>
      </div>
      <Feedback error={state.error || club.error || m.error} notice={m.notice} />
      <BlockReason
        reason={
          m.busy
            ? 'Выполняется запрос.'
            : state.error || club.error
              ? 'Нет актуальных данных.'
              : club.data?.conflict
                ? 'Конфликт клуба.'
                : !name
                  ? 'Сначала настройте клуб.'
                  : rows.length >= 200
                    ? 'Достигнут лимит 200 групп.'
                    : null
        }
      />
      <DataTable columns={['Группа','Связь','Станции','Действия']} pageKey={query} loading={state.loading && !state.data}
        emptyLabel={rows.length ? 'Группа или ПК не найдены.' : 'Группы пока не созданы.'}>
        {filtered.map((g) => {
          const members = stations
            .filter((s) => s.club === g.club && g.agentIds.includes(s.id))
            .sort((a, b) => a.name.localeCompare(b.name, 'ru', { numeric: true }));
          const availableIds = members.filter((s) => props.canSelect(s.id)).map((s) => s.id);
          const disabled = m.busy || !!state.error;
          const memberChip = (s: Station) => <span key={s.id} data-online={s.online || s.serviceOnline}>{s.name}</span>;
          return (
            <tr key={g.id}>
              <td><div className="group-identity"><strong>{g.name}</strong><small>{g.tariffZone?.toUpperCase() || 'Без тарифа'}</small></div></td>
              <td><div className="group-identity"><strong>{members.filter(s => s.online || s.serviceOnline).length} / {g.agentIds.length}</strong><small>На связи</small></div></td>
              <td><div className="group-seats">{members.slice(0,6).map(memberChip)}</div>
                {members.length > 6 && <details className="group-more"><summary>Ещё {members.length - 6}</summary><div className="group-seats">{members.slice(6).map(memberChip)}</div></details>}
                {!members.length && <small>Нет данных о ПК</small>}
                {members.length < g.agentIds.length && <small>Не в текущей описи · {g.agentIds.length - members.length}</small>}
              </td>
              <td><div className="group-row-actions">
                <button className="secondary" disabled={!allowed || disabled || g.club !== name} onClick={() => edit(g)}>Изменить</button>
                <button disabled={disabled || !availableIds.length} onClick={() => props.onSelect(availableIds, 'commands')}>К командам · {availableIds.length}</button>
                <button className="secondary" disabled={disabled || !members.length} onClick={() => props.onSelect(members.map(s => s.id), 'rollout')}>Назначить политики</button>
                <button className="secondary" disabled={disabled} onClick={() => props.onShow(g.id)}>На станциях</button>
              </div></td>
            </tr>
          );
        })}
      </DataTable>
      {draft && (
        <dialog
          className="group-editor"
          ref={editor}
          aria-labelledby="group-title"
          onCancel={(e) => {
            e.preventDefault();
            if (!m.busy) setDraft(null);
          }}
        >
          <form
            className="settings-card settings-form"
            onSubmit={(e) => {
              e.preventDefault();
              const g = { ...draft.group, name: draft.group.name.trim() };
              if (!allowed) {
                m.setError('Нет актуальных данных клуба и групп.');
                return;
              }
              if (!g.name) {
                m.setError('Введите непустое название группы.');
                return;
              }
              if (!g.agentIds.length || g.agentIds.length > 100) {
                m.setError('Выберите от 1 до 100 ПК.');
                return;
              }
              if (g.agentIds.some((id) => !available.some((s) => s.id === id))) {
                m.setError(
                  'Некоторые ПК уже заняты другой группой или принадлежат другому клубу. Обновите выбор.',
                );
                return;
              }
              void save(
                draft.original.some((x) => x.id === g.id)
                  ? draft.original.map((x) => (x.id === g.id ? g : x))
                  : [...draft.original, g],
                draft.revision,
                'Сохранить группу ' + g.name + '?',
              );
            }}
          >
            <div className="section-heading">
              <h3 id="group-title">Редактор группы</h3>
              {draft.original.some((g) => g.id === draft.group.id) && (
                <button
                  type="button"
                  className="secondary group-remove"
                  disabled={m.busy || !allowed}
                  onClick={() =>
                    void save(
                      draft.original.filter((x) => x.id !== draft.group.id),
                      draft.revision,
                      'Удалить группу ' + draft.group.name + '? Регистрация ПК сохранится.',
                    )
                  }
                >
                  Удалить группу
                </button>
              )}
            </div>
            <label>
              Название
              <input
                value={draft.group.name}
                required
                maxLength={60}
                disabled={m.busy}
                onChange={(e) => setDraft({ ...draft, group: { ...draft.group, name: e.target.value } })}
              />
            </label>
            <label>
              Тариф
              <select
                value={draft.group.tariffZone || ''}
                disabled={m.busy}
                onChange={(e) =>
                  setDraft({ ...draft, group: { ...draft.group, tariffZone: e.target.value || null } })
                }
              >
                <option value="">Не назначен</option>
                {['standard', 'premium', 'vip', 'elite'].map((z) => (
                  <option key={z} value={z}>
                    {z.toUpperCase()}
                  </option>
                ))}
              </select>
            </label>
            <StationPicker
              stations={available}
              selected={draft.group.agentIds}
              disabled={m.busy}
              onChange={(ids) => setDraft({ ...draft, group: { ...draft.group, agentIds: ids } })}
            />
            <div className="toolbar">
              <button disabled={m.busy}>Сохранить</button>
              <button type="button" className="secondary" disabled={m.busy} onClick={() => setDraft(null)}>
                Отмена
              </button>
            </div>
            <Feedback error={m.error} />
          </form>
        </dialog>
      )}
    </section>
  );
}
