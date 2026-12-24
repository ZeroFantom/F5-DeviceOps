import {useState, type ReactNode} from 'react';
import {Check, Copy, ChevronRight, ArrowUpRight} from 'lucide-react';
import {constraints, sample, schemaName, schemaType, type Payload, type Schema} from './openapi';

export interface Models {
  schemas: Record<string, Schema>;
  openModel: (name: string) => void;
}

/** Local copy with a selectable fallback for an HTTP LAN installation. */
export function CopyText({text, label}: {text: string; label: string}) {
  const [state, setState] = useState<'idle'|'done'|'manual'>('idle');
  async function copy() {
    try {
      await navigator.clipboard.writeText(text);
      setState('done');
    } catch { setState('manual'); }
  }
  return <>
    <button className="ref-copy" aria-label={label} title={label} type="button" onClick={copy} onBlur={() => { if (state === 'done') setState('idle'); }}>
      {state === 'done' ? <Check size={15}/> : <Copy size={15}/>}
      {state === 'done' && <span role="status">Скопировано</span>}
    </button>
    {state === 'manual' && <textarea aria-label="Скопируйте вручную" readOnly autoFocus value={text} onFocus={e => e.target.select()} onBlur={() => setState('idle')}/>}
  </>;
}

/** Mount nested schemas on demand so recursive $refs cannot exhaust the stack. */
function Fold({title, children}: {title: ReactNode; children: ReactNode}) {
  const [open, setOpen] = useState(false);
  return <details onToggle={e => setOpen(e.currentTarget.open)}>
    <summary><ChevronRight size={14}/>{title}</summary>
    {open && children}
  </details>;
}

export function JsonBlock({title, value}: {title: string; value: unknown}) {
  return <TextBlock title={title} text={JSON.stringify(value, null, 2)}/>;
}

export function TextBlock({title, text}: {title: string; text: string}) {
  return <div className="ref-code">
    <div><span>{title}</span><CopyText text={text} label={'Скопировать ' + title}/></div>
    <pre tabIndex={0}><code>{text}</code></pre>
  </div>;
}

export function FieldInfo({schema}: {schema: Schema}) {
  const limits = constraints(schema);
  return <>
    {schema.description && <p>{schema.description}</p>}
    {limits.length > 0 && <small>{limits.join(' · ')}</small>}
    {schema.enum && <div className="ref-enum">{schema.enum.map(item => <code key={String(item)}>{String(item)}</code>)}</div>}
  </>;
}

/** Expand a field's children in place or jump to its canonical model. */
export function SchemaView({schema, models}: {schema: Schema; models: Models}) {
  const name = schemaName(schema);
  const target = Object.hasOwn(models.schemas, name) ? models.schemas[name] : schema;
  const variants = target.anyOf ?? target.oneOf ?? target.allOf ?? [];
  return <div className="ref-schema">
    {name && <button className="ref-link" type="button" onClick={() => models.openModel(name)}>Модель {name} <ArrowUpRight size={14}/></button>}
    {target !== schema && <FieldInfo schema={target}/>}
    {target.items && <SchemaView schema={target.items} models={models}/>}
    {variants.map((item, index) => <Fold key={index} title={schemaType(item)}>
      <FieldInfo schema={item}/><SchemaView schema={item} models={models}/>
    </Fold>)}
    {Object.entries(target.properties ?? {}).map(([key, child]) => {
      const nested = child.properties || child.items || child.$ref || child.anyOf || child.oneOf || child.allOf;
      const label = <><code>{key}</code><span>{schemaType(child)}</span>
        {target.required?.includes(key) && <em>обязательно</em>}</>;
      return <div className="ref-field" key={key}>
        {nested ? <Fold title={label}><SchemaView schema={child} models={models}/></Fold> : <div>{label}</div>}
        <FieldInfo schema={child}/>
      </div>;
    })}
    {target.if != null && <Fold title="Условные требования">
      <JsonBlock title="Условия" value={{if: target.if, then: target.then, else: target.else}}/>
    </Fold>}
  </div>;
}

export function Body({payload, models}: {payload: Payload; models: Models}) {
  return <>
    {payload.description && <p>{payload.description}</p>}
    {Object.entries(payload.headers ?? {}).map(([name, header]) =>
      <p key={name}><code>{name}</code> {header.description}</p>)}
    {Object.entries(payload.content ?? {}).map(([mime, media]) => {
      const schema = media.schema;
      const json = mime.includes('json');
      return <div key={mime} className="ref-body">
        <small>{mime}{schema && ' · ' + schemaType(schema)}{payload.required && ' · обязательно'}</small>
        {json && (schema || media.example !== undefined) && <Fold title="Пример JSON">
          <JsonBlock title={media.example !== undefined ? 'Пример' : 'Шаблон по схеме'} value={media.example ?? sample(schema ?? {}, models.schemas)}/>
          {media.example === undefined && <small>Учебная структура. Значения и сочетания полей могут требовать замены.</small>}
        </Fold>}
        {schema && <><FieldInfo schema={schema}/><SchemaView schema={schema} models={models}/></>}
      </div>;
    })}
  </>;
}
