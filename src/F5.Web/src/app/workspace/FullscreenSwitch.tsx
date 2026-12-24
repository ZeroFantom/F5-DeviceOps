import { useState, useEffect } from 'react';
import { Maximize, Minimize } from 'lucide-react';

/** Keep the simple-mode toggle synchronized with browser controls and Escape. */
export function FullscreenSwitch() {
  const [active, setActive] = useState(!!document.fullscreenElement);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    const sync = () => {
      setActive(!!document.fullscreenElement);
      setFailed(false);
    };
    document.addEventListener('fullscreenchange', sync);
    return () => {
      document.removeEventListener('fullscreenchange', sync);
      if (document.fullscreenElement === document.documentElement)
        void document.exitFullscreen().catch(() => {});
    };
  }, []);
  if (!document.fullscreenEnabled) return null;
  async function toggle() {
    try {
      if (document.fullscreenElement) await document.exitFullscreen();
      else await document.documentElement.requestFullscreen();
    } catch {
      setFailed(true);
    }
  }
  return (
    <>
      <button
        type="button"
        className="secondary simple-expand"
        aria-label={active ? 'Выйти из полноэкранного режима' : 'На весь экран'}
        title={active ? 'Выйти из полноэкранного режима' : 'На весь экран'}
        aria-pressed={active}
        onClick={toggle}
      >
        {active ? <Minimize size={16} /> : <Maximize size={16} />}
        <span>{active ? 'Выйти из полноэкранного режима' : 'На весь экран'}</span>
      </button>
      {failed && <span role="alert">Браузер заблокировал полноэкранный режим.</span>}
    </>
  );
}
