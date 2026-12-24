import { commandId } from '../../config/commands.ts';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { minimum, panelVersion } from '../../config/compatibility';
import { releaseVersion } from '../../config/release';
import { FleetSelection } from '../stations/fleet/FleetSelection';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { useEffect, useRef, useState } from 'react';
import {
  AppWindow,
  ArrowRight,
  Check,
  ChevronDown,
  History,
  Keyboard,
  Layers,
  MapPin,
  Monitor,
  Search,
  Tag,
  Users,
  X,
} from 'lucide-react';
import { UcalPackage } from '../stations/lighting/UcalPackage';
import { date } from '../../shared/stations/TelemetryUi';
import { Feedback } from '../../shared/ui/AdminUi';
import { writeAdmin } from '../../shared/api/api';
import { linuxLighting, linuxMode, openRgbSetup } from '../../shared/stations/LinuxStation';
import type { Group } from '../../shared/stations/types';
import { policyTargets, toggleTargets, type PolicyLayout } from './PolicyTargets';
import { PolicyColors, controllerNotice, initialLights, validColor, zones } from './PolicyColors';
import { PolicyDesktop, emptyDesktop } from './PolicyDesktop';
import { exactBlock, exactNotice, transferTitle } from '../desktop/DesktopTransfer';
import {
  buildReview,
  submitReview,
  browsers,
  emptyModes,
  modeText,
  ongoing,
  type BrowserDraft,
  type ActionReport,
  type Layouts,
  type Plan,
  type PolicyStation,
  type Review,
} from './PolicyModel';
import './PolicyPanel.css';

const modes = ['skip', 'normal', 'forced'] as const;
const stateLabel: Record<string, string> = {
  waiting: 'Ожидает',
  queued: 'В очереди',
  delivered: 'Выполняется',
  completed: 'Выполнено',
  failed: 'Ошибка',
  expired: 'Истекло',
  declined: 'Отклонено',
  cancelled: 'Отменено',
};
const devices: Record<string, string> = {
  [commandId.RgbPc]: 'Подсветка платы',
  ...Object.fromEntries(zones.map((z) => [z.kind, 'Подсветка ' + z.name])),
};
const zoneLabel = { group: 'Группа', map: 'Зона карты', tariff: 'Тарифная зона' };
const icons = { group: Layers, map: MapPin, tariff: Tag };
const order = new Intl.Collator('ru', { numeric: true });
const active = (plan: Plan) => plan.steps.some((s) => ongoing(s.state));
type Props = PageProps & {
  stations: PolicyStation[];
  groups: Group[];
  initial: string[];
  fresh: boolean;
  groupError: string;
  refresh: () => void;
};

function BrowserSettings({
  modesByKey,
  change,
}: {
  modesByKey: BrowserDraft;
  change: (m: BrowserDraft) => void;
}) {
  const common = modes.find((value) => Object.values(modesByKey).every((m) => value === m));
  return (
    <section className="policy-block">
      <div className="policy-title">
        <h3>
          <AppWindow size={18} />
          Все браузеры
        </h3>
        <div className="policy-segment" role="group" aria-label="Все браузеры">
          {modes.map((value) => (
            <button
              type="button"
              className="secondary"
              key={value}
              aria-label={'Все браузеры · ' + modeText[value]}
              aria-pressed={common === value}
              onClick={() => change({ chrome: value, edge: value, yandex: value, firefox: value })}
            >
              {modeText[value]}
            </button>
          ))}
        </div>
      </div>
      <div className="policy-browsers">
        {browsers.map(([key, label]) => (
          <label key={key} data-browser={key} data-active={modesByKey[key] !== 'skip'}>
            <span>
              <b aria-hidden>{label[0] === 'M' ? 'e' : label[0] === 'G' ? 'C' : label[0]}</b>
              {label}
            </span>
            <span className="policy-dropdown">
              <select
                value={modesByKey[key]}
                aria-label={label}
                onChange={(e) => change({ ...modesByKey, [key]: e.target.value })}
              >
                {modes.map((value) => (
                  <option key={value} value={value}>
                    {modeText[value]}
                  </option>
                ))}
              </select>
              <ChevronDown size={14} aria-hidden />
            </span>
          </label>
        ))}
      </div>
    </section>
  );
}
function Recipients({
  rows,
  selected,
  set,
  groups,
  layout,
  error,
}: {
  rows: PolicyStation[];
  selected: string[];
  set: (ids: string[]) => void;
  groups: Group[];
  layout: PolicyLayout | null;
  error: string;
}) {
  const [query, search] = useState(''),
    [only, filter] = useState(false);
  const targets = policyTargets(rows, groups, layout);
  const marked = new Set(selected),
    all = rows.map((s) => s.id);
  const visible = rows.filter(
    (s) => (!only || marked.has(s.id)) && s.name.toLowerCase().includes(query.trim().toLowerCase()),
  );
  const count = rows.filter((s) => marked.has(s.id)).length;
  function toggle(ids: string[]) {
    set(toggleTargets(selected, ids));
  }
  return (
    <aside className="policy-block policy-targets">
      <div className="policy-title">
        <h3>
          <Users size={18} />
          Получатели
        </h3>
      </div>
      <button
        className="secondary policy-all"
        aria-label="Все ПК"
        aria-pressed={count === rows.length && count > 0}
        disabled={!all.length}
        onClick={() => toggle(all)}
      >
        <Monitor size={18} />
        Все ПК
        <span>
          {count} из {rows.length}
        </span>
      </button>
      {!!targets.length && (
        <div className="policy-zones">
          {targets.map((t) => {
            const Icon = icons[t.type],
              n = t.ids.filter((id) => marked.has(id)).length;
            return (
              <button
                key={t.key}
                className="secondary"
                title={zoneLabel[t.type] + ' · ' + t.label}
                aria-label={zoneLabel[t.type] + ' · ' + t.label}
                aria-pressed={n === t.ids.length ? true : n ? 'mixed' : false}
                onClick={() => toggle(t.ids)}
              >
                <Icon size={16} />
                <span>
                  <b>{t.label}</b>
                  <small>{zoneLabel[t.type]}</small>
                </span>
                <strong>
                  {n ? n + '/' : ''}
                  {t.ids.length}
                </strong>
              </button>
            );
          })}
        </div>
      )}
      {error && <small role="alert">Часть зон недоступна. Выберите ПК в списке.</small>}
      <div className="policy-search">
        <Search size={16} />
        <input
          aria-label="Поиск получателей"
          type="search"
          value={query}
          onChange={(e) => search(e.target.value)}
          placeholder="Найти ПК…"
        />
      </div>
      <div className="policy-title policy-count">
        <small>Показано · {visible.length}</small>
        <button className="secondary policy-clear" aria-pressed={only} onClick={() => filter(!only)}>
          Только выбранные
        </button>
      </div>
      <FleetSelection selected={selected} change={set} disabled={false} limit={rows.length}>
        <div className="policy-machines">
          {visible.map((p) => (
            <button
              key={p.id}
              data-pick-id={p.id}
              data-pickable="true"
              data-pick-open
              className="secondary"
              onClick={() => toggle([p.id])}
              aria-pressed={marked.has(p.id)}
              title={
                p.name +
                (p.online && (p.serviceOnline || linuxMode(p))
                  ? ' · В сети'
                  : p.online
                    ? ' · Только агент'
                    : p.serviceOnline
                      ? ' · Только служба'
                      : ' · Нет связи')
              }
            >
              <i
                data-state={
                  p.online && (p.serviceOnline || linuxMode(p))
                    ? 'live'
                    : p.online || p.serviceOnline
                      ? 'partial'
                      : 'offline'
                }
              />
              <span>{p.name}</span>
              {marked.has(p.id) && <Check size={14} aria-hidden />}
            </button>
          ))}
          {!visible.length && <small>{only && !count ? 'Ни один ПК не выбран' : 'Нет подходящих ПК'}</small>}
        </div>
      </FleetSelection>
      <div className="policy-legend">
        <span>
          <i data-state="live" />В сети
        </span>
        <span>
          <i data-state="partial" />
          Частично
        </span>
        <span>
          <i />
          Нет связи
        </span>
      </div>
    </aside>
  );
}

function Summary({ review }: { review: Review }) {
  return (
    <>
      <div className="policy-summary">
        {review.summary.map((s) => (
          <div key={s.title}>
            <strong>{s.title}</strong>
            <span>
              {s.hex && (
                <svg width="14" height="14" aria-hidden>
                  <circle fill={s.hex} stroke="#ffffff44" cx="7" cy="7" r="6" />
                </svg>
              )}
              {s.detail}
            </span>
            <b>{s.count} ПК</b>
          </div>
        ))}
      </div>
      {review.recipients.some((r) => r.color) && <small>{controllerNotice}</small>}
      {review.desk.transfer === 'exact' && review.recipients.some((r) => r.layout) && (
        <p className="desktop-sync-notice">{exactNotice(review.archive)}</p>
      )}
      <div className="policy-review-list">
        {review.recipients.map((r) => (
          <div key={r.id}>
            <strong>{r.name}</strong>
            <span>
              {[
                r.install && 'Redragon 2.0 при обнаружении',
                r.browser && 'Браузеры',
                r.colors.map((z) => z.label).join(', '),
                r.layout && 'Сетка',
                r.wall && 'Обои',
              ]
                .filter(Boolean)
                .join(' · ') || 'Пропускаем'}
            </span>
            {r.notes.length > 0 && <small>{r.notes.join(' · ')}</small>}
          </div>
        ))}
      </div>
      {review.recipients.some((r) => r.color || r.browser) && (
        <small>
          Браузеры и подсветка дождутся ПК до 24 ч. Личные исключения браузеров сохранятся. Новый режим
          действует после перезапуска браузера.
        </small>
      )}
      {review.recipients.some((r) => r.wall || r.layout) && (
        <small>
          Рабочий стол и обои отправятся сразу на доступные ПК. На ПК вне сети задание не сохраняется.
        </small>
      )}
    </>
  );
}

export function PolicyPanel(props: Props) {
  const { stations, initial, fresh, groups } = props;
  const rows = stations
    .filter((p) => !linuxMode(p) || linuxLighting(p))
    .sort((a, b) => order.compare(a.name, b.name));
  const excluded = stations.length - rows.length;
  const [selected, setSelected] = useState(() => initial.filter((id) => rows.some((p) => p.id === id))),
    [draft, setDraft] = useState(emptyModes),
    [lights, setLights] = useState(initialLights);
  const [section, setSection] = useState('Браузеры');
  const keyboard = section === 'Клавиатура';
  const [approval, setApproval] = useState<Review | null>(null);
  const [desk, setDesk] = useState(emptyDesktop),
    [confirm, review] = useState<Review | null>(null),
    [history, setHistory] = useState(false);
  const [reports, setReports] = useState<ActionReport[]>([]);
  const map = useResource<PolicyLayout>('/club-map', props, timing.poll.background),
    plans = useResource<Plan[]>('/station-policies', props, timing.poll.job);
  const layouts = useResource<Layouts>('/desktop/layouts', props, 8000),
    m = useMutation(props);
  const dialog = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    if (confirm || history) dialog.current?.showModal();
    else dialog.current?.close();
  }, [confirm, history]);
  const targets = rows.filter((r) => selected.includes(r.id));
  const saved = layouts.data?.profiles.find((p) => p.sourceId === desk.sourceId);
  const selectedPlan = buildReview(
    targets,
    plans.data || [],
    layouts.data,
    keyboard ? { ucal: true } : { modes: draft, lights, desk },
  );
  const hasLights = zones.some(({ unit }) => lights[unit].enabled);
  const hasPolicy = selectedPlan.updates.length || hasLights;
  const needDesk = !!desk.sourceId || !!desk.image;
  const reason = !fresh
    ? 'Ожидаем список ПК'
    : targets.length !== selected.length
      ? 'Список ПК изменился. Обновите выбор'
      : !targets.length
        ? 'Выберите получателей'
        : keyboard
          ? !plans.data || plans.error
            ? 'Нет свежих данных о назначениях'
            : panelVersion() !== releaseVersion
              ? 'Для установки нужна версия панели ' + releaseVersion
              : !selectedPlan.count
                ? 'Нет доступных ПК с Windows без активных назначений'
                : confirm?.ucal &&
                    confirm.recipients.some(
                      (p) =>
                        !selectedPlan.recipients.some(
                          (r) => r.id === p.id && r.name === p.name && r.install === p.install,
                        ),
                    )
                  ? 'Список ПК изменился. Проверьте назначение заново'
                  : null
          : desk.uploading
            ? 'Подготавливаем обои…'
            : !hasPolicy && !needDesk
              ? 'Выберите настройки для назначения'
              : hasPolicy && (!plans.data || plans.error)
                ? 'Нет свежих данных о назначениях'
                : needDesk && (!layouts.data || layouts.error)
                  ? 'Нет свежих данных о рабочих столах'
                  : desk.sourceId &&
                      (!saved ||
                        !rows.some((r) => r.id === desk.sourceId) ||
                        (!desk.skipGrid && !saved.grid.icons.length) ||
                        (desk.skipGrid && !desk.profileBackgrounds) ||
                        saved.capturedAt !== desk.capturedAt ||
                        (desk.transfer !== 'positions' && !saved.canCopy))
                    ? 'Обновите выбор эталона'
                    : desk.transfer === 'exact' && (!saved || desk.skipGrid || exactBlock(saved))
                      ? 'Для точной синхронизации нужен полный эталон'
                      : zones.some(({ unit }) => lights[unit].enabled && !validColor(lights[unit].value))
                        ? 'Проверьте значения цветов'
                        : null;
  const list = [...(plans.data || [])].sort(
    (a, b) => Number(active(b)) - Number(active(a)) || Date.parse(b.created) - Date.parse(a.created),
  );
  const tasks = [...(layouts.data?.tasks || [])]
    .reverse()
    .sort((a, b) => Number(ongoing(b.state)) - Number(ongoing(a.state)));
  const pending = list.filter(active).length + tasks.filter((t) => ongoing(t.state)).length;
  const name = (id: string) => stations.find((p) => p.id === id)?.name || 'Удалённый ПК';
  const refresh = () => {
    plans.refresh();
    layouts.refresh();
    props.refresh();
  };
  function close() {
    if (!m.busy) {
      setApproval(null);
      review(null);
      setHistory(false);
    }
  }
  async function apply() {
    if (!confirm || !confirm.count || m.busy || reason || (confirm.ucal && approval !== confirm)) return;
    const snapshot = confirm;
    setApproval(null);
    await m.run(async () => {
      const batch: ActionReport[] = [];
      try {
        await submitReview(snapshot, props.session, (r) => {
          batch.push(r);
          setReports([...batch]);
        });
        review(null);
        if (!snapshot.ucal && batch.length && batch.every((r) => r.ok)) {
          setDraft(emptyModes);
          setLights(initialLights);
          setDesk(emptyDesktop);
        }
      } finally {
        refresh();
      }
    });
  }
  async function cancel(id: string, path: string, body: object, description: string) {
    if (!(await askConfirm(name(id) + ' · ' + description + '?'))) return;
    void m.run(async () => {
      try {
        await writeAdmin(path, props.session, body);
      } finally {
        refresh();
      }
    });
  }
  return (
    <div className="policy-workspace">
      <header className="policy-title">
        <div>
          <h2>Политики станций</h2>
          <small>Настройки для ПК, группы или всего клуба. Перед отправкой можно проверить изменения.</small>
        </div>
        <button
          className="secondary"
          onClick={() => {
            m.setError('');
            setHistory(true);
          }}
        >
          <History size={16} />
          Назначения{pending > 0 && <b>{pending}</b>}
        </button>
      </header>
      {rows.some(linuxLighting) && <small>Для Linux доступна только подсветка. {openRgbSetup}</small>}
      {excluded > 0 && (
        <small>
          Для OpenRGB нужен агент Linux {minimum.linuxAgent} или новее. Исключено ПК с Linux · {excluded}
        </small>
      )}
      {!history && !confirm && <Feedback error={m.error} />}
      {reports.length > 0 && (
        <div className="policy-report" role="status">
          <div className="policy-title">
            <strong>Результат отправки</strong>
            <button className="secondary" aria-label="Скрыть результат" onClick={() => setReports([])}>
              <X size={15} />
            </button>
          </div>
          {reports.map((r, i) => (
            <details key={i} open={!r.ok} data-error={!r.ok}>
              <summary>
                {r.action} · {r.names.length} ПК · {r.message}
              </summary>
              {r.names.join(', ')}
            </details>
          ))}
        </div>
      )}
      <div className="policy-columns">
        <Recipients
          rows={rows}
          groups={props.groupError ? [] : groups}
          layout={map.error ? null : map.data}
          error={props.groupError || map.error}
          selected={selected}
          set={setSelected}
        />
        <div className="policy-options">
          <div className="policy-pages" role="group" aria-label="Параметры назначения">
            {[
              { title: 'Браузеры', changed: Object.values(draft).some((m) => m !== 'skip') },
              { title: 'Подсветка', changed: hasLights },
              { title: 'Рабочий стол', changed: !!(desk.sourceId || desk.image || desk.uploading) },
              { title: 'Клавиатура', changed: false },
            ].map(({ title, changed }) => (
              <button
                key={title}
                className="secondary"
                aria-pressed={section === title}
                onClick={() => setSection(title)}
              >
                {title}
                {changed && <Check size={16} aria-label="Есть изменения" />}
              </button>
            ))}
          </div>
          <div hidden={section !== 'Браузеры'}>
            <BrowserSettings modesByKey={draft} change={setDraft} />
          </div>
          <div hidden={section !== 'Подсветка'}>
            <PolicyColors lights={lights} change={setLights} />
          </div>
          <div hidden={section !== 'Рабочий стол'}>
            <PolicyDesktop value={desk} onChange={setDesk} data={layouts.data} disabled={m.busy} />
          </div>
          {keyboard && (
            <section className="policy-block">
              <h3>
                <Keyboard size={18} aria-hidden />
                Redragon 2.0 при обнаружении
              </h3>
              <p>
                В течение 24 часов F5 дождётся свободного ПК с подключённой по USB клавиатурой UCAL
                K673RGB-PRO или PRO-MAX. Модель должна точно совпасть по коду HID.
              </p>
              <small>
                Нужны агент и служба Windows {releaseVersion}. F5 проверит кэш, установит утилиту только при
                её отсутствии и проверит результат. Если условия не выполнены за сутки, назначение истечёт.
              </small>
              <UcalPackage />
              <small>
                Отдельное однократное назначение. Изменения браузеров, подсветки и рабочего стола останутся в
                черновике. Отменить ожидание можно в «Назначениях».
              </small>
            </section>
          )}
        </div>
      </div>
      <div className="policy-action" data-lighting={section === 'Подсветка'}>
        <div>
          <strong>Выбрано ПК · {targets.length}</strong>
          <small>
            {reason || selectedPlan.summary.map((s) => s.title + ' · ' + s.count).join('   /   ')}
          </small>
        </div>
        <button
          aria-label="Проверить назначение"
          disabled={!!reason || m.busy}
          onClick={() => {
            m.setError('');
            review(selectedPlan);
          }}
        >
          Проверить назначение <ArrowRight size={17} />
        </button>
      </div>
      <dialog
        ref={dialog}
        className="policy-dialog"
        aria-label={history ? 'Назначения' : 'Проверка назначения'}
        onCancel={(e) => {
          e.preventDefault();
          close();
        }}
      >
        <div className="policy-title">
          <h2>{history ? 'Назначения' : 'Проверка назначения'}</h2>
          <button disabled={m.busy} aria-label="Закрыть" className="secondary" onClick={close}>
            <X size={18} />
          </button>
        </div>
        <Feedback error={m.error} />
        {confirm && (
          <>
            <Summary review={confirm} />
            {confirm.ucal && (
              <>
                <UcalPackage />
                <label className="ucal-check">
                  <input
                    type="checkbox"
                    autoComplete="off"
                    checked={approval === confirm}
                    disabled={m.busy || !!reason}
                    onChange={(e) => setApproval(e.target.checked ? confirm : null)}
                  />
                  <span>
                    Разрешаю однократную установку неподписанного пакета Redragon 2.0 на указанных ПК (
                    {confirm.count}) в течение 24 часов после проверки модели и SHA-256.
                  </span>
                </label>
              </>
            )}
            {reason && !m.busy && <p role="alert">{reason}</p>}
            <div className="policy-dialog-actions">
              <button className="secondary" disabled={m.busy} onClick={close}>
                Назад
              </button>
              <button
                disabled={!!reason || m.busy || !confirm.count || (confirm.ucal && approval !== confirm)}
                onClick={() => void apply()}
                aria-label={
                  confirm.ucal
                    ? 'Назначить Redragon 2.0'
                    : confirm.desk.transfer === 'exact' && confirm.recipients.some((r) => r.layout)
                      ? 'Применить с точной синхронизацией'
                      : 'Применить'
                }
              >
                {m.busy
                  ? 'Отправляем…'
                  : confirm.ucal
                    ? 'Назначить Redragon 2.0 · ' + confirm.count + ' ПК'
                    : confirm.desk.transfer === 'exact' && confirm.recipients.some((r) => r.layout)
                      ? 'Применить с точной синхронизацией'
                      : 'Применить · ' + confirm.count + ' ПК'}
              </button>
            </div>
          </>
        )}
        {history && (
          <div className="policy-history">
            <Feedback error={plans.error || layouts.error} />
            <h3>Браузеры, подсветка и клавиатура</h3>
            {!list.length && <small>Назначений пока нет</small>}
            {list.map((p) => (
              <article key={p.planId}>
                <div className="policy-title">
                  <b>{name(p.id)}</b>
                  <small>{date(p.created)}</small>
                </div>
                {p.steps.map((s) => {
                  const [, scope, mode] = s.kind.split('-'),
                    browser = scope === 'all' ? 'Все браузеры' : browsers.find(([key]) => key === scope)?.[1];
                  const job = stations.find((st) => st.id === p.id)?.jobs.find((j) => j.id === s.jobId);
                  const install = s.kind === commandId.UpdateKeyboardInstall;
                  return (
                    <div className="policy-step" key={s.kind}>
                      <span>
                        {install
                          ? 'Redragon 2.0 при обнаружении · 24 ч'
                          : (devices[s.kind] || browser) +
                            ' · ' +
                            (s.color || (mode === 'force' ? 'Инкогнито' : 'Обычный'))}
                      </span>
                      <small data-state={s.state}>
                        {job?.cancelRequested && s.state === 'delivered'
                          ? 'Отмена запрошена'
                          : stateLabel[s.state] || s.state}
                      </small>
                      {s.jobId && ['queued', 'delivered'].includes(s.state) && !job?.cancelRequested && (
                        <button
                          className="secondary"
                          disabled={m.busy}
                          onClick={() =>
                            cancel(
                              p.id,
                              '/agents/' + p.id + '/jobs/' + s.jobId + '/cancel?active=true',
                              {},
                              'Запросить отмену текущего задания',
                            )
                          }
                        >
                          Отменить задание
                        </button>
                      )}
                      {job?.result && (install || s.state !== 'completed') && <small>{job.result}</small>}
                    </div>
                  );
                })}
                {p.steps.some((s) => s.state === 'waiting') && (
                  <button
                    className="secondary"
                    disabled={m.busy}
                    onClick={() =>
                      cancel(
                        p.id,
                        '/station-policies/cancel',
                        { id: p.id, planId: p.planId, confirm: true },
                        'Отменить все ещё не переданные действия',
                      )
                    }
                  >
                    Отменить ожидающие
                  </button>
                )}
              </article>
            ))}
            <h3>Рабочий стол и обои</h3>
            {!tasks.length && <small>Заданий пока нет</small>}
            {tasks.map((t) => (
              <article className="policy-step" key={t.id}>
                <b>
                  {name(t.agentId)} ·{' '}
                  {t.kind === 'wallpaper-lock'
                    ? 'Фон блокировки'
                    : t.kind.startsWith('wallpaper')
                      ? 'Обои'
                      : t.kind.startsWith('capture')
                        ? 'Снятие эталона'
                        : t.kind.startsWith('repair')
                          ? 'Ремонт ярлыков'
                          : t.kind.startsWith('apply-content-exact')
                            ? transferTitle.exact
                            : 'Раскладка'}
                </b>
                <small data-state={t.state}>
                  {t.state === 'queued'
                    ? 'Отправляем'
                    : t.state === 'delivered'
                      ? 'Выполняется'
                      : stateLabel[t.state] || t.state}
                </small>
                {t.state === 'queued' && (
                  <button
                    className="secondary"
                    disabled={m.busy}
                    onClick={() =>
                      cancel(
                        t.agentId,
                        '/desktop/tasks/' + t.id + '/cancel',
                        { confirm: true, agentId: t.agentId },
                        'Убрать это задание из очереди',
                      )
                    }
                  >
                    Отменить
                  </button>
                )}
                {t.summary && <small>{t.summary}</small>}
              </article>
            ))}
          </div>
        )}
      </dialog>
    </div>
  );
}
