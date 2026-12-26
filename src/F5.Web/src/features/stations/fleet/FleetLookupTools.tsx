import { useRef, useState } from 'react';
import { Gamepad2, Monitor, X } from 'lucide-react';
import type { PageProps } from '../../../shared/hooks/useResource';
import { SeatPreferencesPanel } from '../../hardware/SeatPreferencesPanel';
import { FleetGamesLookup } from '../software/FleetGamesLookup';
import './fleet-viewport.css';

type Tool = 'seat' | 'games';
export function FleetLookupTools(props: PageProps) {
  const dialog = useRef<HTMLDialogElement>(null);
  const trigger = useRef<HTMLButtonElement | null>(null);
  const [tool, setTool] = useState<Tool | null>(null);
  function open(next: Tool, button: HTMLButtonElement) {
    trigger.current = button;
    setTool(next);
    dialog.current?.showModal();
  }
  function close() {
    setTool(null);
    dialog.current?.close();
  }
  function station(id: string, software = false) {
    close();
    location.hash = 'stations?' + new URLSearchParams({ pc: id, ...(software ? {tab:'software'} : {}) }).toString();
  }
  return <>
    <div className="fleet-lookup-tools" role="group" aria-label="Поиск по парку">
      <button type="button" className="secondary" aria-haspopup="dialog" onClick={e=>open('seat',e.currentTarget)}><Monitor size={16} aria-hidden />Подбор места</button>
      <button type="button" className="secondary" aria-haspopup="dialog" onClick={e=>open('games',e.currentTarget)}><Gamepad2 size={16} aria-hidden />Найти игру на ПК</button>
    </div>
    <dialog ref={dialog} className="fleet-lookup-dialog" aria-label={tool==='seat'?'Подбор места':'Найти игру на ПК'} onClose={()=>{setTool(null);trigger.current?.focus({preventScroll:true});}}>
      <header className="fleet-lookup-header">
        <div role="group" aria-label="Инструменты поиска">
          <button type="button" className="secondary" aria-pressed={tool==='seat'} onClick={()=>setTool('seat')}>Подбор места</button>
          <button type="button" className="secondary" aria-pressed={tool==='games'} onClick={()=>setTool('games')}>Найти игру на ПК</button>
        </div>
        <button type="button" className="secondary" aria-label="Закрыть поиск" onClick={close}><X size={20} aria-hidden /></button>
      </header>
      <div className="fleet-lookup-content" key="persistent">
        <div hidden={tool!=='seat'}><SeatPreferencesPanel {...props} active={tool==='seat'} openStation={id=>station(id)} /></div>
        <div hidden={tool!=='games'}><FleetGamesLookup {...props} active={tool==='games'} openStation={id=>station(id,true)} /></div>
      </div>
    </dialog>
  </>;
}
