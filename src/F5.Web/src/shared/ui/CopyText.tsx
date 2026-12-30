import { useRef, useState } from 'react';
import { Check, Copy } from 'lucide-react';

interface CopyProps {
  text: string;
  label: string;
  caption?: string;
  className?: string;
}

/** При запрете доступа к буферу выделяем тот же снимок текста для ручного копирования по HTTP. */
export function CopyText({ text, label, caption, className }: CopyProps) {
  const trigger = useRef<HTMLButtonElement>(null);
  const [copied, setCopied] = useState<string>();
  const [manual, setManual] = useState<string>();
  const done = copied === text;
  async function copy() {
    try {
      await navigator.clipboard.writeText(text);
      setCopied(text);
    } catch {
      setManual(text);
    }
  }
  return (
    <>
      <button ref={trigger} type="button" className={className} aria-label={done ? 'Скопировано · ' + label : label} title={label} onClick={copy}
        disabled={!text} onBlur={() => setCopied(undefined)}>
        {done ? <Check size={15} aria-hidden /> : <Copy size={15} aria-hidden />}
        {done ? <span role="status">Скопировано</span> : caption}
      </button>
      {manual !== undefined && (
        <textarea aria-label="Скопируйте вручную" readOnly autoFocus value={manual}
          onFocus={(event) => event.target.select()} onBlur={() => setManual(undefined)}
          onKeyDown={(event) => {
            if (event.key === 'Escape') {
              event.stopPropagation();
              trigger.current?.focus();
              setManual(undefined);
            }
          }}
        />
      )}
    </>
  );
}
