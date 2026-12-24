import { AppWindow, CheckCheck, Download, Globe2 } from 'lucide-react';
import type { ReactNode } from 'react';
import './browser-settings.css';

const pages = [
  ['mode', 'Режим браузеров', AppWindow],
  ['sites', 'Правила сайтов', Globe2],
  ['check', 'Проверка правил', CheckCheck],
  ['downloads', 'Читы в загрузках', Download],
] as const;
export interface BrowserSections {
  policy: string;
}

export function BrowserNavigation({
  policy,
  openPolicy,
}: BrowserSections & { openPolicy: (key: string) => void }) {
  return (
    <nav className="browser-nav" aria-label="Настройки браузеров">
      {pages.map(([key, title, Icon]) => (
        <button
          type="button"
          className="browser-heading"
          key={key}
          aria-expanded={key === policy}
          aria-controls={'browser-' + key}
          onClick={() => openPolicy(key)}
        >
          <Icon size={17} aria-hidden />
          {title}
        </button>
      ))}
    </nav>
  );
}

// Preserve unsaved edits when switching between views.
export function BrowserSection({
  name,
  summary,
  policy,
  children,
}: BrowserSections & {
  name: (typeof pages)[number][0];
  summary: string;
  children: ReactNode;
}) {
  return (
    <section className="browser-body panel" id={'browser-' + name} hidden={policy !== name}>
      {summary && <small>{summary}</small>}
      {children}
    </section>
  );
}
