import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { ChevronDown } from 'lucide-react';

// Disclosure navigation with regular links and buttons in tab order.
export function PanelMenu({
  label,
  trigger,
  children,
  account = false,
}: {
  label: string;
  trigger: ReactNode;
  children: ReactNode;
  account?: boolean;
}) {
  const ref = useRef<HTMLDivElement>(null),
    toggle = useRef<HTMLButtonElement>(null);
  const [open, show] = useState(false),
    id = useId();
  useEffect(() => {
    if (!open) return;
    function close() {
      show(false);
    }
    function outside(e: Event) {
      if (!ref.current?.contains(e.target as Node)) close();
    }
    function escape(e: KeyboardEvent) {
      if (e.key === 'Escape') {
        e.preventDefault();
        close();
        toggle.current?.focus();
      }
    }
    document.addEventListener('pointerdown', outside);
    document.addEventListener('focusin', outside);
    document.addEventListener('keydown', escape);
    window.addEventListener('hashchange', close);
    return () => {
      document.removeEventListener('pointerdown', outside);
      document.removeEventListener('focusin', outside);
      document.removeEventListener('keydown', escape);
      window.removeEventListener('hashchange', close);
    };
  }, [open]);
  return (
    <div ref={ref} className={'panel-menu' + (account ? ' account-menu' : '')}>
      <button
        type="button"
        ref={toggle}
        className="secondary menu-trigger"
        aria-expanded={open}
        aria-label={label}
        aria-controls={open ? id : undefined}
        onClick={() => show(!open)}
      >
        {trigger}
        <ChevronDown size={14} />
      </button>
      {open && (
        <div
          id={id}
          className="menu-content"
          onClick={(e) => {
            if ((e.target as Element).closest('a,button')) {
              show(false);
              toggle.current?.focus();
            }
          }}
        >
          {children}
        </div>
      )}
    </div>
  );
}
