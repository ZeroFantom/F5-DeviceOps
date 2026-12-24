import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { useMutation } from '../../shared/hooks/useMutation';
import { useEffect, useRef, useState } from 'react';
import {
  Cctv,
  Monitor,
  Network,
  Pencil,
  Plug,
  Printer,
  Router,
  Search,
  Server,
  type LucideIcon,
} from 'lucide-react';
import { DataTable } from '../../shared/ui/DataTable';
import { ActionLink } from '../../shared/ui/PanelCard';
import { SelectField } from '../../shared/ui/WorkspaceUi';
import { date } from '../../shared/stations/TelemetryUi';
import { Feedback } from '../../shared/ui/AdminUi';
import { writeAdmin } from '../../shared/api/api';
import './lan.css';

interface Host {
  ip: string;
  hostname: string | null;
  stationName?: string | null;
  label?: string | null;
  reachable: boolean;
  ports: string[];
  deviceType: string;
  deviceModel?: string | null;
  nameSource: string;
  typeSource?: string | null;
  lastSeen?: string | null;
}
interface Lan {
  enabled: boolean;
  state: string;
  networks: string[];
  lastCycle: string | null;
  hosts: Host[];
}

const pc = (h: Host) => h.deviceType === 'windows-candidate' || h.deviceType === 'windows-workstation';
const deviceTypes = new Map<string, [string, LucideIcon]>([
  ['windows-candidate', ['Возможный ПК Windows', Monitor]],
  ['windows-workstation', ['ПК Windows', Monitor]],
  ['windows-server', ['Сервер Windows', Server]],
  ['infrastructure', ['Инфраструктура', Server]],
  ['cabinet-relay-candidate', ['Возможное реле', Plug]],
  ['printer', ['Принтер', Printer]],
  ['printer-candidate', ['Возможный принтер', Printer]],
  ['switch', ['Коммутатор', Network]],
  ['network-device', ['Сетевое оборудование', Router]],
  ['video-device', ['Видеонаблюдение', Cctv]],
]);
const typeSources = new Map([
  ['http-fingerprint', 'Веб-интерфейс'],
  ['print-ports', 'Службы печати'],
  ['neighbor', 'Сетевое окружение'],
]);

function reported(value?: string | null) {
  const s = value?.trim() || '';
  return /^(unknown|none|null|—|-)$/i.test(s) ? '' : s;
}

function identity(h: Host) {
  const [category, Icon] = deviceTypes.get(h.deviceType) ?? ['Не определён', Network];
  const inferred = h.typeSource === 'neighbor' && ['video-device', 'network-device'].includes(h.deviceType);
  const type = inferred ? category + ' · вероятно' : category;
  const label = h.label?.trim(),
    station = reported(h.stationName),
    hostname = reported(h.hostname);
  const model = reported(h.deviceModel),
    typeSource = typeSources.get(h.typeSource || '');
  const name =
    label || station || hostname || model || (deviceTypes.has(h.deviceType) ? type : 'Устройство сети');
  const source = label
    ? 'Подпись администратора'
    : station
      ? 'Станция F5'
      : hostname
        ? h.nameSource === 'netbios'
          ? 'NetBIOS'
          : h.nameSource === 'dns'
            ? 'DNS'
            : 'Сетевое имя'
        : typeSource || 'Обнаружение в сети';
  const alias = [station, hostname].find((v) => v && v.toLowerCase() !== name.toLowerCase());
  return { name, source, alias, model, hostname, station, type, Icon, typeSource };
}

export function LanPanel(props: PageProps) {
  const lan = useResource<Lan>('/lan', props, 2000),
    m = useMutation(props);
  const [filter, setFilter] = useState(''),
    [scope, setScope] = useState('all');
  const [editing, setEditing] = useState<Host | null>(null),
    [draft, setDraft] = useState('');
  const dialog = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    if (editing) dialog.current?.showModal();
  }, [editing]);

  const hosts = lan.data?.hosts || [],
    query = filter.trim().toLowerCase();
  const rows = hosts.filter((h) => {
    if (scope !== 'all' && (scope === 'pc') !== pc(h)) return false;
    if (!query) return true;
    const { name, model, station, hostname, type } = identity(h);
    return [h.ip, name, model, station, hostname, type].some((v) => v.toLowerCase().includes(query));
  });
  const state = reported(lan.data?.state);
  const scan = !lan.data?.enabled ? 'Обнаружение отключено' : /[а-яё]/i.test(state) ? state : 'Наблюдение';
  const previous = editing?.label?.trim() || '';
  function edit(h: Host) {
    m.setError('');
    m.setNotice('');
    setEditing(h);
    setDraft(h.label || '');
  }
  function save(label: string) {
    if (!editing || label === previous) return;
    const ip = editing.ip;
    void m.run(async () => {
      const result = await writeAdmin<{ ok: boolean }>('/lan/label', props.session, { ip, label });
      if (!result?.ok) throw new Error('Не удалось изменить подпись.');
      dialog.current?.close();
      lan.refresh();
      m.setNotice(ip + (label ? ' · подпись сохранена' : ' · подпись сброшена'));
    });
  }

  return (
    <section className="panel lan-overview" aria-label="Локальная сеть">
      <header className="lan-header">
        <div>
          <h2>Локальная сеть</h2>
          {lan.data && (
            <div className="lan-scan">
              <span role="status">{scan}</span>
              {lan.data.lastCycle && <time dateTime={lan.data.lastCycle}>{date(lan.data.lastCycle)}</time>}
              {lan.data.networks.map((net) => (
                <code key={net}>{net}</code>
              ))}
            </div>
          )}
        </div>
        {lan.data && (
          <dl className="lan-counts">
            <div>
              <dt>Устройств</dt>
              <dd>{hosts.length}</dd>
            </div>
            <div>
              <dt>Отвечают</dt>
              <dd className="online">{hosts.filter((h) => h.reachable).length}</dd>
            </div>
            <div>
              <dt>Компьютеры</dt>
              <dd>{hosts.filter(pc).length}</dd>
            </div>
          </dl>
        )}
      </header>
      <Feedback error={lan.error} notice={m.notice} />
      {!lan.data && lan.loading && <p role="status">Ищем устройства…</p>}
      {lan.data && (
        <>
          <div className="lan-filters">
            <label>
              <span className="ui-field-label">Поиск устройств</span>
              <span className="lan-search">
                <Search size={16} aria-hidden="true" />
                <input
                  type="search"
                  value={filter}
                  placeholder="Имя, IP-адрес или модель"
                  onChange={(e) => setFilter(e.target.value)}
                />
              </span>
            </label>
            <SelectField
              label="Тип устройства"
              value={scope}
              onChange={setScope}
              options={[
                { value: 'all', label: 'Все устройства' },
                { value: 'pc', label: 'Компьютеры' },
                { value: 'other', label: 'Другие устройства' },
              ]}
            />
          </div>
          {rows.length ? (
            <DataTable
              key={scope + query}
              columns={['Устройство', 'IP-адрес', 'Тип', 'Источник имени', 'Связь', 'Действия', 'Порты']}
              listColumns={6}
              summary={
                <span>
                  Найдено <b>{rows.length}</b> из {hosts.length}
                </span>
              }
            >
              {rows.map((h) => {
                const { name, source, model, alias, type, Icon, typeSource, hostname } = identity(h);
                const canDeploy = pc(h) && h.reachable && !!hostname && !lan.error && lan.data?.enabled;
                const detail = [model, alias].find((value) => value && value !== name && value !== type);
                return (
                  <tr key={h.ip}>
                    <td>
                      <div className="lan-identity">
                        <span>
                          <Icon size={18} aria-hidden="true" />
                        </span>
                        <div>
                          <b>{name}</b>
                          {detail && <small>{detail}</small>}
                        </div>
                      </div>
                    </td>
                    <td>
                      <span className="lan-ip">{h.ip}</span>
                    </td>
                    <td>
                      {type}
                      {typeSource && typeSource !== source && <small>{typeSource}</small>}
                    </td>
                    <td>{source}</td>
                    <td>
                      <span className={'lan-connection ' + (h.reachable ? 'online' : 'muted')}>
                        {h.reachable ? 'Отвечает' : 'Нет ответа'}
                      </span>
                      {h.lastSeen && <small title="Последний ответ">{date(h.lastSeen)}</small>}
                    </td>
                    <td className="lan-commands">
                      <div className="lan-actions">
                        {canDeploy && (
                          <ActionLink href={'#deployment?pc=' + encodeURIComponent(h.ip)}>
                            Развернуть
                          </ActionLink>
                        )}
                        <button
                          type="button"
                          className="secondary lan-edit"
                          aria-label={'Изменить подпись ' + h.ip}
                          title="Изменить подпись"
                          onClick={() => edit(h)}
                        >
                          <Pencil size={15} aria-hidden="true" />
                        </button>
                      </div>
                    </td>
                    <td>{h.ports.join(', ') || (h.reachable ? 'Не обнаружены' : 'Нет свежих данных')}</td>
                  </tr>
                );
              })}
            </DataTable>
          ) : (
            <div className="lan-empty">
              <p role="status">{hosts.length ? 'Нет совпадений' : 'Устройства пока не обнаружены'}</p>
              {(query || scope !== 'all') && (
                <button
                  type="button"
                  className="secondary"
                  onClick={() => {
                    setFilter('');
                    setScope('all');
                  }}
                >
                  Сбросить фильтры
                </button>
              )}
            </div>
          )}
        </>
      )}
      <dialog
        ref={dialog}
        aria-labelledby="lan-label-title"
        className="lan-editor"
        onCancel={(event) => {
          if (m.busy) event.preventDefault();
        }}
        onClose={() => setEditing(null)}
      >
        {editing && (
          <form
            onSubmit={(event) => {
              event.preventDefault();
              if (draft.trim()) save(draft.trim());
            }}
          >
            <h2 id="lan-label-title">Подпись устройства</h2>
            <p>
              Подпись привязана к IP-адресу <strong>{editing.ip}</strong>. При смене устройства она останется
              за этим адресом.
            </p>
            <label>
              Подпись
              <input
                autoFocus
                maxLength={80}
                value={draft}
                placeholder="Например, коммутатор у стойки"
                onChange={(e) => setDraft(e.target.value)}
                disabled={m.busy}
              />
            </label>
            <Feedback error={m.error} />
            <div>
              {previous && (
                <button type="button" className="secondary" disabled={m.busy} onClick={() => save('')}>
                  Сбросить подпись
                </button>
              )}
              <button
                type="button"
                className="secondary"
                disabled={m.busy}
                onClick={() => dialog.current?.close()}
              >
                Отмена
              </button>
              <button type="submit" disabled={m.busy || !draft.trim() || draft.trim() === previous}>
                Сохранить
              </button>
            </div>
          </form>
        )}
      </dialog>
    </section>
  );
}
