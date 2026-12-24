import type { LucideIcon } from 'lucide-react';
import { useEffect, useId, useRef, useState } from 'react';
import type { KeyboardEvent, ReactNode } from 'react';
import * as Switch from '@radix-ui/react-switch';

export type Choice = { value: string; label: string; disabled?: boolean; detail?: string };
export const choices = (rows: readonly (readonly [string, string])[]): Choice[] =>
  rows.map(([value, label]) => ({ value, label }));

/** Select-only ARIA combobox for controlled filters. No portal or runtime CSS. */
export function SelectField({
  label,
  value,
  options,
  onChange,
  disabled = false,
}: {
  label: string;
  value: string;
  options: readonly Choice[];
  onChange: (value: string) => void;
  disabled?: boolean;
}) {
  const id = useId(),
    root = useRef<HTMLDivElement>(null),
    trigger = useRef<HTMLButtonElement>(null),
    list = useRef<HTMLDivElement>(null);
  const [open, setOpen] = useState(false),
    [active, setActive] = useState(-1),
    [above, setAbove] = useState(false);
  const typed = useRef({ text: '', at: 0 });
  const selected = options.findIndex((o) => o.value === value),
    enabled = options.map((o, i) => (o.disabled ? -1 : i)).filter((i) => i >= 0);
  const current =
    active >= 0 && active < options.length && !options[active].disabled
      ? active
      : enabled.includes(selected)
        ? selected
        : (enabled[0] ?? -1);
  const unavailable = disabled || !enabled.length;
  function close() {
    setOpen(false);
    typed.current = { text: '', at: 0 };
  }
  function show(edge?: 'first' | 'last') {
    if (unavailable) return;
    const box = trigger.current?.getBoundingClientRect();
    setAbove(
      !!box &&
        window.innerHeight - box.bottom < Math.min(280, options.length * 42 + 12) &&
        box.top > window.innerHeight - box.bottom,
    );
    setActive(
      edge === 'first'
        ? enabled[0]
        : edge === 'last'
          ? enabled.at(-1)!
          : enabled.includes(selected)
            ? selected
            : enabled[0],
    );
    setOpen(true);
  }
  function choose(i: number) {
    const o = options[i];
    if (!o || o.disabled || unavailable) return;
    close();
    onChange(o.value);
    trigger.current?.focus({ preventScroll: true });
  }
  function move(delta: number) {
    const n = enabled.indexOf(current);
    setActive(enabled[Math.max(0, Math.min(enabled.length - 1, n + delta))] ?? -1);
  }
  useEffect(() => {
    if (!open) return;
    function outside(e: PointerEvent) {
      if (e.target instanceof Node && !root.current?.contains(e.target)) close();
    }
    function resize() {
      close();
    }
    document.addEventListener('pointerdown', outside);
    window.addEventListener('resize', resize);
    return () => {
      document.removeEventListener('pointerdown', outside);
      window.removeEventListener('resize', resize);
    };
  }, [open]);
  useEffect(() => {
    if (unavailable && open) close();
  }, [unavailable, open]);
  useEffect(() => {
    if (!open || current < 0 || !list.current) return;
    const el = list.current.querySelector<HTMLElement>('[data-index="' + current + '"]');
    if (!el) return;
    const a = el.getBoundingClientRect(),
      b = list.current.getBoundingClientRect();
    if (a.top < b.top) list.current.scrollTop -= b.top - a.top;
    else if (a.bottom > b.bottom) list.current.scrollTop += a.bottom - b.bottom;
  }, [open, current]);
  function keys(e: KeyboardEvent<HTMLButtonElement>) {
    if (e.key === 'Escape') {
      if (open) {
        e.preventDefault();
        e.stopPropagation();
        close();
      }
      return;
    }
    if (e.key === 'Tab') {
      close();
      return;
    }
    if (unavailable) return;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      if (!open) show();
      else move(e.key === 'ArrowDown' ? 1 : -1);
      return;
    }
    if (e.key === 'Home' || e.key === 'End') {
      e.preventDefault();
      if (!open) show(e.key === 'Home' ? 'first' : 'last');
      else setActive(e.key === 'Home' ? enabled[0] : enabled.at(-1)!);
      return;
    }
    if (e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      if (open) choose(current);
      else show();
      return;
    }
    if (e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey) {
      const now = Date.now(),
        prev = typed.current,
        letter = e.key.toLocaleLowerCase('ru'),
        prefix = now - prev.at < 700 ? prev.text + letter : letter;
      typed.current = { text: prefix, at: now };
      const match = enabled.find((i) => options[i].label.toLocaleLowerCase('ru').startsWith(prefix));
      if (match !== undefined) {
        e.preventDefault();
        if (!open) show();
        setActive(match);
      }
    }
  }
  return (
    <div
      ref={root}
      className="ui-select-field"
      onBlur={(e) => {
        if (!e.currentTarget.contains(e.relatedTarget as Node | null)) close();
      }}
    >
      <span id={id + '-label'} className="ui-field-label">
        {label}
      </span>
      <button
        type="button"
        ref={trigger}
        className="ui-select-trigger"
        role="combobox"
        aria-labelledby={id + '-label'}
        aria-expanded={open}
        aria-haspopup="listbox"
        aria-controls={open ? id + '-list' : undefined}
        aria-activedescendant={open && current >= 0 ? id + '-option-' + current : undefined}
        disabled={unavailable}
        onClick={() => (open ? close() : show())}
        onKeyDown={keys}
      >
        <span>
          {options[selected]?.label || 'Выберите значение'}
          {options[selected]?.disabled ? ' · недоступно' : ''}
        </span>
        <svg
          width="16"
          height="16"
          viewBox="0 0 16 16"
          aria-hidden="true"
          fill="none"
          stroke="currentColor"
          strokeWidth="1.5"
          strokeLinecap="round"
          strokeLinejoin="round"
        >
          <path d="m4 6 4 4 4-4" />
        </svg>
      </button>
      {open && (
        <div
          ref={list}
          id={id + '-list'}
          role="listbox"
          aria-labelledby={id + '-label'}
          className={'ui-select-list' + (above ? ' above' : '')}
        >
          {options.map((o, i) => (
            <div
              key={o.value}
              id={id + '-option-' + i}
              role="option"
              aria-selected={o.value === value}
              aria-disabled={o.disabled || undefined}
              data-index={i}
              data-active={current === i}
              className="ui-select-option"
              onMouseDown={(e) => e.preventDefault()}
              onClick={() => choose(i)}
            >
              <span>
                {o.label}
                {o.detail && <small>{o.detail}</small>}
              </span>
              {o.value === value && (
                <svg
                  width="16"
                  height="16"
                  viewBox="0 0 16 16"
                  aria-hidden="true"
                  fill="none"
                  stroke="currentColor"
                  strokeWidth="1.6"
                  strokeLinecap="round"
                  strokeLinejoin="round"
                >
                  <path d="m3 8 3 3 7-7" />
                </svg>
              )}
            </div>
          ))}
        </div>
      )}
    </div>
  );
}

/** Automatic activation, roving focus. Stable id links active tab to its content. */
export function WorkspaceTabs<T extends string>({
  id,
  label,
  tabs,
  value,
  onChange,
}: {
  id: string;
  label: string;
  tabs: readonly (readonly [T, string, LucideIcon?])[];
  value: T;
  onChange: (value: T) => void;
}) {
  const buttons = useRef<(HTMLButtonElement | null)[]>([]);
  function keys(e: KeyboardEvent<HTMLButtonElement>, i: number) {
    const next =
      e.key === 'Home'
        ? 0
        : e.key === 'End'
          ? tabs.length - 1
          : e.key === 'ArrowRight'
            ? (i + 1) % tabs.length
            : e.key === 'ArrowLeft'
              ? (i + tabs.length - 1) % tabs.length
              : -1;
    if (next < 0) return;
    e.preventDefault();
    onChange(tabs[next][0]);
    buttons.current[next]?.focus();
  }
  return (
    <div className="ui-tabs" role="tablist" aria-label={label}>
      {tabs.map(([key, name, Icon], i) => (
        <button
          type="button"
          key={key}
          id={id + '-tab-' + key}
          ref={(el) => {
            buttons.current[i] = el;
          }}
          role="tab"
          aria-selected={key === value}
          aria-controls={key === value ? id + '-panel-' + key : undefined}
          tabIndex={key === value ? 0 : -1}
          onClick={() => onChange(key)}
          onKeyDown={(e) => keys(e, i)}
        >
          {Icon && <Icon aria-hidden="true" size={16} strokeWidth={1.8} />}
          {name}
        </button>
      ))}
    </div>
  );
}
export function WorkspaceTabPanel({
  id,
  value,
  children,
  label,
}: {
  id: string;
  value: string;
  children: ReactNode;
  label?: string;
}) {
  return (
    <div
      className="ui-tab-panel"
      role={label ? 'region' : 'tabpanel'}
      id={id + '-panel-' + value}
      aria-label={label}
      aria-labelledby={label ? undefined : id + '-tab-' + value}
      tabIndex={0}
    >
      {children}
    </div>
  );
}
export function NavAction({
  to,
  children,
  primary = false,
}: {
  to: string;
  children: ReactNode;
  primary?: boolean;
}) {
  return (
    <a className={'action ui-nav-action' + (primary ? '' : ' secondary')} href={to}>
      {children}
      <svg
        width="16"
        height="16"
        viewBox="0 0 16 16"
        aria-hidden="true"
        fill="none"
        stroke="currentColor"
        strokeWidth="1.5"
        strokeLinecap="round"
        strokeLinejoin="round"
      >
        <path d="M3 8h10m-4-4 4 4-4 4" />
      </svg>
    </a>
  );
}
export function FeatureSwitch({
  label,
  checked,
  disabled,
  onChange,
}: {
  label: string;
  checked: boolean;
  disabled?: boolean;
  onChange: (checked: boolean) => void;
}) {
  return (
    <Switch.Root
      className="feature-switch"
      aria-label={label}
      checked={checked}
      disabled={disabled}
      onCheckedChange={onChange}
    >
      <Switch.Thumb />
    </Switch.Root>
  );
}
