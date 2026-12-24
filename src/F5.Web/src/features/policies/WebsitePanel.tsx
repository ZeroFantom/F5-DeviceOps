import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { DataTable } from '../../shared/ui/DataTable';
import { ActionLink } from '../../shared/ui/PanelCard';
import { useState } from 'react';
import { Plus, RefreshCw, Search, Trash2 } from 'lucide-react';
import { BrowserSection, type BrowserSections } from './BrowserSection';
import { FeatureSwitch } from '../../shared/ui/WorkspaceUi';
import { Pagination } from '../../shared/ui/Pagination';
import { writeAdmin } from '../../shared/api/api';
import { StationSelect } from '../../shared/stations/TelemetryUi';
import { Feedback, StationPicker } from '../../shared/ui/AdminUi';
interface Category {
  useGitHub?: boolean;
  id: string;
  name: string;
  domains: string[];
  enabled: boolean;
  agentIds: string[];
}
interface Feed {
  id: string;
  domains: string[];
  updated: string | null;
  failed: boolean;
}
const builtin = (c: Category) => c.id === 'casino' || c.id === 'adult';
interface Rules {
  feeds?: Feed[] | null;
  revision: number;
  categories: Category[];
}
interface Status {
  id: string;
  name: string;
  state: string;
  revision: number;
  reportedRevision?: number | null;
  receivedAt?: string | null;
  checkedAt?: string | null;
  serviceOnline?: boolean;
  reason?: string | null;
  browser?: string | null;
  categoryCount?: number;
  domainLimit?: number;
  domainCount?: number;
  domains?: string[];
}
interface Draft {
  category: Category;
  domains: string;
  revision: number;
  original: Category[];
}
const labels: Record<string, string> = {
  applied: 'Реестр подтверждён',
  pending: 'Ожидание подтверждения',
  conflict: 'Конфликт',
  failed: 'Ошибка',
};
const reasons: Record<string, string> = {
  verified: 'Правила Chrome и Edge совпадают с настройкой F5.',
  'service-offline': 'Служба ПК не на связи.',
  'no-report': 'Служба ещё не прислала отчёт.',
  'report-stale': 'Отчёт службы устарел.',
  'revision-mismatch': 'Служба ещё не подтвердила новую ревизию.',
  'check-stale': 'Давно не было фактической проверки реестра.',
  'external-policy': 'Обнаружена внешняя политика браузера. F5 не перезаписывает её.',
  'ownership-invalid': 'Повреждён локальный файл владения правилами.',
  'invalid-policy': 'Недопустимый набор правил.',
  unsupported: 'Платформа не поддерживается.',
  'access-denied': 'Недостаточно прав для реестра или файла настроек.',
  'registry-write': 'Запись реестра не завершена.',
  'ownership-write': 'Не удалось сохранить файл владения правилами.',
  'rollback-unverified': 'Не удалось подтвердить откат. Требуется проверка ПК.',
  unexpected: 'Не удалось проверить правила.',
};
const when = (value?: string | null) =>
  value && Number.isFinite(Date.parse(value)) ? new Date(value).toLocaleString('ru-RU') : '—';
const browserName = (value?: string | null) =>
  value === 'chrome' ? 'Chrome' : value === 'edge' ? 'Edge' : '';
function hostOf(value: string) {
  try {
    const trimmed = value.trim();
    if (!trimmed) return '';
    const u = new URL(trimmed.includes('://') ? trimmed : 'https://' + trimmed);
    if (!['http:', 'https:'].includes(u.protocol) || u.username || u.password) return '';
    const host = u.hostname.toLowerCase().replace(/\.$/, '');
    return /^[a-z0-9-]+(?:\.[a-z0-9-]+)+$/.test(host) ? host : '';
  } catch {
    return '';
  }
}
const covers = (domain: string, host: string) => host === domain || host.endsWith('.' + domain);
function guid() {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) => b.toString(16).padStart(2, '0')).join(
    '',
  );
}
function DomainList({ title, domains }: { title: string; domains: string[] }) {
  const [open, setOpen] = useState(false),
    [filter, setFilter] = useState(''),
    [page, setPage] = useState(0);
  const matches = open ? domains.filter((d) => d.includes(filter.trim().toLowerCase())) : [];
  const index = Math.max(0, Math.min(page, Math.ceil(matches.length / 24) - 1));
  return (
    <details className="website-domains" onToggle={(e) => setOpen(e.currentTarget.open)}>
      <summary>{title}</summary>
      {open && (
        <>
          <input
            type="search"
            aria-label="Найти в списке доменов"
            placeholder="Поиск по доменам"
            value={filter}
            onChange={(e) => {
              setFilter(e.target.value);
              setPage(0);
            }}
          />
          <div className="website-domain-list">
            {matches.slice(index * 24, (index + 1) * 24).map((d) => (
              <span key={d}>{d}</span>
            ))}
            {!matches.length && <span>Совпадений нет</span>}
          </div>
          {matches.length > 24 && (
            <Pagination
              label="Страницы доменов"
              page={index}
              size={24}
              total={matches.length}
              onPage={setPage}
            />
          )}
        </>
      )}
    </details>
  );
}
export function WebsitePanel(
  props: PageProps & BrowserSections & { stations: Station[]; fleetError: string },
) {
  const { stations, fleetError, policy } = props;
  const [page, setPage] = useState(0);
  const rules = useResource<Rules>('/website-rules', props, 60000),
    status = useResource<Status[]>('/website-rules/status', props, timing.poll.operations),
    m = useMutation(props);
  const [draft, setDraft] = useState<Draft | null>(null),
    [filter, setFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('all'),
    [stationId, setStationId] = useState(''),
    [checkHost, setCheckHost] = useState('');
  const statusRows = status.data || [],
    connected = (id: string) => !fleetError && stations.some((s) => s.id === id && s.serviceOnline),
    fresh = !status.error && !rules.error && !!status.data && !!rules.data;
  const actualState = (s: Status) => (!fresh || s.revision !== rules.data?.revision ? 'pending' : s.state);
  const counts = {
    all: statusRows.length,
    applied: statusRows.filter((s) => actualState(s) === 'applied').length,
    pending: statusRows.filter((s) => actualState(s) === 'pending').length,
    conflict: statusRows.filter((s) => actualState(s) === 'conflict').length,
    failed: statusRows.filter((s) => actualState(s) === 'failed').length,
  };
  const checked = statusRows.find((s) => s.id === stationId && connected(s.id)),
    host = hostOf(checkHost),
    matches = host && checked?.domains?.filter((d) => covers(d, host));
  function edit(category?: Category) {
    if (!rules.data) return;
    const c = category || { id: guid(), name: '', domains: [], enabled: false, agentIds: [] };
    setDraft({
      category: { ...c },
      domains: c.domains.join('\n'),
      revision: rules.data.revision,
      original: rules.data.categories,
    });
  }
  async function save(
    categories: Category[],
    revision: number,
    question = 'Сохранить правила для выбранных компьютеров?',
  ) {
    if (rules.error || !rules.data || rules.data.revision !== revision) {
      m.setError('Правила изменились или данные устарели. Обновите список и откройте редактор заново.');
      return;
    }
    if (!(await askConfirm(question))) return;
    await m.run(async () => {
      await writeAdmin('/website-rules', props.session, { confirm: true, revision, categories });
      setDraft(null);
      rules.refresh();
      status.refresh();
      m.setNotice('Правила сохранены. Применение подтверждается службами ПК.');
    });
  }
  const rows = rules.data?.categories || [];
  const source = (c: Category) => rules.data?.feeds?.find((f) => f.id === c.id);
  const imported = (c: Category) => (c.useGitHub === false ? [] : (source(c)?.domains ?? []));
  async function refreshFeeds() {
    await m.run(async () => {
      await writeAdmin('/website-rules/refresh', props.session, {});
      rules.refresh();
      status.refresh();
      m.setNotice('Проверка списков завершена.');
    });
  }
  const filtered = rows.filter((c) =>
    [c.name, ...c.domains, ...imported(c)].some((v) => v.toLowerCase().includes(filter.trim().toLowerCase())),
  );
  const index = Math.max(0, Math.min(page, Math.ceil(filtered.length / 8) - 1));
  const locked = m.busy || !!rules.error || !rules.data;
  const visibleStatus = statusRows.filter(
    (x) => (statusFilter === 'all' || actualState(x) === statusFilter) && (!stationId || x.id === stationId),
  );
  return (
    <>
      <BrowserSection
        name="sites"
        policy={policy}
        summary={
          'Chrome и Edge' +
          (rules.data ? ' · включено ' + rows.filter((c) => c.enabled).length + ' из ' + rows.length : '')
        }
      >
        <Feedback error={rules.error || fleetError || (!draft && m.error) || ''} notice={m.notice} />
        {!draft && (
          <>
            <div className="site-actions">
              <label>
                <Search size={16} aria-hidden />
                <input
                  type="search"
                  aria-label="Поиск правил"
                  placeholder="Название или домен"
                  value={filter}
                  onChange={(e) => {
                    setFilter(e.target.value);
                    setPage(0);
                  }}
                />
              </label>
              <button
                type="button"
                className="secondary"
                disabled={m.busy}
                onClick={() => void refreshFeeds()}
              >
                <RefreshCw size={15} />
                Обновить из GitHub
              </button>
              <button type="button" disabled={locked || rows.length >= 50} onClick={() => edit()}>
                <Plus size={16} />
                Новая категория
              </button>
            </div>
            {!rules.data && !rules.error && <p role="status">Загружаем категории…</p>}
            {!filtered.length && rules.data && (
              <p>{rows.length ? 'Совпадений нет.' : 'Создайте категорию и выберите компьютеры.'}</p>
            )}
            {!!filtered.length && (
              <div className="site-categories">
                <div className="site-line site-labels" aria-hidden>
                  <span>Категория</span>
                  <span>Вручную</span>
                  <span>GitHub</span>
                  <span>ПК</span>
                  <span>Включена</span>
                  <span>Действия</span>
                </div>
                {filtered.slice(index * 8, (index + 1) * 8).map((c) => {
                  const feed = source(c),
                    manual = c.domains.join(' · '),
                    domains = imported(c);
                  return (
                    <article className="site-category" key={c.id}>
                      <div className="site-line">
                        <div className="site-name">
                          <strong>{c.name}</strong>
                          {manual && <small title={manual}>{manual}</small>}
                        </div>
                        <span data-label="Вручную">{c.domains.length}</span>
                        <span data-label="GitHub">
                          {!builtin(c)
                            ? '—'
                            : c.useGitHub === false
                              ? 'Отключён'
                              : feed?.updated
                                ? domains.length.toLocaleString('ru-RU')
                                : 'Ожидание'}
                          {c.useGitHub !== false && feed?.updated && <small>{when(feed.updated)}</small>}
                        </span>
                        <span data-label="ПК">{c.agentIds.length}</span>
                        <FeatureSwitch
                          label={'Включить категорию · ' + c.name}
                          checked={c.enabled}
                          disabled={locked}
                          onChange={(enabled) =>
                            void save(
                              rows.map((x) => (x.id === c.id ? { ...x, enabled } : x)),
                              rules.data!.revision,
                            )
                          }
                        />
                        <div className="site-buttons">
                          <button
                            type="button"
                            className="secondary"
                            disabled={locked}
                            onClick={() => edit(c)}
                          >
                            Изменить
                          </button>
                          <button
                            type="button"
                            className="secondary"
                            aria-label={'Удалить категорию · ' + c.name}
                            title="Удалить категорию"
                            disabled={locked}
                            onClick={() =>
                              void save(
                                rows.filter((x) => x.id !== c.id),
                                rules.data!.revision,
                                'Удалить категорию «' + c.name + '» на всех назначенных ПК?',
                              )
                            }
                          >
                            <Trash2 size={16} />
                          </button>
                        </div>
                      </div>
                      {c.useGitHub !== false && feed?.failed && (
                        <p role="status">
                          {feed.updated
                            ? 'Загрузка не удалась. Сохранена предыдущая версия.'
                            : 'Источник недоступен. Действуют ваши правила.'}
                        </p>
                      )}
                      {!!domains.length && (
                        <DomainList title="Посмотреть домены из GitHub" domains={domains} />
                      )}
                    </article>
                  );
                })}
              </div>
            )}
            {filtered.length > 8 && (
              <Pagination
                total={filtered.length}
                size={8}
                page={index}
                onPage={setPage}
                label="Страницы категорий"
              />
            )}
            <details className="site-info">
              <summary>Как работают правила</summary>
              <p>
                Chrome и Edge блокируют домены и поддомены на назначенных ПК. Первыми применяются ваши
                правила, затем домены The Block List Project по популярности CrUX.
              </p>
              <p>
                GitHub обновляется ежедневно для назначенных категорий. Лимит на ПК — 1 000 правил, со старой
                службой — 200. Версия правил · {rules.data?.revision ?? '—'}
              </p>
            </details>
          </>
        )}
        {draft && (
          <form
            className="settings-form site-editor"
            onSubmit={(e) => {
              e.preventDefault();
              const c = {
                ...draft.category,
                name: draft.category.name.trim(),
                domains: [
                  ...new Set(
                    draft.domains
                      .split(/[\s,;]+/)
                      .filter(Boolean)
                      .map((x) => x.toLowerCase().replace(/^\*\./, '').replace(/^\./, '')),
                  ),
                ],
              };
              if (
                c.agentIds.some(
                  (id) =>
                    !draft.original.find((row) => row.id === c.id)?.agentIds.includes(id) && !connected(id),
                )
              ) {
                m.setError('Проверьте доступность выбранных ПК.');
                return;
              }
              if (!c.name || c.name.length > 60 || /[\x00-\x1f\x7f-\x9f]/.test(c.name)) {
                m.setError('Название категории: от 1 до 60 символов без управляющих символов.');
                return;
              }
              if (
                draft.original.some((x) => x.id !== c.id && x.name.toLowerCase() === c.name.toLowerCase())
              ) {
                m.setError('Категория с таким названием уже существует.');
                return;
              }
              if (c.domains.length > 200) {
                m.setError('В категории допускается не более 200 уникальных доменов.');
                return;
              }
              const bad = c.domains.findIndex(
                (x) =>
                  x.length < 4 ||
                  x.length > 253 ||
                  /^\d+(?:\.\d+)+$/.test(x) ||
                  !/^([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/.test(x),
              );
              if (bad >= 0) {
                m.setError(
                  'Домен № ' +
                    (bad + 1) +
                    ': требуется DNS-имя от 4 до 253 символов, без IP, протокола, порта и пути.',
                );
                return;
              }
              if (fleetError || c.agentIds.some((id) => !stations.some((s) => s.id === id))) {
                m.setError('Список ПК изменился или недоступен. Обновите выбор станций.');
                return;
              }
              const old = draft.original;
              void save(
                old.some((x) => x.id === c.id) ? old.map((x) => (x.id === c.id ? c : x)) : [...old, c],
                draft.revision,
              );
            }}
          >
            <h3>
              {draft.original.some((x) => x.id === draft.category.id)
                ? 'Изменить категорию'
                : 'Новая категория'}
            </h3>
            <label>
              Название
              <input
                autoFocus
                required
                maxLength={60}
                value={draft.category.name}
                disabled={m.busy}
                onChange={(e) =>
                  setDraft({ ...draft, category: { ...draft.category, name: e.target.value } })
                }
              />
            </label>
            {builtin(draft.category) && (
              <label className="check-label">
                <input
                  type="checkbox"
                  checked={draft.category.useGitHub !== false}
                  disabled={m.busy}
                  onChange={(e) =>
                    setDraft({ ...draft, category: { ...draft.category, useGitHub: e.target.checked } })
                  }
                />
                Добавлять актуальные домены из GitHub
              </label>
            )}
            <label>
              Домены и все их поддомены (по одному на строку)
              <textarea
                rows={7}
                value={draft.domains}
                disabled={m.busy}
                onChange={(e) => setDraft({ ...draft, domains: e.target.value })}
              />
            </label>
            <label className="check-label">
              <input
                type="checkbox"
                checked={draft.category.enabled}
                disabled={m.busy}
                onChange={(e) =>
                  setDraft({ ...draft, category: { ...draft.category, enabled: e.target.checked } })
                }
              />
              Включить категорию
            </label>
            <StationPicker
              stations={stations}
              selected={draft.category.agentIds}
              available={(s) => s.serviceOnline}
              disabled={m.busy || !!fleetError}
              max={1000}
              onChange={(ids) => setDraft({ ...draft, category: { ...draft.category, agentIds: ids } })}
            />
            <div className="toolbar">
              <button disabled={m.busy}>Сохранить</button>
              <button type="button" className="secondary" disabled={m.busy} onClick={() => setDraft(null)}>
                Отмена
              </button>
            </div>
            <Feedback error={m.error} />
          </form>
        )}
      </BrowserSection>
      <BrowserSection
        name="check"
        policy={policy}
        summary={
          fresh ? 'Подтвердили ' + counts.applied + ' из ' + counts.all + ' ПК' : 'Подтверждения на ПК'
        }
      >
        <div className="website-diagnostics">
          <Feedback error={rules.error || status.error || fleetError} />
          {!fresh && <p role="status">Нет актуального подтверждения состояния политик.</p>}
          <div className="site-check-head">
            <div className="site-filters" role="group" aria-label="Состояния политик">
              {(['all', 'applied', 'pending', 'conflict', 'failed'] as const).map((key) => (
                <button
                  className="secondary"
                  type="button"
                  aria-pressed={statusFilter === key}
                  key={key}
                  onClick={() => setStatusFilter(key)}
                >
                  {
                    {
                      all: 'Все ПК',
                      applied: 'Применено',
                      pending: 'Ожидание',
                      conflict: 'Конфликт',
                      failed: 'Ошибка',
                    }[key]
                  }{' '}
                  <span>{fresh ? counts[key] : '—'}</span>
                </button>
              ))}
            </div>
            <button
              type="button"
              className="secondary"
              disabled={m.busy || status.loading}
              onClick={() => {
                status.refresh();
                rules.refresh();
              }}
            >
              <RefreshCw size={15} />
              Обновить статус
            </button>
          </div>
          <div className="website-check">
            <div className="form-grid">
              <StationSelect
                label="Компьютер"
                stations={stations}
                value={stationId}
                onChange={setStationId}
                disabled={!!fleetError}
                empty="Все ПК"
                available={(s) => s.serviceOnline && statusRows.some((row) => row.id === s.id)}
              />
              <label>
                Домен или URL
                <input
                  disabled={!checked}
                  placeholder={checked ? 'www.example.org' : 'Сначала выберите ПК'}
                  maxLength={500}
                  value={checkHost}
                  onChange={(e) => setCheckHost(e.target.value)}
                />
              </label>
            </div>
            {checked && checkHost && (
              <p role="status">
                {!host
                  ? 'Введите корректный домен или HTTP(S) URL.'
                  : !fresh || checked.revision !== rules.data?.revision || !checked.domains
                    ? 'Нет актуального списка правил.'
                    : matches && matches.length
                      ? 'Совпадение: ' +
                        matches.join(', ') +
                        '. ' +
                        (actualState(checked) === 'applied'
                          ? 'Реестр подтверждён.'
                          : 'Применение ещё не подтверждено.')
                      : 'Нет совпадения с назначенными правилами F5.'}
              </p>
            )}
          </div>
          {!visibleStatus.length ? (
            <p>Нет компьютеров с таким статусом.</p>
          ) : (
            <DataTable columns={['ПК', 'Состояние', 'Домены', 'Версия ПК / сервера', 'Проверено']}>
              {visibleStatus.map((x) => (
                <tr key={x.id}>
                  <td>
                    <ActionLink href={'#stations?pc=' + encodeURIComponent(x.id)}>{x.name}</ActionLink>
                    <small>
                      {x.serviceOnline === undefined
                        ? ''
                        : x.serviceOnline
                          ? 'Service в сети'
                          : 'Service офлайн'}
                    </small>
                  </td>
                  <td>
                    <strong className={actualState(x) === 'applied' ? 'online' : 'muted'}>
                      {labels[actualState(x)] || actualState(x)}
                    </strong>
                    <small>
                      {!fresh || x.revision !== rules.data?.revision
                        ? 'Обновите данные.'
                        : (x.reason && reasons[x.reason]) || 'Подробная причина не передана.'}
                      {fresh && browserName(x.browser) ? ' · ' + browserName(x.browser) : ''}
                    </small>
                  </td>
                  <td>
                    {x.domainCount ?? '—'}
                    {x.domainLimit ? ' / ' + x.domainLimit : ''}
                    {x.domains && x.domains.length > 0 && <DomainList title="Список" domains={x.domains} />}
                  </td>
                  <td>
                    {x.reportedRevision ?? '—'} / {rules.data?.revision ?? x.revision}
                  </td>
                  <td>
                    {when(x.checkedAt)}
                    <small>Отчёт: {when(x.receivedAt)}</small>
                  </td>
                </tr>
              ))}
            </DataTable>
          )}
          <small>Проверка учитывает поддомены и не открывает сайт.</small>
        </div>
      </BrowserSection>
    </>
  );
}
