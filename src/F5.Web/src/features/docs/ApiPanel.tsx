import {useEffect, useMemo, useRef, useState} from 'react';
import {ArrowUpRight, Braces, Code2, Library, Link2, Search, ShieldCheck} from 'lucide-react';
import {messageOf} from '../../shared/api/api';
import { searchTerms, includesTerms } from '../../shared/search/match.ts';
import {contractUrl, methods, routesOf, sample, schemaType, httpTemplate, type Route, type Spec} from './openapi';
import { CopyText } from '../../shared/ui/CopyText';
import {Body, FieldInfo, JsonBlock, SchemaView, TextBlock, type Models} from './SchemaView';
import './reference.css';

type Page = 'operation' | 'model';
const locationNames: Record<string, string> = {query: 'Запрос', path: 'Путь', header: 'Заголовок', cookie: 'Cookie'};
const captions = {contract: 'Контракт', responses: 'Ответы', http: 'HTTP', raw: 'OpenAPI'};

/** The only network request made by the reference. Never run a selected operation. */
export function ApiPanel() {
  const [spec, setSpec] = useState<Spec>();
  const [error, setError] = useState('');
  const [attempt, retry] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    async function load() {
      setError('');
      const response = await fetch(contractUrl, {signal: controller.signal, cache: 'no-store', credentials: 'omit'});
      if (!response.ok) throw Error('HTTP ' + response.status);
      const data: Spec = await response.json();
      if (!data?.paths || !data?.info) throw Error('Некорректная спецификация.');
      if (!controller.signal.aborted) setSpec(data);
    }
    load().catch(e => { if (!controller.signal.aborted) setError(messageOf(e)); });
    return () => controller.abort();
  }, [attempt]);
  if (error) return <section className="panel"><p role="alert">{error}</p>
    <button type="button" onClick={() => retry(n => n + 1)}>Повторить загрузку</button></section>;
  return spec ? <Reference spec={spec}/> : <p role="status">Загружаем справочник API…</p>;
}

function anchor() {
  const params = new URLSearchParams(location.hash.split('?')[1]);
  return {page: (params.has('model') ? 'model' : 'operation') as Page, id: params.get('model') || params.get('operation') || 'get_health'};
}

function fragment(page: Page, id: string) {
  return '#api?' + new URLSearchParams({[page]: id});
}

function Method({name}: {name: string}) {
  return <span className="ref-method" data-method={name}>{name.toUpperCase()}</span>;
}

/** Operations and models share the same index and URL navigation. */
function Reference({spec}: {spec: Spec}) {
  const [selection, select] = useState(anchor);
  const [query, search] = useState('');
  const [method, setMethod] = useState('');
  const [group, setGroup] = useState('');
  const allRoutes = useMemo(() => routesOf(spec), [spec]);
  const [archive, showArchive] = useState(() => allRoutes.some(row => row.id === anchor().id && row.operation.deprecated));
  const routes = useMemo(() => allRoutes.filter(row => archive || !row.operation.deprecated), [allRoutes, archive]);
  const schemas = spec.components?.schemas ?? {};
  const names = useMemo(() => Object.keys(schemas).sort(), [schemas]);
  const groups = useMemo(() => [...new Set(routes.map(route => route.group))].sort(), [routes]);
  const onModels = selection.page === 'model';
  const words = searchTerms(query);
  const visible = routes.filter(row => (!method || row.method === method) &&
    (!group || row.group === group) && includesTerms(row.search, words));
  const matches = names.filter(name => {
    const modelText = [name, schemas[name].description, ...Object.keys(schemas[name].properties ?? {})].join(' ').toLowerCase();
    return includesTerms(modelText, words);
  });
  const route = visible.find(item => item.id === selection.id) ?? visible[0];
  const model = matches.find(item => item === selection.id) ?? matches[0];
  const total = onModels ? matches.length : visible.length;

  function reset() { search(''); setMethod(''); setGroup(''); }
  function choose(page: Page, id: string, clear = false) {
    if (clear || page !== selection.page) reset();
    select({page, id});
    history.replaceState(history.state, '', fragment(page, id));
  }
  useEffect(() => {
    function followLink() {
      if (location.hash.split('?')[0] === '#api') { reset(); const next = anchor(); if (allRoutes.some(row => row.id === next.id && row.operation.deprecated)) showArchive(true); select(next); }
    }
    window.addEventListener('hashchange', followLink);
    return () => window.removeEventListener('hashchange', followLink);
  }, [allRoutes]);
  const list = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const index = list.current;
    const selected = index?.querySelector<HTMLElement>('[aria-current=true]');
    if (!selected || !index) return;
    const view = index.getBoundingClientRect();
    const item = selected.getBoundingClientRect();
    if (item.top < view.top || item.bottom > view.bottom) index.scrollTop += item.top - view.top;
  }, [selection]);

  const models: Models = {schemas, openModel: name => choose('model', name, true)};
  const active = onModels ? model : route?.id;
  const references = onModels && model ? routes.filter(item => item.models.includes(model)) : [];
  return <section className="api-ref" aria-label="Справочник REST API">
    <div className="ref-head">
      <div className="ref-logo"><Code2 size={20}/></div>
      <div><h2>REST API <span>v{spec.info.version}</span></h2>
        <small>OpenAPI {spec.openapi} · Только чтение. Команды не отправляются.</small></div>
      <a href={contractUrl} target="_blank" rel="noopener noreferrer">OpenAPI JSON <ArrowUpRight size={15}/></a>
    </div>
    <div className="ref-grid">
      <div className="ref-index">
        <div className="ref-toggle">
          <button type="button" aria-pressed={!onModels} onClick={() => choose('operation', '')}><Library size={15}/> Методы {routes.length}</button>
          <button type="button" aria-pressed={onModels} onClick={() => choose('model', '')}><Braces size={15}/> Модели {names.length}</button>
        </div>
        <label className="ref-search"><Search size={16}/>
          <input type="search" aria-label="Поиск API" placeholder={onModels ? 'Модель, описание или поле' : 'Путь, поле или назначение'} value={query} onChange={e => search(e.target.value)}/>
        </label>
        {!onModels && <div className="ref-filters">
          <select aria-label="Раздел API" value={group} onChange={e => setGroup(e.target.value)}>
            <option value="">Все разделы</option>{groups.map(tag => <option key={tag}>{tag}</option>)}
          </select>
          <select aria-label="HTTP-метод" value={method} onChange={e => setMethod(e.target.value)}>
            <option value="">Все методы</option>{methods.filter(m => routes.some(row => row.method === m))
              .map(m => <option key={m} value={m}>{m.toUpperCase()}</option>)}
          </select>
        </div>}
        {!onModels && allRoutes.some(row => row.operation.deprecated) && <label className="ref-archive"><input type="checkbox" checked={archive} onChange={e => { showArchive(e.target.checked); reset(); }}/> Архивные методы</label>}
        <div className="ref-count"><span role="status">Найдено {total}</span>
          {(query || method || group) && <button className="ref-link" type="button" onClick={reset}>Сбросить фильтры</button>}
        </div>
        <div className="ref-list" ref={list} key={selection.page + query + group + method}>
          {onModels ? matches.map(name =>
            <button type="button" key={name} aria-current={model === name} onClick={() => choose('model', name)}>
              <Braces size={15}/><code>{name}</code>
            </button>) : visible.map(item =>
            <button type="button" key={item.id} aria-current={item === route} onClick={() => choose('operation', item.id)}>
              <Method name={item.method}/>
              <span>{item.operation.summary}<code>{item.path}</code></span>
            </button>)}
        </div>
      </div>
      <article key={active ?? 'missing'} className="ref-detail">
        {!total ? <p>Совпадений нет. Измените запрос или сбросьте фильтры.</p> : <>
          <div className="ref-crumb">
            <span>{onModels ? 'Схемы данных' : route.group}</span>
            <Link2 size={14}/><a href={fragment(selection.page, active)}>Ссылка на {onModels ? 'модель' : 'метод'}</a>
          </div>
          {onModels ? <>
            <h2>{model}</h2><FieldInfo schema={schemas[model]}/>
            <SchemaView schema={schemas[model]} models={models}/>
            <JsonBlock title="Шаблон по схеме" value={sample(schemas[model], schemas)}/>
            <h3>Прямые ссылки из методов</h3>
            {references.map(item =>
              <button type="button" className="ref-link" key={item.id} onClick={() => choose('operation', item.id, true)}>
                <Method name={item.method}/>{item.path}
              </button>)}
            {!references.length && <p>Прямых ссылок нет. Эта схема может входить в другие модели.</p>}
          </> : <Operation route={route} spec={spec} models={models}/>}
        </>}
      </article>
    </div>
  </section>;
}

/** Keep response schemas separate from request fields and authentication requirements. */
function Operation({route, spec, models}: {route: Route; spec: Spec; models: Models}) {
  const [tab, setTab] = useState<keyof typeof captions>('contract');
  const op = route.operation;
  const responses = Object.entries(op.responses);
  const success = responses.find(([code]) => code.startsWith('2'));
  const [status, setStatus] = useState(success?.[0] ?? responses[0]?.[0]);
  const schemes = (op.security ?? []).flatMap(rule => Object.keys(rule));
  return <>
    <h2>{op.summary}</h2>
    <div className="ref-path"><Method name={route.method}/><code>{route.path}</code>
      <CopyText className="ref-copy" label="Скопировать путь" text={route.path}/></div>
    {op.deprecated && <p className="ref-warning">Устаревший метод. Уточните доступность в текущей версии.</p>}
    {op.description && <p>{op.description}</p>}
    <div className="ref-sections">
      {(Object.keys(captions) as (keyof typeof captions)[]).map(key =>
        <button type="button" key={key} aria-pressed={tab === key} onClick={() => setTab(key)}>{captions[key]}</button>)}
    </div>
    {tab === 'contract' && <>
      <div className="ref-access">
        <h3><ShieldCheck size={17}/> Доступ</h3><p>{op['x-access'] ?? (schemes.length ? 'Требуется авторизация.' : 'Без токена API.')}</p>
        {schemes.map(name => <details key={name}><summary>{name}</summary><p>{spec.components?.securitySchemes?.[name]?.description}</p></details>)}
      </div>
      {!!op.parameters?.length && <><h3>Параметры</h3>
        {op.parameters.map(param => <div key={param.in + param.name} className="ref-field">
          <div><code>{param.name}</code><span>{locationNames[param.in] ?? param.in} · {schemaType(param.schema ?? {})}</span>
            {param.required && <em>обязательно</em>}</div>
          {param.description && <p>{param.description}</p>}<FieldInfo schema={param.schema ?? {}}/>
        </div>)}</>}
      {op.requestBody && <><h3>Тело запроса</h3><Body payload={op.requestBody} models={models}/></>}
      {!op.requestBody && !op.parameters?.length && <p>В контракте не указаны параметры и тело запроса.</p>}
      <h3>Результат</h3>
      <button className="ref-link" type="button" onClick={() => setTab('responses')}>{success?.[0]} {success?.[1].description ?? 'Открыть ответы'} →</button>
    </>}
    {tab === 'responses' && <>
      <div className="ref-status">{responses.map(([code]) =>
        <button type="button" key={code} aria-pressed={status === code} onClick={() => setStatus(code)}>{code}</button>)}
      </div>
      <Body key={status} payload={op.responses[status]} models={models}/>
      {status === '500' && <p>Для поиска в журнале «Диагностика» используйте errorId или заголовок X-F5-Error-Id, если сервер успел сформировать ответ.</p>}
    </>}
    {tab === 'http' && <>
      <TextBlock title="Шаблон HTTP" text={httpTemplate(route, models.schemas)}/>
      <small>Пример структуры запроса. Подставьте адрес сервера и свои параметры в клиенте. Запрос не выполняется.</small>
    </>}
    {tab === 'raw' && <JsonBlock title="OpenAPI" value={op}/>}
  </>;
}
