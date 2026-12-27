import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { modelProgressView, setupLabel, type AiModelProgress as Progress } from './LocalAi';
import { AiModelProgress } from './AiModelProgress';
import { useState } from 'react';
import { Bot, MessagesSquare, Play, Square } from 'lucide-react';
import { AdminAiChat } from './AdminAiPanel';
import { ActionLink, PanelCard } from '../../shared/ui/PanelCard';
import { FeatureSwitch, SelectField, choices } from '../../shared/ui/WorkspaceUi';
import { Feedback } from '../../shared/ui/AdminUi';
import { ApiError, writeAdmin } from '../../shared/api/api';
import { DataTable } from '../../shared/ui/DataTable';
import { StationModel } from '../../shared/stations/StationModel';
import './ai-controls.css';

interface Options {
  model: string;
  outputTokens: number;
  timeoutSeconds: number;
  style: string;
}
interface Settings {
  revision: number;
  enabled: boolean;
  configured: boolean;
  canChange: boolean;
  settings?: Options | null;
}
interface Catalog {
  state: string;
  models: string[];
}

export function AiSettingsPanel(props: PageProps) {
  const settings = useResource<Settings>('/diagnostics/ai-settings', props, timing.poll.job),
    mutation = useMutation(props);
  const [saved, setSaved] = useState<Settings | null>(null);
  const state = saved && settings.data && saved.revision > settings.data.revision ? saved : settings.data;
  const [model, choose] = useState(''),
    [limit, setLimit] = useState('');
  const catalog = useResource<Catalog>(
    state?.canChange && !state.enabled ? '/diagnostics/ai-models' : null,
    props,
    timing.poll.fleet,
  );
  if (!state || settings.error)
    return <PanelCard icon={Bot} title="Админский AI" description={settings.error || 'Чтение настроек…'} />;
  const owner = state.canChange,
    running = state.enabled,
    old = state.settings;
  const models = catalog.data?.models ?? [];
  const selected = running ? old?.model || '' : model || old?.model || models[0] || '';
  const selectedTokens = (!running && limit) || String(old?.outputTokens || 512);
  const tokens = [...new Set([128, 256, 384, 512, Number(selectedTokens)])].sort((a, b) => a - b);
  const ready = models.includes(selected) && !catalog.error;
  const fallback = running
    ? state.configured
      ? 'Выбор на сервере'
      : 'Модель не задана'
    : catalog.loading
      ? 'Поиск моделей…'
      : 'Нет доступных моделей';
  const choicesForModel = [...new Set([selected, ...models])].map((v) => ({
    value: v,
    label: v || fallback,
    disabled: !!v && !running && !models.includes(v),
  }));
  async function toggle() {
    if (!state || !owner || mutation.busy || (!running && !ready)) return;
    await mutation.run(async () => {
      try {
        const options = running
          ? undefined
          : {
              model: selected,
              outputTokens: Number(selectedTokens),
              timeoutSeconds: 45,
              style: old?.style || 'standard',
            };
        const next = await writeAdmin<Settings>('/diagnostics/ai-settings', props.session, {
          revision: state.revision,
          enabled: !running,
          confirm: true,
          settings: options,
        });
        setSaved(next);
        choose('');
        setLimit('');
      } catch (e) {
        if (e instanceof ApiError && e.status === 409)
          throw new Error('Настройки уже изменились. Проверьте текущий режим.');
        throw e;
      } finally {
        settings.refresh();
      }
    });
  }
  return (
    <div className="settings-stack ai-center">
      <PanelCard
        icon={Bot}
        className="ai-control"
        title="Админский AI"
        action={
          <span className="ai-status" data-on={running} role="status">
            {running ? 'Включён' : 'Остановлен'}
          </span>
        }
      >
        <Feedback error={mutation.error} />
        {owner ? (
          <div className="ai-launch">
            <SelectField
              label="Модель LM Studio"
              value={selected}
              disabled={running || mutation.busy || !models.length}
              onChange={choose}
              options={choicesForModel}
            />
            <SelectField
              label="Токенов на ответ"
              value={selectedTokens}
              disabled={running || mutation.busy}
              onChange={setLimit}
              options={tokens.map((n) => ({ value: String(n), label: String(n) }))}
            />
            <button
              className={running ? 'secondary ai-stop' : ''}
              disabled={mutation.busy || (!running && !ready)}
              onClick={() => void toggle()}
            >
              {running ? (
                <>
                  <Square size={15} />
                  Остановить
                </>
              ) : (
                <>
                  <Play size={15} />
                  Запустить
                </>
              )}
            </button>
          </div>
        ) : (
          <small>Режим и модель выбирает владелец клуба.</small>
        )}
        {owner && !running && !catalog.loading && !ready && (
          <p className="ai-help" role="status">
            {catalog.error ||
              (catalog.data?.state === 'busy'
                ? 'Модель занята. Список обновится автоматически.'
                : models.length
                  ? 'Сохранённая модель недоступна. Выберите другую.'
                  : 'Запустите локальный сервер LM Studio и загрузите модель. Список обновится автоматически.')}
          </p>
        )}
        {running && !state.configured && <p className="ai-help">Для выбора модели остановите помощника.</p>}
      </PanelCard>
      {running && state.configured && <AdminAiChat key={state.revision} {...props} />}
    </div>
  );
}

interface GuestStation {
  id: string;
  name: string;
  online: boolean;
  enabled: boolean;
  automatic: boolean;
  autoDownload: boolean;
  profile: { key: string; model: string; output: number; context: number };
  runtime?: string | null;
  runtimeProfile?: string | null;
  setupStage?: string;
  progress?: Progress | null;
  runtimeAt?: string | null;
  prepared?: boolean | null;
  paused?: boolean | null;
}
const profiles = choices([
  ['auto', 'Автоподбор'],
  ['economy', 'Qwen 2.5 · 1.5B · эко'],
  ['standard', 'Qwen 2.5 · 1.5B'],
  ['balanced', 'Qwen 2.5 · 3B'],
  ['enhanced', 'Qwen 2.5 · 7B'],
]);
const runtimeLabels: Record<string, string> = {
  loaded: 'Загружена',
  busy: 'Занята',
  unloaded: 'Не загружена',
  disabled: 'Остановлена',
};
function modelState(pc: GuestStation) {
  if (!pc.online) return 'Нет связи';
  if (!pc.enabled) return 'Выключена';
  if (pc.paused) return 'На паузе';
  if (pc.runtime === 'busy') { const current = modelProgressView(pc.progress, pc.runtimeAt); if (current) return current.label; }
  if (setupLabel(pc.setupStage)) return setupLabel(pc.setupStage);
  if (pc.runtime === 'unloaded' && pc.prepared === true) return 'Недавно проверена на диске · загрузка по запросу';
  if (pc.runtime === 'unloaded' && pc.prepared === false) return 'Базовая модель не подтверждена';
  if (pc.runtime === 'loaded' && pc.runtimeProfile === 'gaming') return 'Игровой режим';
  if (pc.runtime === 'loaded' && pc.runtimeProfile && pc.runtimeProfile !== pc.profile.key)
    return 'Другой профиль';
  return runtimeLabels[pc.runtime || ''] || 'Нет данных';
}
export function GuestAiStations(props: PageProps) {
  const fleet = useResource<GuestStation[]>('/guest-support/ai-stations', props, 7000),
    mutation = useMutation(props);
  const [filter, setFilter] = useState('all'),
    [search, setSearch] = useState('');
  const rows = [...(fleet.data ?? [])].sort((a, b) => a.name.localeCompare(b.name, 'ru', { numeric: true }));
  const visible = rows.filter(
    (pc) =>
      pc.name.toLowerCase().includes(search.trim().toLowerCase()) &&
      (filter === 'all' || (filter === 'enabled' ? pc.enabled : pc.online)),
  );
  const blocked = (pc: GuestStation) => mutation.busy || fleet.loading || !!fleet.error || !pc.online;
  async function change(pc: GuestStation, value: boolean | string) {
    if (blocked(pc)) return;
    if (
      value === false &&
      !(await askConfirm('Отключить помощника на ' + pc.name + '? Открытый сеанс гостя F5 завершится.'))
    )
      return;
    await mutation.run(async () => {
      if (typeof value === 'boolean') {
        await writeAdmin('/guest-support/config', props.session, {
          agentIds: [pc.id],
          confirmed: true,
          enabled: value,
        });
      } else {
        const body =
          value === 'auto'
            ? { confirm: true, automatic: true }
            : { confirm: true, profile: value, automatic: false };
        await writeAdmin('/guest-support/' + pc.id + '/ai-profile', props.session, body);
      }
      fleet.refresh();
    });
  }
  return (
    <PanelCard
      icon={MessagesSquare}
      title="Гостевой AI"
      className="ai-fleet"
      action={
        fleet.data && (
          <span className="ai-status" data-on={rows.some((p) => p.enabled)}>
            Включён на {rows.filter((p) => p.enabled).length} из {rows.length} ПК
          </span>
        )
      }
    >
      <div className="toolbar">
        <input
          type="search"
          aria-label="Поиск станции"
          placeholder="Найти ПК"
          value={search}
          onChange={(e) => setSearch(e.target.value)}
        />
        <SelectField
          label="Показать"
          value={filter}
          onChange={setFilter}
          options={choices([
            ['all', 'Все станции'],
            ['online', 'В сети'],
            ['enabled', 'С включённым AI'],
          ])}
        />
      </div>
      <Feedback error={fleet.error || mutation.error} />
      <DataTable
        key={filter + search}
        listOnly
        columns={['Станция', 'Модель', 'Контекст', 'Ответ', 'Состояние', 'Доступ', '']}
      >
        {visible.map((pc) => (
          <tr key={pc.id}>
            <td>
              <div className="ai-machine">
                <StationModel />
                <div>
                  <b>{pc.name}</b>
                  <small className={pc.online ? 'online' : 'muted'}>
                    {pc.online ? 'В сети' : 'Нет связи'}
                  </small>
                </div>
              </div>
            </td>
            <td>
              <select
                aria-label={'Модель на ' + pc.name}
                value={pc.automatic ? 'auto' : pc.profile.key}
                disabled={blocked(pc)}
                onChange={(e) => void change(pc, e.target.value)}
              >
                {profiles.map((o) => (
                  <option key={o.value} value={o.value}>
                    {o.label}
                  </option>
                ))}
              </select>
              {pc.automatic && (
                <small>{profiles.find((p) => p.value === pc.profile.key)?.label || pc.profile.model}</small>
              )}
              {pc.profile.key === 'enhanced' && !pc.autoDownload && pc.runtimeProfile !== 'enhanced' && (
                <small>7B требует установки на ПК</small>
              )}
            </td>
            <td>{pc.profile.context.toLocaleString('ru-RU')}</td>
            <td>{pc.profile.output} ток.</td>
            <td>
              <span className="ai-status" data-on={pc.online && pc.enabled && pc.runtime === 'loaded'}>
                {modelState(pc)}
              </span>
              {pc.online && pc.enabled && !pc.paused && pc.runtime === 'busy' && <AiModelProgress progress={pc.progress} at={pc.runtimeAt}/>}
            </td>
            <td>
              <FeatureSwitch
                label={'Гостевой AI на ' + pc.name}
                checked={pc.enabled}
                disabled={blocked(pc)}
                onChange={(v) => void change(pc, v)}
              />
            </td>
            <td>
              <ActionLink
                href={'#stations?pc=' + encodeURIComponent(pc.id) + '&tab=ai'}
                aria-label={'Настроить AI на ' + pc.name}
              >
                Права
              </ActionLink>
            </td>
          </tr>
        ))}
      </DataTable>
      {!visible.length && !fleet.error && (
        <p className="ai-empty" role="status">
          {fleet.loading ? 'Загружаем станции…' : 'Нет подходящих станций'}
        </p>
      )}
    </PanelCard>
  );
}
