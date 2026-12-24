import React, { useEffect, useState, type Dispatch, type SetStateAction } from 'react';
import { Brand, Icon } from '../Brand';
import { groups, fragment } from './Navigation';

/** Keep the active destination visible when restoring a deep link or browser history entry. */
export function Sidebar({
  route,
  open,
  setOpen,
}: {
  route: string;
  open: boolean;
  setOpen: Dispatch<SetStateAction<boolean>>;
}) {
  const toggle = React.useRef<HTMLButtonElement>(null);
  const [collapsed, setCollapsed] = useState<string[]>([]);
  const activeGroup = groups.find(([, items]) => items.some(([id]) => id === route))?.[0];
  // A deep link, browser history or profile shortcut must always reveal its current page.
  useEffect(() => {
    setCollapsed((previous) =>
      previous.includes(activeGroup ?? '') ? previous.filter((group) => group !== activeGroup) : previous,
    );
  }, [activeGroup]);
  function toggleGroup(group: string) {
    if (group !== activeGroup)
      setCollapsed((previous) =>
        previous.includes(group) ? previous.filter((item) => item !== group) : [...previous, group],
      );
  }
  useEffect(() => {
    if (!open) return;
    const close = (e: KeyboardEvent) => {
      if (e.key !== 'Escape' || !toggle.current?.getClientRects().length) return;
      e.preventDefault();
      setOpen(false);
      toggle.current.focus({ preventScroll: true });
    };
    window.addEventListener('keydown', close);
    return () => window.removeEventListener('keydown', close);
  }, [open, setOpen]);
  function navigate() {
    setOpen(false);
    if (toggle.current?.getClientRects().length)
      document.getElementById('main-content')?.focus({ preventScroll: true });
  }
  return (
    <aside className="sidebar">
      <div className="sidebar-top">
        <Brand />
        <button
          ref={toggle}
          type="button"
          className="mobile-toggle secondary"
          aria-expanded={open}
          aria-controls="react-nav"
          onClick={() => setOpen((v) => !v)}
        >
          <Icon path={open ? 'M6 6l12 12M18 6 6 18' : 'M4 6h16M4 12h16M4 18h16'} />
          Разделы
        </button>
      </div>
      <nav id="react-nav" className={open ? 'open' : ''} aria-label="Основные разделы">
        {groups.map(([group, items], index) => {
          const active = group === activeGroup,
            expanded = active || !collapsed.includes(group),
            sectionId = 'react-nav-group-' + index;
          return (
            <section key={group}>
              <h2>
                <button
                  type="button"
                  className="nav-group-toggle"
                  aria-expanded={expanded}
                  aria-controls={sectionId}
                  aria-disabled={active || undefined}
                  onClick={() => toggleGroup(group)}
                >
                  <span>{group}</span>
                  <Icon path={expanded ? 'M6 9l6 6 6-6' : 'M9 6l6 6-6 6'} />
                </button>
              </h2>
              <div id={sectionId} hidden={!expanded}>
                {items.map(([id, label, NavIcon]) => (
                  <a
                    key={id}
                    href={'#' + fragment(id)}
                    aria-current={route === id ? 'page' : undefined}
                    onClick={navigate}
                  >
                    <NavIcon aria-hidden="true" size={17} strokeWidth={1.7} />
                    <span>{label}</span>
                  </a>
                ))}
              </div>
            </section>
          );
        })}
      </nav>
      <div className="foot">
        <span>F5 · локальная панель</span>
      </div>
    </aside>
  );
}
