import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { useState } from 'react';
import { Bot, Play, Square } from 'lucide-react';
import { AdminAiChat } from './AdminAiPanel';
import { PanelCard } from '../../shared/ui/PanelCard';
import { SelectField } from '../../shared/ui/WorkspaceUi';
import { Feedback } from '../../shared/ui/AdminUi';
import { ApiError, writeAdmin } from '../../shared/api/api';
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
