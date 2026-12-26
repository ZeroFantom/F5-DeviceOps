import { useEffect, useId, useRef, useState } from 'react';
import { ArrowLeft, ArrowRight, BookOpen, CircleHelp, ListChecks, Search, ShieldCheck, X } from 'lucide-react';
import { helpTarget } from '../../app/navigation/routeCatalog.ts';
import { findHelp } from './helpSearch.ts';
import { firstSetupHelp } from './helpContent.ts';
import './help.css';

const simpleTargets = new Set(['stations', 'stations?view=commands', 'stations?view=rollout']);

/** Contextual operator documentation. All steps are local text; only explicit links navigate. */
export function HelpDialog({ simple, onNavigate }: { simple: boolean; onNavigate: () => void }) {
  const titleId = useId();
  const dialog = useRef<HTMLDialogElement>(null), input = useRef<HTMLInputElement>(null);
  const trigger = useRef<HTMLButtonElement>(null), navigating = useRef(false);
  const article = useRef<HTMLElement>(null);
  const [context, setContext] = useState('stations');
  const [active, select] = useState('stations');
  const [query, search] = useState('');
  const [step, setStep] = useState(0);
  const [mobilePane, setMobilePane] = useState<'article' | 'themes'>('article');
  const all = findHelp('');
  const selected = all.find(row => row.id === active);
  const matches = findHelp(query);

  function choose(id: string) {
    select(id);
    setMobilePane('article');
    setStep(0);
    if (article.current) article.current.scrollTop = 0;
    if (window.matchMedia('(max-width:680px)').matches) {
      requestAnimationFrame(() => { if (dialog.current?.open) { dialog.current.scrollTop = 0; article.current?.focus({ preventScroll: true }); } });
    }
  }
  function show() {
    if (!dialog.current || document.querySelector('dialog[open]')) return;
    const target = helpTarget(location.hash);
    const current = simple && !simpleTargets.has(target) ? 'stations' : target;
    navigating.current = false;
    setContext(current);
    search('');
    choose(current);
    dialog.current.showModal();
    if (window.matchMedia('(max-width:680px)').matches) article.current?.focus({ preventScroll: true });
    else input.current?.focus({ preventScroll: true });
    dialog.current.scrollTop = 0;
  }
  function close() { dialog.current?.close(); }
  useEffect(() => {
    const cancel = () => { if (dialog.current?.open) dialog.current.close(); };
    window.addEventListener('hashchange', cancel);
    window.addEventListener('pagehide', cancel);
    return () => {
      window.removeEventListener('hashchange', cancel);
      window.removeEventListener('pagehide', cancel);
    };
  }, []);
  function routeLink(target: string) {
    if (simple && !simpleTargets.has(target)) return <p className="help-note">Чтобы открыть этот раздел, закройте справку и выберите «Расширенный». Режим не меняется автоматически.</p>;
    const known = all.find(row => row.kind === 'topic' && row.item.target === target);
    if (!known) return null;
    return (
      <a className="help-route" href={'#' + target} onClick={(event) => {
        event.preventDefault();
        navigating.current = true;
        close();
        onNavigate();
        location.hash = target;
        document.getElementById('main-content')?.focus({ preventScroll: true });
      }}>
        Перейти: {known.title}<ArrowRight size={16} aria-hidden="true"/>
      </a>
    );
  }
  return <>
    <button ref={trigger} type="button" className="secondary help-trigger" aria-label="Справка и обучение"
      title="Справка по открытому разделу" aria-haspopup="dialog" onClick={show}>
      <CircleHelp size={18} aria-hidden="true"/><span>Справка</span>
    </button>
    <dialog ref={dialog} className="help-dialog" data-mobile-pane={mobilePane} aria-labelledby={titleId}
      onClose={() => {
        if (!navigating.current && trigger.current?.isConnected) trigger.current.focus({ preventScroll: true });
        navigating.current = false;
      }}
      onKeyDown={event => {
        if (event.key === 'Escape') {
          event.preventDefault();
          event.stopPropagation();
          close();
        }
      }}>
      <header className="help-heading">
        <BookOpen size={22} aria-hidden="true"/>
        <div><h2 id={titleId}>Справка и обучение</h2><p>Локальные инструкции · без ИИ и отправки команд</p></div>
        <button type="button" className="secondary help-pane-switch" onClick={() => {
          const next = mobilePane === 'article' ? 'themes' : 'article';
          setMobilePane(next);
          requestAnimationFrame(() => {
            if (dialog.current?.open) {
              dialog.current.scrollTop = 0;
              if (next === 'themes') input.current?.focus({ preventScroll: true });
              else article.current?.focus({ preventScroll: true });
            }
          });
        }}>{mobilePane === 'article' ? 'Темы и поиск' : 'К инструкции'}</button>
        <button type="button" className="secondary" aria-label="Закрыть справку" onClick={close}><X size={20} aria-hidden="true"/></button>
      </header>
      <div className="help-grid">
        <nav className="help-index" aria-label="Темы справки">
          <button type="button" className="secondary help-context" onClick={() => { search(''); choose(context); }}>
            <CircleHelp size={16} aria-hidden="true"/> Текущий раздел
          </button>
          <label className="help-query">
            <Search size={16} aria-hidden="true"/>
            <input ref={input} type="search" value={query} aria-label="Поиск по справке"
              placeholder="Например, нет связи с ПК" onChange={event => search(event.target.value)}
              onKeyDown={event => {
                if (event.key === 'Enter' && matches.length && !event.nativeEvent.isComposing) {
                  event.preventDefault(); choose(matches[0].id);
                }
              }}/>
          </label>
          <p role="status" className="help-count">Найдено {matches.length}</p>
          <div className="help-list">
            {matches.map(row => <button key={row.id} type="button" aria-current={row.id === active ? 'true' : undefined}
              onClick={() => choose(row.id)}>
              {row.kind === 'guide' ? <ListChecks size={16} aria-hidden="true"/> : <BookOpen size={16} aria-hidden="true"/>}
              <span><strong>{row.title}</strong><small>{row.kind === 'guide' ? 'Пошаговое обучение' : row.item.group}</small></span>
            </button>)}
            {!matches.length && <p>Совпадений нет. Попробуйте другое слово или вернитесь к текущему разделу.</p>}
          </div>
        </nav>
        {selected && <article className="help-detail" ref={article} tabIndex={-1} aria-label="Инструкция">
          <span className="eyebrow">{selected.kind === 'guide' ? 'ПОШАГОВОЕ ОБУЧЕНИЕ' : selected.item.group}</span>
          <h3>{selected.title}</h3>
          <p>{selected.description}</p>
          <div className="help-access"><ShieldCheck size={17} aria-hidden="true"/><span>{selected.item.access}</span></div>
          {selected.kind === 'topic' ? <>
            <h4>Как пользоваться</h4>
            <ol>{selected.item.steps.map(text => <li key={text}>{text}</li>)}</ol>
            {routeLink(selected.item.target)}
          </> : <>
            <div className="guide-progress">
              <strong>Шаг {step + 1} из {selected.item.steps.length}</strong>
              <progress max={selected.item.steps.length} value={step + 1} aria-label="Прогресс обучения"/>
            </div>
            <section className="guide-step" aria-live="polite">
              <h4>{selected.item.steps[step].title}</h4>
              <p>{selected.item.steps[step].text}</p>
              {selected.item.steps[step].target && routeLink(selected.item.steps[step].target!)}
            </section>
            <div className="guide-actions">
              <button type="button" className="secondary" disabled={step === 0} onClick={() => setStep(n => n - 1)}><ArrowLeft size={15} aria-hidden="true"/> Назад</button>
              {step < selected.item.steps.length - 1
                ? <button type="button" onClick={() => setStep(n => n + 1)}>Далее <ArrowRight size={15} aria-hidden="true"/></button>
                : <button type="button" onClick={() => { search(''); choose(context); }}>К текущему разделу</button>}
            </div>
          </>}
          <aside className="help-caution"><strong>Что важно учесть</strong><p>{selected.item.caution}</p></aside>
        </article>}
      </div>
      <footer className="help-footer">Обучение не сохраняет настройки, не выполняет запросы и не назначает команды. При переходе в рабочий раздел действуют обычные права доступа.</footer>
    </dialog>
  </>;
}

/** Setup is a distinct, pre-authenticated route: only static local hints, no panel navigation. */
export function SetupHelp() {
  return <details className="setup-help">
    <summary>Справка по первичной настройке</summary>
    <ul>{firstSetupHelp.map(text => <li key={text}>{text}</li>)}</ul>
  </details>;
}
