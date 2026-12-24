import { createContext, useContext, useState, type ReactNode } from 'react';
import { Box, ChartSpline } from 'lucide-react';

const Mode = createContext({ depth: false, change: (_depth: boolean) => {} });
export const GroupedCharts = createContext(false);
export function ChartProvider({ children }: { children: ReactNode }) {
  const [depth, setDepth] = useState(() => {
    try {
      return localStorage.getItem('f5.charts.mode') === '3d';
    } catch {
      return false;
    }
  });
  function change(next: boolean) {
    setDepth(next);
    try {
      localStorage.setItem('f5.charts.mode', next ? '3d' : '2d');
    } catch {
      /* Storage is optional. */
    }
  }
  return <Mode.Provider value={{ depth, change }}>{children}</Mode.Provider>;
}
export function useDepth() {
  return useContext(Mode).depth;
}
export function ChartModeSwitch() {
  const { depth, change } = useContext(Mode);
  return (
    <div className="view-switch" role="group" aria-label="Вид графиков">
      <button type="button" className="secondary" aria-pressed={!depth} onClick={() => change(false)}>
        <ChartSpline size={16} />
        2D
      </button>
      <button type="button" className="secondary" aria-pressed={depth} onClick={() => change(true)}>
        <Box size={16} />
        3D
      </button>
    </div>
  );
}

export function Bar({ ratio, color = '#b49bff' }: { ratio: number; color?: string }) {
  const depth = useDepth(),
    end = Math.max(0, Math.min(1, ratio)) * 296;
  return (
    <svg
      width="100%"
      height={depth ? 12 : 8}
      className="meter-bar"
      viewBox="0 0 300 12"
      preserveAspectRatio="none"
      aria-hidden="true"
    >
      <rect x="0" y="3" width="300" height="9" rx="4" fill="#343a50" />
      <rect x="0" y="3" width={end} height="9" rx={depth ? 1 : 4} fill={color} />
      {depth && end > 0 && (
        <g>
          <path fill={color} d={'M0 3l4 -3h' + end + 'v9l-4 3V3Z'} />
          <path fill="white" opacity=".34" d={'M0 3l4 -3h' + end + 'l-4 3Z'} />
          <path fill="#13152a" opacity=".4" d={'M' + end + ' 3l4 -3v9l-4 3Z'} />
        </g>
      )}
    </svg>
  );
}
