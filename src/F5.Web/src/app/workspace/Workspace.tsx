import { createContext, useContext, useId, useRef, useState } from 'react';
import { Check, ChevronDown, LayoutDashboard, Map, RadioTower, X } from 'lucide-react';
import { writeAdmin, type Session, type WorkspacePreferences } from '../../shared/api/api';

const layouts = [
  {
    key: 'overview',
    title: 'Обзор',
    icon: LayoutDashboard,
    info: 'Сравнить статус ПК, изменить порядок и выбрать несколько станций.',
  },
  {
    key: 'hall',
    title: 'План зала',
    icon: Map,
    info: 'Найти компьютер по месту в зале и проверить соседние станции.',
  },
  {
    key: 'duty',
    title: 'Дежурный',
    icon: RadioTower,
    info: 'Разобрать сбои, отключения и проблемы связи по приоритету.',
  },
] as const;
type Layout = WorkspacePreferences['layout'];
const defaults: WorkspacePreferences = {
  layout: 'overview',
  simpleLayout: 'overview',
  simple: false,
  cards: false,
  order: [],
};

// Keep the two modes independent. A rapid sequence of changes is written in
// order so an earlier response cannot restore an older layout on next login.
export function usePreferences(session: Session | null) {
  const [saved, setSaved] = useState<{
    owner: Session;
    data: WorkspacePreferences;
    state: 'pending' | 'ok' | 'failed';
  }>();
  const queue = useRef(Promise.resolve());
  const current = useRef<{ owner: Session; data: WorkspacePreferences } | null>(null);
  const local = saved?.owner === session ? saved : null;
  const data = local?.data ?? session?.workspace ?? defaults;
  function update(patch: Partial<WorkspacePreferences>) {
    if (!session) return;
    const next = { ...(current.current?.owner === session ? current.current.data : data), ...patch };
    current.current = { owner: session, data: next };
    setSaved({ owner: session, data: next, state: session.accountId ? 'pending' : 'ok' });
    if (!session.accountId) return;
    queue.current = queue.current.then(async () => {
      if (current.current?.data !== next) return;
      try {
        await writeAdmin('/accounts/me/workspace', session, next);
        setSaved((last) => (last?.data === next ? { ...last, state: 'ok' } : last));
      } catch {
        setSaved((last) => (last?.data === next ? { ...last, state: 'failed' } : last));
      }
    });
  }
  return {
    data,
    layout: data.simple ? data.simpleLayout : data.layout,
    update,
    personal: !!session?.accountId,
    state: local?.state,
  };
}
export const WorkspaceContext = createContext<ReturnType<typeof usePreferences> | null>(null);
export function useWorkspace() {
  const context = useContext(WorkspaceContext);
  if (!context) throw new Error('Панель без профиля');
  return context;
}

function Miniature({ layout, simple }: { layout: Layout; simple: boolean }) {
  const w = simple ? 0 : 26;
  return (
    <svg viewBox="0 0 220 124" aria-hidden="true" className="design-sample">
      <rect x="1" y="1" width="218" height="122" rx="9" fill="#10131e" />
      {!simple && (
        <>
          <rect x="1" y="1" width="26" height="122" rx="6" fill="#242937" />
          {Array.from({ length: 7 }, (_, i) => (
            <rect
              key={i}
              x="8"
              y={11 + i * 14}
              width="12"
              height="5"
              rx="2"
              fill={i ? '#4c556c' : 'currentColor'}
            />
          ))}
        </>
      )}
      <rect x={w + 11} y="12" width="64" height="6" rx="3" fill="#c7d0eb" />
      <rect x="169" y="10" width="40" height="9" rx="3" fill="currentColor" />
      <path d={'M' + (w + 11) + ' 27H210'} stroke="#34384e" />
      {layout === 'overview' &&
        Array.from({ length: 6 }, (_, i) => (
          <g
            key={i}
            transform={
              'translate(' + (w + 11 + ((i % 3) * (202 - w)) / 3) + ',' + (36 + Math.floor(i / 3) * 40) + ')'
            }
          >
            <rect width={(180 - w) / 3} height="33" rx="4" fill="#292c40" />
            <rect x="6" y="6" width="15" height="11" rx="3" fill="currentColor" />
            <path d="M7 25h31" stroke="#66708b" strokeWidth="3" />
          </g>
        ))}
      {layout === 'hall' &&
        Array.from({ length: 12 }, (_, i) => (
          <g
            key={i}
            transform={
              'translate(' +
              (w + 16 + ((i % 4) * (185 - w)) / 4 + (i % 4 > 1 ? 12 : 0)) +
              ',' +
              (37 + Math.floor(i / 4) * 27) +
              ')'
            }
          >
            <rect
              width="22"
              height="13"
              rx="3"
              fill="#233943"
              stroke={i === 5 ? '#ffba80' : 'currentColor'}
            />
            <path d="M4 17h14" stroke="#8098ae" strokeWidth="2" />
          </g>
        ))}
      {layout === 'duty' && (
        <>
          <rect x={w + 10} y="35" width="53" height="77" rx="6" fill="#292b37" />
          <circle cx={w + 36} cy="64" r="16" stroke="#484f67" strokeWidth="6" fill="none" />
          <circle
            cx={w + 36}
            cy="64"
            r="16"
            stroke="currentColor"
            strokeDasharray="61 102"
            strokeWidth="6"
            fill="none"
          />
          {[0, 1, 2, 3, 4].map((i) => (
            <g key={i}>
              <circle cx={w + 78} cy={43 + i * 16} r="3" fill={i < 2 ? 'currentColor' : '#8493aa'} />
              <rect
                x={w + 90}
                y={41 + i * 16}
                width={110 - w - (i % 2) * 34}
                height="5"
                rx="2"
                fill="#717a93"
              />
            </g>
          ))}
        </>
      )}
    </svg>
  );
}
export function WorkspacePicker({ profile = false }: { profile?: boolean }) {
  const { data, layout, personal, update, state } = useWorkspace();
  const active = layouts.find((x) => x.key === layout) ?? layouts[0];
  const [draft, setDraft] = useState(data),
    [simple, edit] = useState(data.simple);
  const dialog = useRef<HTMLDialogElement>(null),
    title = useId();
  const key = simple ? 'simpleLayout' : 'layout';
  return (
    <>
      <button
        type="button"
        className="secondary design-button"
        title="Оформление панели"
        aria-label={'Оформление · ' + active.title}
        aria-haspopup="dialog"
        onClick={() => {
          edit(data.simple);
          setDraft(data);
          dialog.current?.showModal();
        }}
      >
        <active.icon size={16} />
        <span>{profile ? 'Оформление панели' : active.title}</span>
        <ChevronDown size={14} />
      </button>
      <dialog
        className="design-dialog"
        ref={dialog}
        aria-labelledby={title}
        onKeyDown={(e) => e.stopPropagation()}
      >
        <header>
          <h2 id={title}>Оформление панели</h2>
          <button
            type="button"
            className="secondary"
            aria-label="Закрыть"
            onClick={() => dialog.current?.close()}
          >
            <X size={18} />
          </button>
        </header>
        <div className="design-mode" role="group" aria-label="Оформление режима">
          {[true, false].map((flag) => (
            <button
              type="button"
              key={String(flag)}
              aria-pressed={simple === flag}
              onClick={() => edit(flag)}
            >
              {flag ? 'Простой' : 'Расширенный'}
            </button>
          ))}
        </div>
        <div className="design-options">
          {layouts.map((item) => (
            <button
              type="button"
              key={item.key}
              data-design={item.key}
              aria-label={item.title}
              aria-pressed={draft[key] === item.key}
              onClick={() => setDraft({ ...draft, [key]: item.key })}
            >
              <Miniature layout={item.key} simple={simple} />
              <strong>
                {item.title}
                {draft[key] === item.key && <Check size={18} />}
              </strong>
              <small>{item.info}</small>
            </button>
          ))}
        </div>
        <footer>
          <span>
            {personal
              ? 'Оба варианта сохранятся в вашем профиле.'
              : 'Без личного профиля выбор действует до перезагрузки страницы.'}
          </span>
          <button type="button" className="secondary" onClick={() => dialog.current?.close()}>
            Отмена
          </button>
          <button
            type="button"
            disabled={state === 'pending'}
            onClick={() => {
              dialog.current?.close();
              update({ layout: draft.layout, simpleLayout: draft.simpleLayout });
            }}
          >
            {personal ? 'Сохранить' : 'Применить'}
          </button>
        </footer>
      </dialog>
    </>
  );
}
