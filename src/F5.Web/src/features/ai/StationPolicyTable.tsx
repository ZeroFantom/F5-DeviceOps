import { modelProgressView, setupLabel, type AiModelProgress as Progress } from './LocalAi';
import { AiModelProgress } from './AiModelProgress';
import { DataTable } from '../../shared/ui/DataTable';
import { StationModel } from '../../shared/stations/StationModel';
import { ActionLink } from '../../shared/ui/PanelCard';
import { FeatureSwitch, choices } from '../../shared/ui/WorkspaceUi';

export interface GuestStation {
  id: string;
  name: string;
  club?: string;
  online: boolean;
  enabled: boolean;
  accountsEnabled?: boolean;
  guestModeSupported?: boolean | null;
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
  if (pc.runtime === 'busy') {
    const current = modelProgressView(pc.progress, pc.runtimeAt);
    if (current) return current.label;
  }
  const stage = setupLabel(pc.setupStage);
  if (stage) return stage;
  if (pc.runtime === 'unloaded' && pc.prepared === true)
    return 'Недавно проверена на диске · загрузка по запросу';
  if (pc.runtime === 'unloaded' && pc.prepared === false) return 'Базовая модель не подтверждена';
  if (pc.runtime === 'loaded' && pc.runtimeProfile === 'gaming') return 'Игровой режим';
  if (pc.runtime === 'loaded' && pc.runtimeProfile && pc.runtimeProfile !== pc.profile.key)
    return 'Другой профиль';
  return runtimeLabels[pc.runtime || ''] || 'Нет данных';
}

function AccountStatus({ pc }: { pc: GuestStation }) {
  const supported = pc.guestModeSupported === true && typeof pc.accountsEnabled === 'boolean';
  return (
    <td>
      <span className="ai-status" data-on={pc.accountsEnabled === true}>
        {supported ? (pc.accountsEnabled ? 'Включены' : 'Выключены') : 'Недоступно'}
      </span>
      {pc.guestModeSupported !== true && (
        <small>
          {pc.guestModeSupported === false ? 'Не поддерживается на этой ОС' : 'ОС не подтверждена'}
        </small>
      )}
    </td>
  );
}

type ChangeModel = (pc: GuestStation, value: string) => void;

function ModelCells({
  pc,
  disabled,
  changeModel,
}: {
  pc: GuestStation;
  disabled: boolean;
  changeModel: ChangeModel;
}) {
  return (
    <>
      <td>
        <select
          aria-label={'Модель на ' + pc.name}
          value={pc.automatic ? 'auto' : pc.profile.key}
          disabled={disabled || !pc.online}
          onChange={(e) => void changeModel(pc, e.target.value)}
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
        {pc.online && pc.enabled && !pc.paused && pc.runtime === 'busy' && (
          <AiModelProgress progress={pc.progress} at={pc.runtimeAt} />
        )}
      </td>
    </>
  );
}

interface TableProps {
  guest: boolean;
  rows: GuestStation[];
  picked: string[];
  blocked: (pc: GuestStation) => boolean;
  toggle: (id: string, selected: boolean) => void;
  apply: (targets: GuestStation[], enabled: boolean) => void;
  changeModel: ChangeModel;
}

export function StationPolicyTable({ guest, rows, picked, blocked, toggle, apply, changeModel }: TableProps) {
  return (
    <DataTable
      listOnly
      columns={
        guest
          ? ['Станция', 'Гостевые аккаунты', 'Доступ', '']
          : ['Станция', 'Модель', 'Контекст', 'Ответ', 'Состояние', 'Доступ', '']
      }
    >
      {rows.map((pc) => (
        <tr key={pc.id}>
          <td>
            <div className="ai-machine">
              <input
                type="checkbox"
                aria-label={'Выбрать ' + pc.name}
                checked={picked.includes(pc.id)}
                disabled={blocked(pc)}
                onChange={(e) => toggle(pc.id, e.target.checked)}
              />
              <StationModel />
              <div>
                <b>{pc.name}</b>
                <small className={pc.online ? 'online' : 'muted'}>{pc.online ? 'В сети' : 'Нет связи'}</small>
              </div>
            </div>
          </td>

          {guest ? (
            <AccountStatus pc={pc} />
          ) : (
            <ModelCells pc={pc} disabled={blocked(pc)} changeModel={changeModel} />
          )}
          <td>
            <FeatureSwitch
              label={(guest ? 'Гостевые аккаунты' : 'Гостевой AI') + ' на ' + pc.name}
              checked={(guest ? pc.accountsEnabled : pc.enabled) === true}
              disabled={blocked(pc)}
              onChange={(v) => void apply([pc], v)}
            />
          </td>
          <td>
            {(!guest || pc.guestModeSupported === true) && (
              <ActionLink
                href={'#stations?pc=' + encodeURIComponent(pc.id) + '&tab=' + (guest ? 'guest' : 'ai')}
                aria-label={'Настроить ' + (guest ? 'гостевой режим' : 'AI') + ' на ' + pc.name}
              >
                Права
              </ActionLink>
            )}
          </td>
        </tr>
      ))}
    </DataTable>
  );
}
