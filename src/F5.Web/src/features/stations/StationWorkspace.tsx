import { GuestInternetRule } from '../network/GuestInternetRule';
import type { Pc } from './types';
import { StationCheckup } from './checkup/StationCheckup';
import { PeripheralLights } from './lighting/PeripheralLights';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { modelProgressView, setupActive, setupLabel, type AiModelProgress as Progress } from '../ai/LocalAi';
import { AiModelProgress } from '../ai/AiModelProgress';
import {
  Bot,
  Users,
  MessageCircle,
  Network,
  AppWindow,
  Monitor,
  Mouse,
  ScanSearch,
  SlidersHorizontal,
  Cpu,
  Globe,
} from 'lucide-react';
import { PanelCard } from '../../shared/ui/PanelCard';
import { WorkspaceTabs, WorkspaceTabPanel } from '../../shared/ui/WorkspaceUi';
import { ChartDeck } from '../../shared/charts/Timeline';
import { SelectField, choices, FeatureSwitch, NavAction } from '../../shared/ui/WorkspaceUi';
import { useState } from 'react';
import { Metrics, Trend, number, bytes, date } from '../../shared/stations/TelemetryUi';
import { Feedback } from '../../shared/ui/AdminUi';
import { writeAdmin } from '../../shared/api/api';
import { linuxMode } from '../../shared/stations/LinuxStation';

export const stationFromHash = () => new URLSearchParams(location.hash.split('?')[1] || '').get('pc') || '';
interface StationDetails extends Station {
  lastSeen?: string | null;
  serviceLastSeen?: string | null;
  serviceVersion?: string | null;
}
interface Hardware {
  latest: {
    at: string;
    sample: {
      cpu: string | null;
      cpuLoad: number | null;
      cpuTemperature: number | null;
      ramTotal: number | null;
      ramFree: number | null;
      gpus: {
        name: string;
        load: number | null;
        temperature: number | null;
        usedMiB: number | null;
        totalMiB: number | null;
      }[];
      volumes: { name: string; free: number; total: number }[];
    };
  } | null;
  history: {
    at: string;
    cpuLoad: number | null;
    ramLoad: number | null;
    gpuLoad: number | null;
    cpuTemperature: number | null;
    gpuTemperature: number | null;
    healthScore: number | null;
  }[];
}
interface Traffic {
  latest: {
    at: string;
    sample: { downloadMbps: number | null; uploadMbps: number | null; localIps: string[] };
  } | null;
  history: { at: string; downloadMbps: number | null; uploadMbps: number | null }[];
}
const latestNumber = (values: (number | null | undefined)[]) => {
  const v = values.filter((x): x is number => typeof x === 'number' && Number.isFinite(x));
  return v.length ? Math.max(...v) : null;
};
export function StationOverview({ pc, fresh, ...props }: PageProps & { pc: Pc; fresh: boolean }) {
  const hardware = useResource<Hardware>(
      '/agents/' + encodeURIComponent(pc.id) + '/hardware',
      props,
      timing.poll.job,
    ),
    traffic = useResource<Traffic>('/network-traffic/' + encodeURIComponent(pc.id), props, timing.poll.job);
  const h = hardware.data,
    t = traffic.data,
    s = h?.latest?.sample;
  const recent = (at: string | undefined) => {
    const age = Date.now() - Date.parse(at || '');
    return Number.isFinite(age) && age >= -30000 && age <= 180000;
  };
  const hardwareFresh = !hardware.error && recent(h?.latest?.at),
    networkFresh = !traffic.error && recent(t?.latest?.at);
  const current = hardwareFresh ? s : undefined,
    network = networkFresh ? t?.latest?.sample : undefined;
  const ram =
    current?.ramTotal && current.ramFree != null
      ? (100 * (current.ramTotal - current.ramFree)) / current.ramTotal
      : null;
  const [period, setPeriod] = useState(60);
  const [checking, setChecking] = useState(false);
  const cutoff = Date.now() - period * 60000,
    history = (h?.history || []).filter((p) => Date.parse(p.at) >= cutoff),
    net = (t?.history || []).filter((p) => Date.parse(p.at) >= cutoff);
  return (
    <div className="settings-stack pc-overview">
      {' '}
      <section className="pc-signal-path" aria-label="Связь компонентов">
        <div className="pc-signal-origin">
          <span aria-hidden="true">F5</span>
          <div>
            <h3>Контур связи</h3>
            <small>{fresh ? 'Текущий отчёт сервера' : 'Нет свежего отчёта'}</small>
            {!linuxMode(pc) && (
              <button type="button" className="secondary station-check-toggle" aria-expanded={checking}
                onClick={() => setChecking((open) => !open)}>
                <ScanSearch size={16} aria-hidden /> {checking ? 'Свернуть отчёт' : 'Проверить станцию'}
              </button>
            )}
          </div>
        </div>
        <div className="pc-signal-branches">
          {[
            { name: 'Agent', online: pc.online, seen: pc.lastSeen, detail: 'Рабочий сеанс' },
            ...(!linuxMode(pc) ? [{ name: 'Service', online: pc.serviceOnline, seen: pc.serviceLastSeen, detail: 'Системная служба' }] : []),
          ].map(component => <div key={component.name} className="pc-signal-node" data-link={fresh ? component.online ? 'up' : 'down' : 'unknown'}>
            <div className="pc-signal-node-title"><i aria-hidden="true"/><strong>{component.name}</strong><b>{fresh ? component.online ? 'На связи' : 'Нет связи' : 'Нет данных'}</b></div>
            <small>{component.detail} · {component.seen ? date(component.seen) : 'Не наблюдался'}</small>
          </div>)}
        </div>
      </section>
      {checking && !linuxMode(pc) && <StationCheckup {...props} pc={pc} fresh={fresh} />}
      {!linuxMode(pc) && <PeripheralLights pc={pc} fresh={fresh} />}
      {fresh && !pc.online && pc.serviceOnline && (
        <div className="station-advice">
          <strong>ПК подключён частично</strong>
          <p>
            Служба передаёт телеметрию, но настольный агент ещё не подтвердил heartbeat. Системные команды
            доступны по готовности службы; интерактивные команды требуют агента в сеансе Windows.
          </p>
        </div>
      )}
      <Feedback error={hardware.error || traffic.error} />
      <Metrics
        items={[
          {
            label: 'CPU',
            value: number(current?.cpuLoad, '%'),
            detail: number(current?.cpuTemperature, ' °C'),
          },
          { label: 'RAM', value: number(ram, '%'), detail: bytes(current?.ramTotal) },
          {
            label: 'GPU',
            value: number(latestNumber(current?.gpus.map((g) => g.load) || []), '%'),
            detail: number(latestNumber(current?.gpus.map((g) => g.temperature) || []), ' °C'),
          },
          {
            label: 'Сеть',
            value: number(network?.downloadMbps, ' Мбит/с'),
            detail: 'Отдача ' + number(network?.uploadMbps, ' Мбит/с'),
          },
        ]}
      />
      <div className="section-heading">
        <div>
          <h3>История измерений</h3>
          <p>Последняя телеметрия: {date(h?.latest?.at)}</p>
        </div>
        <div className="toolbar" role="group" aria-label="Период графиков">
          {[
            [15, '15 мин'],
            [60, '1 час'],
            [360, '6 часов'],
            [1440, '24 часа'],
          ].map(([n, l]) => (
            <button
              type="button"
              className={'secondary ' + (period === n ? 'period-active' : '')}
              key={n}
              aria-pressed={period === n}
              onClick={() => setPeriod(Number(n))}
            >
              {l}
            </button>
          ))}
        </div>
      </div>
      <ChartDeck key={period}>
        <Trend
          title="Процессор · загрузка, %"
          points={history}
          max={100}
          series={[{ label: 'CPU', read: (p) => p.cpuLoad }]}
        />
        <Trend
          title="Оперативная память · %"
          points={history}
          max={100}
          series={[{ label: 'RAM', read: (p) => p.ramLoad }]}
        />
        <Trend
          title="Видеокарта · загрузка, %"
          points={history}
          max={100}
          series={[{ label: 'GPU', read: (p) => p.gpuLoad }]}
        />
        <Trend
          title="Температуры · °C"
          points={history}
          series={[
            { label: 'CPU', read: (p) => p.cpuTemperature },
            { label: 'GPU', read: (p) => p.gpuTemperature },
          ]}
        />
        <Trend
          title="Сеть · Мбит/с"
          points={net}
          series={[
            { label: 'Приём', read: (p) => p.downloadMbps },
            { label: 'Отдача', read: (p) => p.uploadMbps },
          ]}
        />
        <Trend
          title="Оценка состояния · %"
          points={history}
          max={100}
          series={[{ label: 'Состояние', read: (p) => p.healthScore }]}
        />
      </ChartDeck>
      <details>
        <summary>Состояние и комплектующие</summary>{' '}
        <div className="telemetry-freshness">
          <span>
            Оборудование:{' '}
            {hardwareFresh
              ? 'Свежий замер'
              : h?.latest
                ? 'Последний замер устарел или недоступен'
                : 'Нет замера'}{' '}
            · {date(h?.latest?.at)}
          </span>
          <span>
            Сеть:{' '}
            {networkFresh
              ? 'Свежий замер'
              : t?.latest
                ? 'Последний замер устарел или недоступен'
                : 'Нет замера'}{' '}
            · {date(t?.latest?.at)}
          </span>
        </div>
        <div className="settings-columns">
          <article className="settings-card">
            <h3>Комплектующие</h3>
            {s && !hardwareFresh && <small>Последний известный снимок, не текущие измерения.</small>}
            <p>{s?.cpu || 'CPU: нет данных'}</p>
            {s?.gpus.map((g, i) => (
              <p key={i}>
                {g.name} · VRAM {number(g.usedMiB)} / {number(g.totalMiB)} МиБ
              </p>
            ))}
            <NavAction to={'#hardware?pc=' + encodeURIComponent(pc.id)}>Подробный мониторинг ПК</NavAction>
          </article>
          <article className="settings-card">
            <h3>Накопители и сеть</h3>
            {(!hardwareFresh || !networkFresh) && <small>Сохранённые данные могут быть устаревшими.</small>}
            {s?.volumes.map((v) => (
              <div key={v.name} className="rank-row">
                <div>
                  <strong>{v.name}</strong>
                  <span>{bytes(v.free)} свободно</span>
                </div>
                {v.total > 0 && (
                  <progress value={Math.max(0, Math.min(v.total, v.total - v.free))} max={v.total} />
                )}
              </div>
            ))}
            <p>IP: {t?.latest?.sample.localIps?.join(' · ') || '—'}</p>
            <NavAction to={'#traffic?pc=' + encodeURIComponent(pc.id)}>Детальная статистика сети</NavAction>
          </article>
        </div>
      </details>
    </div>
  );
}
interface GuestConfig {
  enabled: boolean;
  accountsEnabled?: boolean | null;
  desktopWidget?: boolean;
  networkTools: boolean;
  uiAutomation: boolean;
  displayChanges: boolean;
  peripheralChanges: boolean;
  windowExploration: boolean;
}
interface Profile {
  key: string;
  model: string;
  context: number;
  input: number;
  output: number;
}
function runtimeLabel(runtime: AiView['runtime']) {
  if (!runtime) return 'Нет свежего отчёта AI';
  if (runtime.paused) return 'AI на паузе';
  if (runtime.state === 'busy') { const current = modelProgressView(runtime.progress, runtime.at); if (current) return current.label; }
  if (setupLabel(runtime.setupStage)) return setupLabel(runtime.setupStage);
  if (runtime.state === 'unloaded' && runtime.prepared === true) return 'Модель недавно проверена на диске · загрузка по запросу';
  if (runtime.state === 'unloaded' && runtime.prepared === false) return 'Базовая модель на диске не подтверждена';
  const states: Record<string, string> = {
    loaded: 'Модель загружена',
    unloaded: 'Модель не загружена',
    busy: 'Модель занята',
    disabled: 'AI выключен на станции',
  };
  const issues: Record<string, string> = {
    'cli-missing': 'Не найден lms.exe. Ожидается безопасное окно подготовки: обычный разблокированный рабочий стол Windows без игр и активных заданий.',
    'profile-unknown': 'Модель загружена, профиль не подтверждён.',
    timeout: 'LM Studio не ответила за 5 секунд.',
    'invalid-response': 'Не удалось прочитать список моделей LM Studio.',
    'probe-failed': 'Не удалось проверить LM Studio. Агент повторит проверку.',
  };
  return (
    states[runtime.state] ||
    issues[runtime.probeIssue || ''] ||
    'Статус модели не подтверждён. Агент не передал причину.'
  );
}
interface AiView {
  state: { profile: Profile; automatic: boolean; autoDownload: boolean };
  recommendation: { profile: Profile | null; reason: string; samples: number };
  runtime: {
    at: string;
    state: string;
    probeIssue?: string;
    setupStage?: string;
    progress?: Progress | null;
    prepared?: boolean | null;
    paused?: boolean | null;
    profile?: string;
    last?: { durationMs: number; completionTokens: number | null };
  } | null;
  history?: { at: string; durationMs: number; completionTokens: number | null }[];
}
const features = [
  [
    'desktopWidget',
    'desktop-widget',
    'Виджет на рабочем столе',
    'Круглая кнопка чата. Если её скрыть, чат останется в Агенте.',
    'enabled',
    MessageCircle,
  ],
  [
    'uiAutomation',
    'ui-automation',
    'Гостевые сценарии',
    'Действия в окнах с согласия гостя.',
    'enabled',
    AppWindow,
  ],
  [
    'displayChanges',
    'display-changes',
    'Настройки экрана',
    'Изменение поддерживаемых параметров дисплея.',
    'uiAutomation',
    Monitor,
  ],
  [
    'peripheralChanges',
    'peripheral-changes',
    'Периферия',
    'Настройка мыши и других устройств.',
    'uiAutomation',
    Mouse,
  ],
  [
    'windowExploration',
    'window-exploration',
    'Окна и браузер',
    'FlaUI и ChromeDriver. Помощник предлагает переходы в приложениях и ссылки в отдельном Chrome. Каждый шаг требует подтверждения.',
    'uiAutomation',
    ScanSearch,
  ],
] as const;
const aiSections = [
  ['access', 'Разрешения', SlidersHorizontal],
  ['model', 'Модель и ресурсы', Cpu],
  ['request', 'Запрос гостю', Globe],
] as const;
function useStationGuestPolicy(pc: StationDetails, props: PageProps) {
  const linux = !!linuxMode(pc), path = '/guest-support/' + encodeURIComponent(pc.id);
  const guest = useResource<GuestConfig>(path, props, timing.poll.operations),
    m = useMutation(props);
  const g = guest.data ? { desktopWidget: true, ...guest.data } : null;
  async function change(endpoint: string, enabled: boolean, title: string) {
    const warning = endpoint === 'accounts' && !enabled ? ' Открытый сеанс гостя F5 завершится.' : '';
    if (
      !(await askConfirm(
        (enabled ? 'Включить' : 'Выключить') + ' «' + title + '» на ' + pc.name + '?' + warning,
      ))
    )
      return;
    await m.run(async () => {
      await writeAdmin('/guest-support/' + endpoint, props.session, {
        agentIds: [pc.id],
        enabled,
        confirmed: true,
      });
      guest.refresh();
      m.setNotice(
        !pc.online
          ? 'Настройка сохранена. Агент получит её после подключения.'
          : endpoint === 'config' && enabled && !linux
            ? 'AI включён. Подготовка локальной модели выполняется автоматически.'
            : 'Настройка сохранена.',
      );
    });
  }
  const locked = m.busy || !!guest.error || guest.loading;
  return { guest, g, m, locked, change };
}

/** Guest profiles and network access are distinct from the optional AI assistant. */
export function StationGuestMode({ pc, ...props }: PageProps & { pc: StationDetails }) {
  const { guest, g, m, locked, change } = useStationGuestPolicy(pc, props);
  const networkAllowed = g && (g.enabled || g.accountsEnabled === true);
  return (
    <div className="settings-stack station-guest-mode">
      <PanelCard icon={Users} title={'Гостевой режим · ' + pc.name}
        description="Доступ к профилям игроков и игровым функциям не зависит от ИИ.">
        {!pc.online && <p>Агент не в сети. Изменения вступят в силу при подключении.</p>}
        <Feedback error={guest.error || m.error} notice={m.notice} />
        {!g && !guest.error && <p role="status">Чтение настроек…</p>}
        {g && (
          <div className="permission-grid">
            <article className="settings-card permission" data-on={g.accountsEnabled === true}>
              <span className="surface-icon"><Users size={19} aria-hidden="true" /></span>
              <div>
                <strong>Гостевые аккаунты</strong>
                <p>Вход в профиль F5 и игровые функции. При выключении текущий сеанс гостя F5 завершится.</p>
                {g.accountsEnabled == null && <small>Состояние гостевых аккаунтов не подтверждено.</small>}
              </div>
              <FeatureSwitch label="Гостевые аккаунты"
                checked={g.accountsEnabled === true} disabled={locked || g.accountsEnabled == null}
                onChange={(v) => void change('accounts', v, 'Гостевые аккаунты')} />
            </article>
            <article className="settings-card permission" data-on={g.networkTools}>
              <span className="surface-icon"><Network size={19} aria-hidden="true" /></span>
              <div>
                <strong>Сетевая диагностика</strong>
                <p>Запуск Zapret или Zapret + WARP на этом ПК.</p>
                {!networkAllowed && <small>Сначала включите гостевые аккаунты или гостевой AI.</small>}
              </div>
              <FeatureSwitch label="Сетевая диагностика" checked={g.networkTools}
                disabled={locked || !networkAllowed}
                onChange={(v) => void change('network', v, 'Сетевые подключения для гостей')} />
            </article>
          </div>
        )}
        {g && (
          <GuestInternetRule {...props} club={pc.club} locked={locked}
            station={{ id: pc.id, name: pc.name, accounts: g.accountsEnabled === true, network: g.networkTools }} />
        )}
      </PanelCard>
    </div>
  );
}

export function StationFeatures({ pc, ...props }: PageProps & { pc: StationDetails }) {
  const linux = !!linuxMode(pc),
    path = '/guest-support/' + encodeURIComponent(pc.id);
  const options = linux
    ? features.filter(([name]) => name === 'uiAutomation' || name === 'windowExploration')
    : features;
  const [tab, setTab] = useState<(typeof aiSections)[number][0]>('access');
  const remote = useResource<{ sessionId: string | null; request: { id: string; state: string } | null }>(
      tab === 'request' ? path + '/browser-request' : null,
      props,
      timing.poll.job,
    ),
    [browserKind, setBrowserKind] = useState('open_page'),
    [browserValue, setBrowserValue] = useState('');
  const { guest, g, m, locked, change } = useStationGuestPolicy(pc, props);
  const ai = useResource<AiView>(tab === 'model' ? path + '/ai-profile' : null, props, timing.poll.job),
    a = ai.data;
  async function aiChange(body: object) {
    await m.run(async () => {
      await writeAdmin(path + '/ai-profile', props.session, { confirm: true, ...body });
      ai.refresh();
      m.setNotice('Профиль AI сохранён.');
    });
  }
  return (
    <div className="settings-stack guest-ai">
      <PanelCard
        icon={Bot}
        title={'Гостевой AI · ' + pc.name}
        className="ai-control"
        description={
          pc.online
            ? linux
              ? 'Для чата гость входит в профиль F5 в окне агента.'
              : 'Чат доступен гостю после входа и администратору после ввода PIN.'
            : 'Агент не в сети. Изменения вступят в силу при подключении.'
        }
        action={
          g && (
            <FeatureSwitch
              label="Гостевой AI"
              checked={g.enabled}
              disabled={locked}
              onChange={(v) => void change('config', v, 'Гостевой AI')}
            />
          )
        }
      >
        {!linux && <small>Аккаунты и сетевая диагностика настраиваются в разделе «Гостевой режим».</small>}
        <Feedback error={guest.error || m.error} notice={m.notice} />
        {!g && !guest.error && <p role="status">Чтение настроек…</p>}
        {g && !g.enabled && (
          <p>
            {linux
              ? 'Включите гостевой AI, чтобы настроить разрешения.'
              : 'Включите гостевой AI, чтобы настроить виджет и разрешения.'}
          </p>
        )}
      </PanelCard>
      {g?.enabled && (
        <div className="policy-workspace">
          <WorkspaceTabs
            id="guest-ai"
            label="Настройки гостевого AI"
            tabs={linux ? aiSections.slice(0, 2) : aiSections}
            value={tab}
            onChange={setTab}
          />
          <WorkspaceTabPanel id="guest-ai" value={tab}>
            {tab === 'access' && (
              <div className="permission-grid">
                {options.map(([field, endpoint, title, description, parent, Icon]) => (
                  <article key={field} className="settings-card permission" data-on={g[field]}>
                    <span className="surface-icon">
                      <Icon size={19} aria-hidden="true" />
                    </span>
                    <div>
                      <strong>{title}</strong>
                      <p>
                        {!g[parent]
                          ? 'Сначала включите гостевые сценарии.'
                          : linux && field === 'windowExploration'
                            ? 'Просмотр элементов приложения и каждый переход требуют подтверждения гостя.'
                            : description}
                      </p>
                    </div>
                    <FeatureSwitch
                      label={title}
                      checked={g[field]}
                      disabled={locked || !g[parent]}
                      onChange={(v) => void change(endpoint, v, title)}
                    />
                  </article>
                ))}
              </div>
            )}
            {tab === 'model' && (
              <>
                <Feedback error={ai.error} />
                {ai.loading && !a && <p>Чтение профиля…</p>}
                {a && linux && (
                  <section className="settings-card settings-form">
                    <h3>Модель AI · Linux</h3>
                    <p>
                      Для локальных ответов запустите LM Studio на 127.0.0.1:1234 и загрузите модель вручную.
                      Если клуб разрешил общий пул AI, гость может выбрать его в чате.
                    </p>
                    <SelectField
                      label="Профиль модели"
                      value={a.state.profile.key}
                      onChange={(profile) => void aiChange({ profile, automatic: false })}
                      disabled={locked || !!ai.error || ai.loading}
                      options={choices([
                        ['economy', 'Qwen 2.5 · 1.5B · эко'],
                        ['standard', 'Qwen 2.5 · 1.5B'],
                        ['balanced', 'Qwen 2.5 · 3B'],
                        ['enhanced', 'Qwen 2.5 · 7B'],
                      ])}
                    />
                  </section>
                )}
                {a && !linux && (
                  <section className="settings-card ai-profile-card">
                    <div className="section-heading">
                      <div>
                        <h3>Ресурсы и модель AI</h3>
                        <p>
                          {a.state.profile.model} · профиль {a.state.profile.key}
                        </p>
                      </div>
                      <span
                        role="status"
                        className="ai-runtime"
                        data-state={
                          !g.enabled ? 'disabled' : !pc.online ? 'unknown' : a.runtime?.paused ? 'waiting' :
                          (a.runtime?.state === 'busy' && modelProgressView(a.runtime.progress, a.runtime.at)) || setupActive(a.runtime?.setupStage)
                            ? 'pending'
                            : a.runtime?.setupStage
                              ? 'warning'
                              : a.runtime?.probeIssue === 'cli-missing'
                                ? 'waiting'
                                : a.runtime?.state
                        }
                      >
                        {!g.enabled ? 'AI выключен на станции' : !pc.online ? 'Нет связи' : runtimeLabel(a.runtime)}
                      </span>
                    </div>
                    {g.enabled && pc.online && !a.runtime?.paused && a.runtime?.state === 'busy' && <AiModelProgress progress={a.runtime.progress} at={a.runtime.at}/>}
                    <Metrics
                      items={[
                        { label: 'Контекст', value: String(a.state.profile.context) },
                        { label: 'Вход', value: String(a.state.profile.input) },
                        { label: 'Ответ', value: String(a.state.profile.output) },
                        {
                          label: 'Последний ответ',
                          value: number(
                            a.runtime?.last?.durationMs != null ? a.runtime.last.durationMs / 1000 : null,
                            ' с',
                          ),
                        },
                      ]}
                    />
                    <div className="feature-grid">
                      <article className="feature-card">
                        <div className="feature-text">
                          <strong>Автоподбор профиля</strong>
                          <p>Учитывает доступную RAM, VRAM и историю нагрузки.</p>
                        </div>
                        <FeatureSwitch
                          label="Автоподбор профиля"
                          checked={a.state.automatic}
                          disabled={locked || !!ai.error || ai.loading}
                          onChange={(v) => void aiChange({ automatic: v })}
                        />
                      </article>
                      <article className="feature-card">
                        <div className="feature-text">
                          <strong>Автозагрузка расширенной модели</strong>
                          <p>Только при включённом гостевом помощнике и подходящем профиле.</p>
                        </div>
                        <FeatureSwitch
                          label="Автозагрузка расширенной модели"
                          checked={a.state.autoDownload}
                          disabled={locked || !!ai.error || ai.loading || !g?.enabled}
                          onChange={(v) => void aiChange({ autoDownload: v })}
                        />
                      </article>
                    </div>
                    <p>{a.recommendation.reason}</p>
                    {a.recommendation.profile && a.recommendation.profile.key !== a.state.profile.key && (
                      <button
                        className="secondary"
                        disabled={locked || !!ai.error || ai.loading}
                        onClick={() => void aiChange({ expected: a.recommendation.profile!.key })}
                      >
                        Применить рекомендованный профиль {a.recommendation.profile.key}
                      </button>
                    )}
                    <Trend
                      title="Время ответа AI · секунды"
                      points={a.history || []}
                      series={[{ label: 'Время', read: (p) => p.durationMs / 1000 }]}
                    />
                  </section>
                )}
              </>
            )}
            {tab === 'request' && (
              <section className="settings-card settings-form">
                <h3>Запрос AI-поддержке гостя</h3>
                <p>
                  Команда только текущему гостевому сеансу. Гость должен открыть чат и подтвердить действие.
                  Пилот Selenium требует локальной подготовки ChromeDriver и разрешённых гостевых сценариев.
                  Запрос не означает, что браузер уже открылся.
                </p>
                <SelectField
                  label="Действие"
                  value={browserKind}
                  onChange={(v) => {
                    setBrowserKind(v);
                    setBrowserValue('');
                  }}
                  disabled={m.busy}
                  options={choices([
                    ['open_browser', 'Открыть браузер'],
                    ['open_page', 'Открыть HTTPS-сайт'],
                    ['browser_search', 'Поиск в интернете'],
                    ['browser_wiki_search', 'Поиск в Википедии (пилот Selenium)'],
                    ['browser_wiki_sections', 'Показать разделы статьи'],
                    ['browser_wiki_section', 'Открыть конкретный раздел статьи'],
                  ])}
                />
                {browserKind !== 'open_browser' && (
                  <label>
                    {browserKind === 'browser_wiki_section'
                      ? 'HTTPS-адрес статьи | точное название раздела'
                      : browserKind === 'open_page' || browserKind === 'browser_wiki_sections'
                        ? 'HTTPS-адрес'
                        : 'Поисковый запрос'}
                    <input
                      value={browserValue}
                      maxLength={
                        browserKind === 'browser_wiki_section'
                          ? 664
                          : browserKind === 'open_page' || browserKind === 'browser_wiki_sections'
                            ? 500
                            : 160
                      }
                      onChange={(e) => setBrowserValue(e.target.value)}
                    />
                  </label>
                )}
                <button
                  disabled={
                    locked ||
                    !pc.online ||
                    (browserKind.startsWith('browser_wiki_') && !g.uiAutomation) ||
                    !g?.enabled ||
                    !!remote.error ||
                    !remote.data?.sessionId ||
                    ['queued', 'offered', 'approved'].includes(remote.data?.request?.state || '') ||
                    (browserKind !== 'open_browser' && !browserValue.trim())
                  }
                  onClick={async () => {
                    const sessionId = remote.data?.sessionId;
                    if (
                      !sessionId ||
                      !(await askConfirm('Предложить действие текущему гостю на ' + pc.name + '?'))
                    )
                      return;
                    void m.run(async () => {
                      await writeAdmin(path + '/browser-request', props.session, {
                        sessionId,
                        kind: browserKind,
                        value: browserKind === 'open_browser' ? null : browserValue.trim(),
                        confirm: true,
                      });
                      setBrowserValue('');
                      remote.refresh();
                      m.setNotice('Запрос поставлен в очередь до подтверждения гостем.');
                    });
                  }}
                >
                  Отправить запрос AI
                </button>
                <p role="status">
                  {remote.error
                    ? 'Статус недоступен'
                    : !remote.data?.sessionId
                      ? 'Нет текущего гостевого сеанса'
                      : (
                          {
                            queued: 'Ожидает открытия чата',
                            offered: 'Ожидает согласия гостя',
                            approved: 'Согласие получено',
                            requested: 'Запуск передан браузеру',
                            completed: 'Выполнено локально (без передачи текста сайта)',
                            failed: 'Запуск не подтверждён',
                            declined: 'Отклонено',
                            expired: 'Срок истёк; исполнение не подтверждено',
                          } as Record<string, string>
                        )[remote.data.request?.state || ''] || 'Нет запроса'}
                </p>
              </section>
            )}
          </WorkspaceTabPanel>
        </div>
      )}
    </div>
  );
}
