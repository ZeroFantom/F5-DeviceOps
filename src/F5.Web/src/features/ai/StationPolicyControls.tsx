import { SelectField, choices } from '../../shared/ui/WorkspaceUi';
import type { PolicyResult } from './GuestPolicyBatch';

export interface PolicySummary {
  rows: Record<string, string>;
  batches: PolicyResult[];
}
const resultLabels: Record<PolicyResult['state'], string> = {
  saved: 'Сохранено на сервере',
  rejected: 'Отклонено',
  unknown: 'Результат не подтверждён',
  'not-sent': 'Не отправлено',
};

export function StationPolicyResults({ result }: { result: PolicySummary }) {
  return (
    <div className="guest-policy-results" role="status">
      <strong>Результат сохранения политики</strong>
      {Object.entries(resultLabels).map(([key, label]) => {
        const ids = result.batches.filter((b) => b.state === key).flatMap((b) => b.ids);
        return (
          ids.length > 0 && (
            <details key={key}>
              <summary>
                {label}: {ids.length} ПК
              </summary>
              <small>{ids.map((id) => result.rows[id]).join(', ')}</small>
            </details>
          )
        );
      })}
      <small>
        Сохранение на сервере не подтверждает применение на Агенте. ПК без связи получат настройку после
        подключения.
      </small>
    </div>
  );
}

interface FilterProps {
  guest: boolean;
  search: string;
  setSearch: (value: string) => void;
  filter: string;
  setFilter: (value: string) => void;
}

export function StationPolicyFilters({ guest, search, setSearch, filter, setFilter }: FilterProps) {
  return (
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
          ['enabled', guest ? 'С гостевыми аккаунтами' : 'С включённым AI'],
        ])}
      />
    </div>
  );
}
interface SelectionProps {
  selected: number;
  available: number;
  picked: number;
  busy: boolean;
  ready: boolean;
  club?: string | null;
  pickAll: () => void;
  clear: () => void;
  onApply: (enabled: boolean) => void;
}

export function StationPolicySelection({
  selected,
  available,
  picked,
  busy,
  ready,
  club,
  pickAll,
  clear,
  onApply,
}: SelectionProps) {
  const cannotApply = busy || !ready || !selected || selected !== picked;
  return (
    <div className="guest-policy-bulk">
      <div>
        <strong>
          Выбрано ПК · {selected} из {available}
        </strong>
        <small>Выбор сохраняется в клубе{club ? ' «' + club + '»' : ''} при смене страницы и фильтров.</small>
      </div>
      <div className="guest-policy-actions">
        <button type="button" className="secondary" disabled={!ready || busy || !available} onClick={pickAll}>
          Выбрать все ПК клуба
        </button>
        <button type="button" className="secondary" disabled={busy || !picked} onClick={clear}>
          Снять выбор
        </button>
        <button type="button" disabled={cannotApply} onClick={() => onApply(true)}>
          Включить выбранные
        </button>
        <button type="button" className="secondary" disabled={cannotApply} onClick={() => onApply(false)}>
          Выключить выбранные
        </button>
      </div>
    </div>
  );
}
