import { useEffect, useRef, useState } from 'react';

interface Section {
  id: string;
  label: string;
  group: string;
  description: string;
}

export function SectionSearch({ sections, onNavigate }: { sections: Section[]; onNavigate: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null),
    input = useRef<HTMLInputElement>(null);
  const [query, setQuery] = useState('');
  const terms = query.trim().toLocaleLowerCase().split(/\s+/);
  const matches = sections.filter((s) =>
    terms.every((t) =>
      [s.label, s.id.includes('?') ? '' : s.id, s.group, s.description]
        .join(' ')
        .toLocaleLowerCase()
        .includes(t),
    ),
  );
  function show() {
    if (!dialog.current || document.querySelector('dialog[open]')) return;
    setQuery('');
    dialog.current.showModal();
    input.current?.focus();
    dialog.current.scrollTop = 0;
  }
  useEffect(() => {
    function shortcut(e: KeyboardEvent) {
      if ((e.ctrlKey || e.metaKey) && e.code === 'KeyK' && !e.altKey && !e.shiftKey && !e.defaultPrevented) {
        e.preventDefault();
        show();
      }
    }
    window.addEventListener('keydown', shortcut);
    return () => window.removeEventListener('keydown', shortcut);
  }, []);
  function go(id: string) {
    dialog.current?.close();
    onNavigate();
    location.hash = id;
    document.getElementById('main-content')?.focus({ preventScroll: true });
  }
  return (
    <>
      <button
        className="secondary section-search"
        aria-label="Найти раздел"
        title="Поиск по панели · Ctrl+K"
        aria-haspopup="dialog"
        aria-keyshortcuts="Control+k Meta+k"
        onClick={show}
      >
        <svg
          width="16"
          height="16"
          viewBox="0 0 24 24"
          fill="none"
          stroke="currentColor"
          strokeWidth="2"
          aria-hidden="true"
        >
          <circle cx="10" cy="10" r="7" />
          <path d="m15 15 6 6" />
        </svg>
      </button>
      <dialog
        ref={dialog}
        className="section-dialog"
        aria-label="Переход к разделу"
        onKeyDown={(e) => {
          if (e.key === 'Escape') {
            e.preventDefault();
            e.stopPropagation();
            dialog.current?.close();
            return;
          }
          const links = Array.from(e.currentTarget.querySelectorAll('a'));
          if (!links.length || e.nativeEvent.isComposing) return;
          const i = links.findIndex((a) => a === document.activeElement);
          if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            const next = i + (e.key === 'ArrowDown' ? 1 : -1);
            if (next < 0 || next >= links.length) input.current?.focus();
            else links[next].focus();
          } else if (e.key === 'Enter' && e.target === input.current) {
            e.preventDefault();
            go(matches[0].id);
          }
        }}
      >
        <div className="section-query">
          <input
            type="search"
            ref={input}
            aria-label="Поиск раздела"
            placeholder="Название или действие…"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
          />
          <button className="secondary" onClick={() => dialog.current?.close()}>
            Закрыть
          </button>
        </div>
        {matches.map((s) => (
          <a
            href={'#' + s.id}
            key={s.id}
            onClick={(e) => {
              e.preventDefault();
              go(s.id);
            }}
          >
            <span>
              <strong>{s.label}</strong>
              <small>{s.description}</small>
            </span>
            <small>{s.group}</small>
          </a>
        ))}
        {!matches.length && <p role="status">Разделов по этому запросу нет.</p>}
      </dialog>
    </>
  );
}
