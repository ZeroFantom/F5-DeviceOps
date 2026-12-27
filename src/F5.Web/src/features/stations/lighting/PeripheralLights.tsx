import { Keyboard, Mouse } from 'lucide-react';
import type { Pc } from '../types';
import { describeLight, readings, type LightRow } from './readings';
import './PeripheralLights.css';

const icons = { mouse: Mouse, keyboard: Keyboard };

function Swatch({ row }: { row: LightRow }) {
  const light = row.value;
  if (!light) return null;
  return (
    <svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true">
      {light.color ? (
        <circle cx="8" cy="8" r="7" fill={light.color} />
      ) : (
        <>
          <circle cx="8" cy="8" r="7" fill="#6fe0cc" />
          <path d="M8 1a7 7 0 0 1 6 10.6L8 8Z" fill="#b39bf9" />
          <path d="M14 11.6a7 7 0 0 1-12 0L8 8Z" fill="#ffb675" />
        </>
      )}
      <circle cx="8" cy="8" r="7" fill="none" stroke="currentColor" strokeOpacity=".5" />
      {light.historical && <circle cx="8" cy="8" r="3" fill="var(--panel, #171922)" />}
    </svg>
  );
}

/** Compact tile markers share the same source labels as the expanded PC card. */
export function LightMarkers({ lights }: { lights: LightRow[] }) {
  if (!lights.length) return null;
  return (
    <span className="peripheral-markers" aria-hidden="true">
      {lights.map((row) => {
        const Icon = icons[row.unit];
        return (
          <span key={row.unit} title={describeLight(row)}>
            <Icon size={15} />
            <Swatch row={row} />
          </span>
        );
      })}
    </span>
  );
}

export function PeripheralLights({ pc, fresh }: { pc: Pc; fresh: boolean }) {
  return (
    <div className="peripheral-lights" role="group" aria-label="Подсветка мыши и клавиатуры">
      {readings(pc, fresh).map((row) => {
        const Icon = icons[row.unit];
        return (
          <div className="peripheral-light" key={row.unit} data-unit={row.unit}>
            <Icon size={20} aria-hidden />
            <div>
              <span>
                <strong>{row.label}</strong>
                <Swatch row={row} />
                {row.value && <b>{row.value.color ?? 'Разные цвета'}</b>}
              </span>
              <small>{row.value?.detail ?? row.reason}</small>
            </div>
          </div>
        );
      })}
    </div>
  );
}
