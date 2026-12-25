import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { type Groups, type Station } from '../../shared/stations/types';
import { TargetScope } from '../../shared/stations/TargetScope';
import { StationSelect } from '../../shared/stations/TelemetryUi';
import { Feedback, StationPicker } from '../../shared/ui/AdminUi';
import { timing } from '../../config/runtime';
import '../stations/commands/batch.css';

/** A short single-PC path plus the same paginated selector, groups and ranges as the command screen. */
export function ScenarioTargets<T extends Station>({
  stations,
  selected,
  change,
  allowed,
  disabled,
  label,
  ...props
}: PageProps & {
  stations: T[];
  selected: string[];
  change: (ids: string[]) => void;
  allowed: (s: T) => boolean;
  disabled: boolean;
  label?: string;
}) {
  const groups = useResource<Groups>('/station-groups', props, timing.poll.fleet);
  const ordered = [...stations].sort((a, b) => a.name.localeCompare(b.name, 'ru', { numeric: true }));
  const chosen = ordered.filter((s) => selected.includes(s.id));
  const available = chosen.filter(allowed).length;
  return (
    <div className="scenario-recipients">
      <div className="toolbar">
        {label && (
          <StationSelect
            label={label}
            stations={ordered}
            value={selected.length === 1 ? selected[0] : ''}
            empty={selected.length > 1 ? 'Выбрано ПК · ' + selected.length : undefined}
            onChange={(id) => change(id ? [id] : [])}
            disabled={disabled}
            available={allowed}
          />
        )}
        <TargetScope
          stations={ordered}
          visible={ordered}
          groups={groups.error ? [] : groups.data?.groups || []}
          disabled={disabled}
          allowed={allowed}
          change={change}
          manage={() => {
            location.hash = 'stations?view=groups';
          }}
        />
      </div>
      <details className="compact-station-picker">
        <summary>
          <span>{selected.length > 1 ? 'Состав группы' : 'Выбор ПК'}</span>
          <small>
            {selected.length
              ? 'Готовы · ' + available + ' из ' + selected.length
              : 'Доступно · ' + ordered.filter(allowed).length}
          </small>
        </summary>
        <StationPicker
          stations={ordered}
          selected={selected}
          onChange={change}
          disabled={disabled}
          available={allowed}
        />
      </details>
      {selected.length > 1 && (
        <p className="selected-stations">
          {chosen
            .slice(0, 5)
            .map((s) => s.name)
            .join(' · ')}
          {chosen.length > 5 && ' и ещё ' + (chosen.length - 5)}
        </p>
      )}
      <Feedback
        error={groups.error ? 'Не удалось получить группы. Доступен выбор по номерам и списку.' : ''}
      />
    </div>
  );
}
