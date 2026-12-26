import { useLayoutEffect, useRef, useState } from 'react';
import { MessageSquareText, ShieldCheck, TriangleAlert, X } from 'lucide-react';
import './action-dialog.css';

type Request = {
  restore: Element | null;
  id: number;
  message: string;
  limit: number;
  finish: (answer: string | null) => void;
};
let present: ((item: Request) => void) | undefined;
let pending = false,
  sequence = 0;

// Never queue approvals or carry them across navigation. Only an explicit
// activation of the primary button can resolve the request positively.
function ask(message: string, limit: number): Promise<string | null> {
  if (!present || pending) return Promise.resolve(null);
  pending = true;
  return new Promise((resolve) =>
    present!({
      restore: document.activeElement,
      id: ++sequence,
      message,
      limit,
      finish: (value) => {
        pending = false;
        resolve(value);
      },
    }),
  );
}
export async function askConfirm(message: string) {
  return (await ask(message, 0)) !== null;
}
export function askText(message: string, limit: number) {
  return ask(message, limit);
}

export function ActionDialog() {
  const [item, show] = useState<Request | null>(null);
  useLayoutEffect(() => {
    present = show;
    return () => {
      present = undefined;
    };
  }, []);
  return item ? <Question key={item.id} item={item} clear={() => show(null)} /> : null;
}
function Question({ item, clear }: { item: Request; clear: () => void }) {
  const ref = useRef<HTMLDialogElement>(null),
    closed = useRef(false);
  const [value, setValue] = useState('');
  const { message, limit } = item;
  const risk =
    !limit &&
    /удалить|отозвать|заблокировать|навсегда|без корзины|без сохранения|перезагру|остановить|выключить|закрыть окно/i.test(
      message,
    );
  const Icon = limit ? MessageSquareText : risk ? TriangleAlert : ShieldCheck;
  function finish(result: string | null) {
    if (closed.current) return;
    closed.current = true;
    ref.current?.close();
    clear();
    item.finish(result);
    // Some submitters stay disabled until their awaiting handler returns.
    const trigger = item.restore;
    requestAnimationFrame(() => {
      if (trigger instanceof HTMLElement && trigger.isConnected && document.activeElement === document.body)
        trigger.focus({ preventScroll: true });
    });
  }
  useLayoutEffect(() => {
    const dialog = ref.current!;
    const cancel = () => finish(null);
    const hidden = () => { if (document.hidden) cancel(); };
    document.addEventListener('visibilitychange', hidden);
    window.addEventListener('hashchange', cancel);
    window.addEventListener('pagehide', cancel);
    try {
      dialog.showModal();
      dialog.querySelector<HTMLElement>(limit ? 'textarea' : '.dialog-abort')?.focus({ preventScroll: true });
    } catch {
      cancel();
    }
    return () => {
      document.removeEventListener('visibilitychange', hidden);
      window.removeEventListener('hashchange', cancel);
      window.removeEventListener('pagehide', cancel);
      if (!closed.current) {
        closed.current = true;
        dialog.close();
        item.finish(null);
      }
    };
  }, [item]);
  return (
    <dialog
      ref={ref}
      className="action-dialog"
      aria-labelledby="action-title"
      aria-describedby="action-description"
      data-risk={risk}
      onCancel={(e) => {
        e.preventDefault();
        finish(null);
      }}
      onClose={() => finish(null)}
      onKeyDown={(e) => e.stopPropagation()}
    >
      <header>
        <span>
          <Icon size={21} />
        </span>
        <h2 id="action-title">{limit ? 'Комментарий к действию' : 'Подтверждение действия'}</h2>
        <button
          type="button"
          className="secondary"
          aria-label="Закрыть без подтверждения"
          onClick={() => finish(null)}
        >
          <X size={18} />
        </button>
      </header>
      <div className="dialog-message" id="action-description">
        {message}
      </div>
      {!!limit && (
        <div className="dialog-note">
          <textarea
            rows={3}
            maxLength={limit}
            value={value}
            aria-labelledby="action-description"
            onChange={(e) => setValue(e.target.value)}
          />
          <small>
            {value.length} / {limit}
          </small>
        </div>
      )}
      <footer>
        <button type="button" className="secondary dialog-abort" onClick={() => finish(null)}>
          Отмена
        </button>
        <button
          type="button"
          className="dialog-accept"
          disabled={!!limit && !value.trim()}
          onClick={() => finish(value.trim())}
        >
          {limit ? 'Продолжить' : 'Подтвердить'}
        </button>
      </footer>
    </dialog>
  );
}
