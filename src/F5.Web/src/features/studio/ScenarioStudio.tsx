import { useResource, type PageProps, useFleet } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { downloadJson as download } from '../../shared/files/download';
import { limits } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { LightingScenarios } from '../stations/lighting/LightingScenarios';
import { RecordingPanel, type SavedRecording } from './RecordingPanel';
import {
  ArrowUpRight,
  ArrowLeft,
  ChevronRight,
  Workflow,
  CircleDot,
  ChevronDown,
  Search,
  Plus,
  Library,
  AppWindow,
  GitBranch,
  ScanSearch,
  FileCheck2,
  Package,
  type LucideIcon,
} from 'lucide-react';
import { DataTable } from '../../shared/ui/DataTable';
import { AssetsPanel } from '../hardware/AssetsPanel';
import { useState, useRef, useEffect, useId } from 'react';
import { writeAdmin, messageOf, ApiError, adminTransfer } from '../../shared/api/api';
import { date } from '../../shared/stations/TelemetryUi';
import { ScenarioTargets } from './ScenarioTargets';
import { Feedback } from '../../shared/ui/AdminUi';

interface Step {
  kind: 'tab' | 'button';
  name: string;
}
interface Dialog {
  id: string;
  name: string;
  tabs: string[];
  buttons: string[];
}
interface Catalog {
  revision: number;
  maxSteps: number;
  dialogs: Dialog[];
  aiEnabled: boolean;
}
interface LinearDraft {
  key: string;
  revision: number;
  scenarioId: string | null;
  name: string | null;
  description: string | null;
  dialog: string;
  days: number;
  steps: Step[];
}
interface SavedLinear extends LinearDraft {
  scenarioId: string;
  name: string;
  description: string;
  autoName: boolean;
  autoDescription: boolean;
  updatedAt: string;
}
interface Node {
  id: string;
  kind: 'action' | 'condition' | 'end';
  element?: Step | null;
  timeoutMs?: number | null;
  next?: string | null;
  onFailure?: string | null;
  onTimeout?: string | null;
  whenTrue?: string | null;
  whenFalse?: string | null;
  result?: 'success' | 'failure' | null;
}
interface Graph {
  schema: number;
  id: string;
  name: string;
  dialog: string;
  entry: string;
  nodes: Node[];
}
interface GraphDraft {
  key: string;
  revision: number;
  name: string | null;
  description: string | null;
  dialog: string;
  entry: string | null;
  nodes: Node[];
  positions: { nodeId: string; x: number; y: number }[];
}
interface SavedGraph extends GraphDraft {
  name: string;
  description: string;
  autoName: boolean;
  autoDescription: boolean;
  updatedAt: string;
}
interface Observation {
  nodeId: string;
  outcome: string;
}
interface Simulation {
  state: string;
  waitingFor: string | null;
  trace: { nodeId: string; kind: string; outcome: string; next: string | null }[];
  actionCount: number;
  timeoutBudgetMs: number;
}
interface Validation {
  valid: boolean;
  error?: string | null;
  longestActions: number;
  longestTimeoutMs: number;
}
interface LibraryRow {
  id: string;
  name: string;
  dialog: string;
  agentIds: string[];
  revoked: boolean;
  verified: boolean;
  keyId: string;
  expiresAt: string;
  body: unknown;
}
interface LinearLibrary {
  keyId: string | null;
  scenarios: {
    scenario: { id: string; name: string; dialog: string; expiresAt: string; steps: Step[] };
    agentIds: string[];
    revoked: boolean;
    verified: boolean;
    keyId: string;
  }[];
}
interface GraphLibrary {
  keyId: string | null;
  graphs: {
    graph: Graph;
    expiresAt: string;
    agentIds: string[];
    revoked: boolean;
    verified: boolean;
    keyId: string;
  }[];
}
const guid = () =>
  Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) => b.toString(16).padStart(2, '0')).join('');
const initial = (dialog: string): LinearDraft => ({
  key: guid(),
  revision: 0,
  scenarioId: null,
  name: null,
  description: null,
  dialog,
  days: 7,
  steps: [],
});
function elements(dialog?: Dialog): Step[] {
  return [
    ...(dialog?.tabs || []).map((name) => ({ kind: 'tab' as const, name })),
    ...(dialog?.buttons || []).map((name) => ({ kind: 'button' as const, name })),
  ];
}
function ElementPicker({
  dialog,
  value,
  onChange,
  disabled,
}: {
  dialog?: Dialog;
  value: Step | null | undefined;
  onChange: (step: Step) => void;
  disabled: boolean;
}) {
  const options = elements(dialog),
    index = options.findIndex((x) => x.kind === value?.kind && x.name === value?.name);
  return (
    <select
      value={index < 0 ? '' : String(index)}
      disabled={disabled}
      onChange={(e) => {
        const step = options[Number(e.target.value)];
        if (e.target.value && step) onChange(step);
      }}
    >
      <option value="">Разрешённый элемент окна</option>
      {options.map((s, i) => (
        <option value={i} key={s.kind + s.name}>
          {s.kind === 'tab' ? 'Вкладка' : 'Кнопка'} · {s.name}
        </option>
      ))}
    </select>
  );
}
const starterScenarios = [
  { label: 'Свойства микрофона', dialog: 'sound', tab: 'Запись', button: 'Свойства' },
  { label: 'Свойства динамиков', dialog: 'sound', tab: 'Воспроизведение', button: 'Свойства' },
  { label: 'Параметры указателя', dialog: 'mouse', tab: 'Параметры указателя' },
  { label: 'Колесо мыши', dialog: 'mouse', tab: 'Колесико' },
];
function LinearEditor(props: PageProps & { catalog: Catalog; active: boolean; draft?: SavedLinear }) {
  const saved = useResource<SavedLinear[]>('/guest-scenario-drafts', props),
    m = useMutation(props),
    [draft, setDraft] = useState<LinearDraft>(() =>
      props.draft
        ? {
            ...props.draft,
            name: props.draft.autoName ? null : props.draft.name,
            description: props.draft.autoDescription ? null : props.draft.description,
          }
        : initial(props.catalog.dialogs[0]?.id || 'sound'),
    );
  useEffect(() => {
    if (props.active) saved.refresh();
  }, [props.active]);
  const dialog = props.catalog.dialogs.find((x) => x.id === draft.dialog);
  async function load(d: SavedLinear) {
    if (!(await askConfirm('Открыть сохранённый черновик? Несохранённые правки будут заменены.'))) return;
    setDraft({
      key: d.key,
      revision: d.revision,
      scenarioId: d.scenarioId,
      name: d.autoName ? null : d.name,
      description: d.autoDescription ? null : d.description,
      dialog: d.dialog,
      days: d.days,
      steps: d.steps,
    });
  }
  async function save(copy = false) {
    await m.run(async () => {
      const req = {
        ...draft,
        key: copy ? guid() : draft.key,
        revision: copy ? 0 : draft.revision,
        scenarioId: copy ? null : draft.scenarioId,
        name: draft.name?.trim() || null,
        description: draft.description?.trim() || null,
      };
      const r = await writeAdmin<SavedLinear>('/guest-scenario-drafts', props.session, req);
      setDraft({
        key: r.key,
        revision: r.revision,
        scenarioId: r.scenarioId,
        name: r.autoName ? null : r.name,
        description: r.autoDescription ? null : r.description,
        dialog: r.dialog,
        days: r.days,
        steps: r.steps,
      });
      saved.refresh();
      m.setNotice('Черновик сохранён.');
    });
  }
  return (
    <div className="settings-stack">
      <section className="settings-card settings-form">
        <h3>Системное окно</h3>
        <div className="studio-presets">
          <small>Быстрый старт · Windows на русском</small>
          <div className="toolbar">
            {starterScenarios.map((p) => {
              const d = props.catalog.dialogs.find((x) => x.id === p.dialog);
              if (!d?.tabs.includes(p.tab) || (p.button && !d.buttons.includes(p.button))) return null;
              const steps: Step[] = [{ kind: 'tab', name: p.tab }];
              if (p.button) steps.push({ kind: 'button', name: p.button });
              return (
                <button
                  type="button"
                  className="secondary"
                  disabled={m.busy}
                  key={p.label}
                  onClick={async () => {
                    if (
                      (draft.steps.length || draft.name || draft.description) &&
                      !(await askConfirm('Заменить текущий черновик шаблоном?'))
                    )
                      return;
                    setDraft({ ...initial(p.dialog), name: p.label, steps });
                  }}
                >
                  {p.label}
                </button>
              );
            })}
          </div>
          <small>
            Проверьте названия вкладок на ПК. В окне звука откроются свойства выбранного устройства.
          </small>
        </div>
        {props.active && (
          <StudioConnect
            {...props}
            key={draft.dialog}
            dialog={dialog}
            disabled={m.busy || draft.steps.length >= props.catalog.maxSteps}
            add={(step) => setDraft({ ...draft, steps: [...draft.steps, step] })}
          />
        )}
        <div className="toolbar">
          <button
            className="secondary"
            disabled={m.busy}
            onClick={async () => {
              if (await askConfirm('Создать новый черновик?')) setDraft(initial(draft.dialog));
            }}
          >
            Новый
          </button>
          <button className="secondary" disabled={m.busy} onClick={() => void save(true)}>
            Сохранить копию
          </button>
        </div>
        <label>
          Черновики
          <select
            value=""
            disabled={m.busy}
            onChange={(e) => {
              const d = saved.data?.find((x) => x.key === e.target.value);
              if (d) load(d);
            }}
          >
            <option value="">Открыть сохранённый</option>
            {saved.data?.map((x) => (
              <option key={x.key} value={x.key}>
                {x.name} · r{x.revision}
              </option>
            ))}
          </select>
        </label>
        <label>
          Название
          <input
            value={draft.name || ''}
            maxLength={80}
            disabled={m.busy}
            onChange={(e) => setDraft({ ...draft, name: e.target.value })}
          />
        </label>
        <label>
          Описание
          <textarea
            rows={2}
            maxLength={500}
            value={draft.description || ''}
            disabled={m.busy}
            onChange={(e) => setDraft({ ...draft, description: e.target.value })}
          />
        </label>
        <div className="form-grid">
          <label>
            Окно
            <select
              value={draft.dialog}
              disabled={m.busy}
              onChange={async (e) => {
                const dialog = e.target.value;
                if (!draft.steps.length || (await askConfirm('Смена окна очистит шаги.')))
                  setDraft({ ...draft, dialog, steps: [] });
              }}
            >
              {props.catalog.dialogs.map((d) => (
                <option key={d.id} value={d.id}>
                  {d.name}
                </option>
              ))}
            </select>
          </label>
          <label>
            Срок, дней
            <input
              type="number"
              min={1}
              max={90}
              value={Number.isFinite(draft.days) ? draft.days : ''}
              disabled={m.busy}
              onChange={(e) => setDraft({ ...draft, days: e.target.valueAsNumber })}
            />
          </label>
        </div>
        {draft.steps.map((s, i) => (
          <div className="toolbar" key={i}>
            <span>{i + 1}.</span>
            <ElementPicker
              dialog={dialog}
              value={s}
              disabled={m.busy}
              onChange={(step) =>
                setDraft({ ...draft, steps: draft.steps.map((x, j) => (j === i ? step : x)) })
              }
            />
            <button
              className="secondary"
              disabled={m.busy || i === 0}
              onClick={() => {
                const steps = [...draft.steps];
                [steps[i - 1], steps[i]] = [steps[i], steps[i - 1]];
                setDraft({ ...draft, steps });
              }}
            >
              ↑
            </button>
            <button
              className="secondary"
              disabled={m.busy}
              onClick={() => setDraft({ ...draft, steps: draft.steps.filter((_, j) => i !== j) })}
            >
              Удалить
            </button>
          </div>
        ))}
        <div className="toolbar">
          <button
            className="secondary"
            disabled={m.busy || draft.steps.length >= props.catalog.maxSteps || !dialog?.tabs.length}
            onClick={() =>
              setDraft({ ...draft, steps: [...draft.steps, { kind: 'tab', name: dialog!.tabs[0] }] })
            }
          >
            Добавить шаг
          </button>
          <button
            disabled={m.busy || !Number.isInteger(draft.days) || draft.days < 1 || draft.days > 90}
            onClick={() => void save()}
          >
            Сохранить · r{draft.revision}
          </button>
          <button
            className="secondary"
            disabled={m.busy || !draft.steps.length || !draft.scenarioId || !draft.revision}
            onClick={() =>
              void m.run(async () => {
                const result = await writeAdmin<unknown>('/guest-scenario-draft', props.session, {
                  id: draft.scenarioId,
                  name:
                    draft.name?.trim() || saved.data?.find((x) => x.key === draft.key)?.name || 'Сценарий',
                  dialog: draft.dialog,
                  days: draft.days,
                  steps: draft.steps,
                });
                download(draft.scenarioId + '.unsigned.json', result);
                m.setNotice('Черновик выгружен для отдельного подписания.');
              })
            }
          >
            Выгрузить на подпись
          </button>
        </div>
        <Feedback error={saved.error || m.error} notice={m.notice} />
      </section>
    </div>
  );
}
type Position = { nodeId: string; x: number; y: number };
const nodeName = (n: Node) =>
  n.kind === 'action' ? 'Действие' : n.kind === 'condition' ? 'Условие' : 'Завершение';
const edgeFields = [
  ['next', 'Успех', 'success'],
  ['onFailure', 'Ошибка', 'failure'],
  ['onTimeout', 'Таймаут', 'timeout'],
  ['whenTrue', 'Истина', 'success'],
  ['whenFalse', 'Ложь', 'failure'],
] as const;
const bound = (n: number, max: number) => Math.round(Math.max(0, Math.min(max, n)));
type EdgeField = (typeof edgeFields)[number][0];
const outgoing = (n: Node): EdgeField[] =>
  n.kind === 'action'
    ? ['next', 'onFailure', 'onTimeout']
    : n.kind === 'condition'
      ? ['whenTrue', 'whenFalse']
      : [];
const edgeTitle = (field: EdgeField) => edgeFields.find((x) => x[0] === field)?.[1] || field;
type GraphIssue = { id: string; nodeId?: string; text: string };
// Stable breadth-first ordering, including invalid or disconnected drafts.
// Coordinates remain inside the existing persisted canvas contract.
function routePositions(graph: Graph): Position[] {
  const byId = new Map(graph.nodes.map((n) => [n.id, n])),
    seen = new Set<string>(),
    ordered: string[] = [],
    queue = [graph.entry];
  for (let i = 0; i < queue.length; i++) {
    const id = queue[i],
      node = byId.get(id);
    if (!node || seen.has(id)) continue;
    seen.add(id);
    ordered.push(id);
    for (const field of outgoing(node)) {
      const next = node[field];
      if (next && !seen.has(next)) queue.push(next);
    }
  }
  for (const node of graph.nodes)
    if (!seen.has(node.id)) {
      seen.add(node.id);
      ordered.push(node.id);
    }
  return ordered.map((nodeId, i) => ({ nodeId, x: 40 + (i % 4) * 320, y: 40 + Math.floor(i / 4) * 205 }));
}
function inspectGraph(g: Graph, dialog?: Dialog): GraphIssue[] {
  const issues: GraphIssue[] = [],
    byId = new Map(g.nodes.map((n) => [n.id, n]));
  const add = (id: string, text: string, nodeId?: string) => issues.push({ id, text, nodeId });
  const validElement = (n: Node) =>
    elements(dialog).some((e) => e.kind === n.element?.kind && e.name === n.element?.name);
  if (g.nodes.length < 2) add('size', 'Добавьте минимум два узла.');
  if (!g.nodes.some((n) => n.kind === 'action')) add('action', 'Нужно хотя бы одно действие.');
  if (!byId.has(g.entry) || byId.get(g.entry)?.kind === 'end')
    add('entry', 'Выберите входной узел: действие или условие.');
  for (const [index, n] of g.nodes.entries()) {
    const title = index + 1 + '. ' + nodeName(n);
    if (n.kind !== 'end' && !validElement(n))
      add(n.id + '-element', title + ': выберите разрешённый элемент.', n.id);
    if (
      n.kind === 'action' &&
      (!Number.isInteger(n.timeoutMs) || n.timeoutMs! < 1000 || n.timeoutMs! > 15000)
    )
      add(n.id + '-timeout', title + ': таймаут от 1000 до 15000 мс.', n.id);
    for (const field of outgoing(n)) {
      const target = n[field] ? byId.get(n[field]!) : undefined;
      if (!target) add(n.id + '-' + field, title + ': не задан переход «' + edgeTitle(field) + '».', n.id);
      else if (n.kind === 'action' && n.element?.kind === 'button' && target.kind !== 'end')
        add(
          n.id + '-' + field,
          title + ': после открытия дочернего окна допускается только завершение.',
          n.id,
        );
    }
  }
  const visited = new Set<string>(),
    active = new Set<string>(),
    cycles = new Set<string>();
  function walk(id: string) {
    if (active.has(id)) {
      cycles.add(id);
      return;
    }
    if (visited.has(id) || !byId.has(id)) return;
    visited.add(id);
    active.add(id);
    const n = byId.get(id)!;
    for (const f of outgoing(n)) if (n[f]) walk(n[f]!);
    active.delete(id);
  }
  walk(g.entry);
  for (const id of cycles)
    add(
      id + '-cycle',
      'Цикл переходов: ' + (g.nodes.findIndex((n) => n.id === id) + 1) + '. ' + nodeName(byId.get(id)!) + '.',
      id,
    );
  if (byId.has(g.entry))
    for (const n of g.nodes)
      if (!visited.has(n.id))
        add(
          n.id + '-unreachable',
          g.nodes.indexOf(n) + 1 + '. ' + nodeName(n) + ': нет пути от входа.',
          n.id,
        );
  return issues;
}
const outcomeLabel: Record<string, string> = {
  success: 'Успех',
  failure: 'Ошибка',
  timeout: 'Таймаут',
  true: 'Истина',
  false: 'Ложь',
  'awaiting-observation': 'Ожидает результата',
};
function graphTemplate(dialog: Dialog | undefined, withCondition: boolean): Node[] {
  const options = elements(dialog),
    element = options[0];
  if (!element) return [];
  const id = () => 'node-' + guid().slice(0, 12),
    action = id(),
    success = id(),
    failure = id();
  const nodes: Node[] = [
    {
      id: action,
      kind: 'action',
      element,
      timeoutMs: 5000,
      next: success,
      onFailure: failure,
      onTimeout: failure,
    },
    { id: success, kind: 'end', result: 'success' },
    { id: failure, kind: 'end', result: 'failure' },
  ];
  return withCondition
    ? [{ id: id(), kind: 'condition', element, whenTrue: action, whenFalse: failure }, ...nodes]
    : nodes;
}
function GraphCanvas({
  graph,
  positions,
  selected,
  onSelect,
  onMove,
  onReset,
  onArrange,
  reveal,
  simulation,
  disabled,
}: {
  graph: Graph;
  positions: Position[];
  selected: string;
  onSelect: (id: string) => void;
  onMove: (id: string, x: number, y: number) => void;
  onReset: () => void;
  onArrange: () => void;
  reveal: { id: string; sequence: number } | null;
  simulation: Simulation | null;
  disabled: boolean;
}) {
  const svg = useRef<SVGSVGElement>(null),
    viewport = useRef<HTMLDivElement>(null),
    drag = useRef<{
      id: string;
      pointer: number;
      dx: number;
      dy: number;
      startX: number;
      startY: number;
      latest: Position | null;
    } | null>(null),
    [zoom, setZoom] = useState(65),
    [moving, setMoving] = useState<Position | null>(null);
  const nodeRefs = useRef(new Map<string, SVGGElement>());
  useEffect(() => {
    if (!reveal) return;
    const target = nodeRefs.current.get(reveal.id);
    if (!target || !viewport.current) return;
    target.focus({ preventScroll: true });
    // Scroll only the graph viewport, not the surrounding editor.
    const a = target.getBoundingClientRect(),
      b = viewport.current.getBoundingClientRect();
    viewport.current.scrollBy({
      left: a.left + a.width / 2 - b.left - b.width / 2,
      top: a.top + a.height / 2 - b.top - b.height / 2,
      behavior: 'instant',
    });
  }, [reveal]);
  function point(x: number, y: number) {
    const matrix = svg.current?.getScreenCTM();
    return matrix ? new DOMPoint(x, y).matrixTransform(matrix.inverse()) : null;
  }
  function position(id: string) {
    return moving?.nodeId === id ? moving : positions.find((p) => p.nodeId === id);
  }
  return (
    <div className="studio-canvas-shell">
      <div className="studio-canvas-tools">
        <strong>Рабочий граф</strong>
        <div className="toolbar">
          <button
            type="button"
            className="secondary"
            aria-label="Уменьшить масштаб"
            disabled={zoom <= 35}
            onClick={() => setZoom((z) => Math.max(35, z - 10))}
          >
            −
          </button>
          <button type="button" className="secondary" onClick={() => setZoom(65)}>
            {zoom}%
          </button>
          <button
            type="button"
            className="secondary"
            aria-label="Увеличить масштаб"
            disabled={zoom >= 115}
            onClick={() => setZoom((z) => Math.min(115, z + 10))}
          >
            +
          </button>
        </div>
        <button
          type="button"
          className="secondary"
          onClick={() => {
            const w = viewport.current?.clientWidth || 650;
            setZoom(Math.max(35, Math.min(115, Math.floor(w / 16))));
            viewport.current?.scrollTo(0, 0);
          }}
        >
          По ширине
        </button>
        <button
          type="button"
          className="secondary"
          disabled={disabled || !graph.nodes.length}
          onClick={onArrange}
        >
          Упорядочить по связям
        </button>
        <button type="button" className="secondary" disabled={disabled} onClick={onReset}>
          Сбросить расположение
        </button>
        <small>{graph.nodes.length} / 12 узлов · перетаскивайте карточки</small>
      </div>
      {!graph.nodes.length ? (
        <div className="studio-empty">Добавьте действие, условие или завершение. Узлы появятся здесь.</div>
      ) : (
        <div className="studio-canvas-viewport" ref={viewport}>
          <svg
            ref={svg}
            width={(1600 * zoom) / 100}
            height={(1100 * zoom) / 100}
            viewBox="0 0 1600 1100"
            role="group"
            aria-label="Граф сценария"
          >
            <defs>
              <pattern id="f5-graph-grid" width="24" height="24" patternUnits="userSpaceOnUse">
                <circle cx="2" cy="2" r="1" fill="currentColor" opacity=".14" />
              </pattern>
              <marker
                id="f5-graph-arrow"
                viewBox="0 0 10 10"
                refX="8"
                refY="5"
                markerWidth="5"
                markerHeight="5"
                orient="auto-start-reverse"
              >
                <path d="M0 0L10 5 0 10Z" fill="context-stroke" />
              </marker>
            </defs>
            <rect width="1600" height="1100" fill="url(#f5-graph-grid)" />
            {graph.nodes.flatMap((n) => {
              const a = position(n.id);
              if (!a) return [];
              return edgeFields.flatMap(([field, label, tone], i) => {
                if (!outgoing(n).includes(field)) return [];
                const target = n[field],
                  b = target ? position(target) : null;
                if (!b) return [];
                const right = b.x >= a.x,
                  dir = right ? 1 : -1,
                  x1 = a.x + (right ? 220 : 0),
                  y1 = a.y + 35 + i * 12,
                  x2 = b.x + (right ? 0 : 220),
                  y2 = b.y + 45,
                  curve = Math.max(50, Math.abs(x2 - x1) * 0.45);
                return [
                  <g key={n.id + field}>
                    <path
                      className="studio-edge"
                      data-tone={tone}
                      d={
                        'M ' +
                        x1 +
                        ' ' +
                        y1 +
                        ' C ' +
                        (x1 + curve * dir) +
                        ' ' +
                        y1 +
                        ' ' +
                        (x2 - curve * dir) +
                        ' ' +
                        y2 +
                        ' ' +
                        x2 +
                        ' ' +
                        y2
                      }
                    />
                    <text
                      className="studio-edge-label"
                      x={(x1 + x2) / 2}
                      y={(y1 + y2) / 2 - 5}
                      textAnchor="middle"
                    >
                      {label}
                    </text>
                  </g>,
                ];
              });
            })}
            {graph.nodes.map((n, i) => {
              const p = position(n.id);
              if (!p) return null;
              return (
                <g
                  ref={(el) => {
                    if (el) nodeRefs.current.set(n.id, el);
                    else nodeRefs.current.delete(n.id);
                  }}
                  className="studio-graph-node"
                  key={n.id}
                  data-kind={n.kind}
                  data-active={simulation?.waitingFor === n.id}
                  data-visited={!!simulation?.trace.some((t) => t.nodeId === n.id)}
                  role="button"
                  aria-label={nodeName(n) + ' ' + (i + 1) + (graph.entry === n.id ? ', вход' : '')}
                  aria-pressed={selected === n.id}
                  tabIndex={0}
                  transform={'translate(' + p.x + ' ' + p.y + ')'}
                  onPointerDown={(e) => {
                    onSelect(n.id);
                    if (disabled || e.button !== 0) return;
                    const q = point(e.clientX, e.clientY);
                    if (!q) return;
                    e.preventDefault();
                    e.currentTarget.focus();
                    e.currentTarget.setPointerCapture(e.pointerId);
                    drag.current = {
                      id: n.id,
                      pointer: e.pointerId,
                      dx: q.x - p.x,
                      dy: q.y - p.y,
                      startX: e.clientX,
                      startY: e.clientY,
                      latest: null,
                    };
                  }}
                  onPointerMove={(e) => {
                    const d = drag.current;
                    if (disabled || !d || d.id !== n.id || d.pointer !== e.pointerId) return;
                    const q = point(e.clientX, e.clientY);
                    if (q && Math.abs(e.clientX - d.startX) + Math.abs(e.clientY - d.startY) > 5) {
                      d.latest = { nodeId: n.id, x: bound(q.x - d.dx, 1380), y: bound(q.y - d.dy, 930) };
                      setMoving(d.latest);
                    }
                  }}
                  onPointerUp={(e) => {
                    const d = drag.current;
                    if (d?.pointer === e.pointerId) {
                      if (d.latest && !disabled) onMove(d.id, d.latest.x, d.latest.y);
                      drag.current = null;
                      setMoving(null);
                      if (e.currentTarget.hasPointerCapture(e.pointerId))
                        e.currentTarget.releasePointerCapture(e.pointerId);
                    }
                  }}
                  onPointerCancel={() => {
                    drag.current = null;
                    setMoving(null);
                  }}
                  onLostPointerCapture={() => {
                    drag.current = null;
                    setMoving(null);
                  }}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' || e.key === ' ') {
                      e.preventDefault();
                      onSelect(n.id);
                    } else if (
                      !disabled &&
                      ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown'].includes(e.key)
                    ) {
                      e.preventDefault();
                      onSelect(n.id);
                      onMove(
                        n.id,
                        bound(p.x + (e.key === 'ArrowRight' ? 20 : e.key === 'ArrowLeft' ? -20 : 0), 1380),
                        bound(p.y + (e.key === 'ArrowDown' ? 20 : e.key === 'ArrowUp' ? -20 : 0), 930),
                      );
                    }
                  }}
                >
                  <rect width="220" height="106" rx="16" />
                  <circle cx="0" cy="45" r="4" fill="var(--f5-accent)" />
                  {n.kind !== 'end' && <circle cx="220" cy="45" r="4" fill="var(--f5-accent)" />}
                  <text x="15" y="27" className="studio-node-title">
                    {i + 1}. {nodeName(n)}
                  </text>
                  <text x="15" y="51">
                    {(
                      n.element?.name ||
                      (n.kind === 'end' ? (n.result === 'failure' ? 'Ошибка' : 'Успех') : 'Выберите элемент')
                    ).slice(0, 22)}
                  </text>
                  <text x="15" y="81" className="studio-node-subtitle">
                    {graph.entry === n.id
                      ? 'Вход в сценарий'
                      : n.kind === 'end'
                        ? 'Конец маршрута'
                        : outgoing(n).filter((f) => !!n[f]).length +
                          ' / ' +
                          outgoing(n).length +
                          ' переходов'}
                  </text>
                </g>
              );
            })}
          </svg>
        </div>
      )}
    </div>
  );
}
function GraphEditor(props: PageProps & { catalog: Catalog; active: boolean; draft?: SavedGraph }) {
  const saved = useResource<SavedGraph[]>('/guest-scenario-graph-drafts', props),
    m = useMutation(props),
    first = props.catalog.dialogs[0]?.id || 'sound';
  const source = props.draft;
  const [key, setKey] = useState(() => source?.key ?? guid()),
    [revision, setRevision] = useState(source?.revision || 0),
    [description, setDescription] = useState(source?.autoDescription ? '' : source?.description || ''),
    [graph, setGraph] = useState<Graph>(() => ({
      schema: 2,
      id: 'graph-' + (source?.key || guid()),
      name: source?.autoName ? '' : source?.name || '',
      dialog: source?.dialog || first,
      entry: source?.entry || '',
      nodes: source?.nodes || [],
    }));
  const [positions, setPositions] = useState<Position[]>(source?.positions || []),
    [selected, setSelected] = useState(''),
    [reveal, setReveal] = useState<{ id: string; sequence: number } | null>(null);
  function revealNode(id: string) {
    setSelected(id);
    setReveal((old) => ({ id, sequence: (old?.sequence || 0) + 1 }));
  }
  const currentPositions = graph.nodes.map(
    (n, i) =>
      positions.find((p) => p.nodeId === n.id) || {
        nodeId: n.id,
        x: 40 + (i % 4) * 320,
        y: 40 + Math.floor(i / 4) * 205,
      },
  );
  const selectedNode = graph.nodes.some((n) => n.id === selected) ? selected : graph.nodes[0]?.id || '';
  const [validation, setValidation] = useState<Validation | null>(null),
    [simulation, setSimulation] = useState<Simulation | null>(null),
    [observations, setObservations] = useState<Observation[]>([]);
  const dialog = props.catalog.dialogs.find((d) => d.id === graph.dialog);
  const issues = inspectGraph(graph, dialog);
  const [linkMode, setLinkMode] = useState<{ source: string; field: EdgeField } | null>(null);
  function selectNode(id: string) {
    if (linkMode) {
      const source = graph.nodes.find((n) => n.id === linkMode.source),
        target = graph.nodes.find((n) => n.id === id);
      if (
        !source ||
        !target ||
        source.id === target.id ||
        (source.kind === 'action' && source.element?.kind === 'button' && target.kind !== 'end')
      )
        return;
      node(source.id, { [linkMode.field]: id });
      setSelected(source.id);
      setLinkMode(null);
      return;
    }
    setSelected(id);
  }
  async function template(withCondition: boolean) {
    if (graph.nodes.length && !(await askConfirm('Заменить текущий граф готовым шаблоном?'))) return;
    const nodes = graphTemplate(dialog, withCondition);
    if (!nodes.length) return;
    setPositions([]);
    setLinkMode(null);
    setSelected(nodes[0].id);
    edit({ ...graph, entry: nodes[0].id, nodes });
  }
  function edit(g: Graph) {
    setGraph(g);
    setReveal(null);
    setLinkMode(null);
    setValidation(null);
    setSimulation(null);
    setObservations([]);
  }
  function node(id: string, patch: Partial<Node>) {
    edit({ ...graph, nodes: graph.nodes.map((n) => (n.id === id ? { ...n, ...patch } : n)) });
  }
  function create(kind: Node['kind'], choice?: Step) {
    if (graph.nodes.length >= 12) return;
    const id = 'node-' + guid().slice(0, 12),
      element = choice ?? elements(dialog)[0];
    if (kind !== 'end' && !element) return;
    const n: Node =
      kind === 'end'
        ? { id, kind, result: 'success' }
        : kind === 'condition'
          ? { id, kind, element, whenTrue: null, whenFalse: null }
          : { id, kind, element, timeoutMs: 5000, next: null, onFailure: null, onTimeout: null };
    edit({ ...graph, entry: graph.entry || (kind !== 'end' ? id : ''), nodes: [...graph.nodes, n] });
    setSelected(id);
  }
  function link(n: Node, field: EdgeField, label: string) {
    return (
      <div className="studio-link-row">
        <label>
          {label}
          <select
            value={n[field] || ''}
            disabled={m.busy}
            onChange={(e) => node(n.id, { [field]: e.target.value || null })}
          >
            <option value="">Нет связи</option>
            {graph.nodes
              .filter(
                (x) =>
                  x.id !== n.id &&
                  (!(n.kind === 'action' && n.element?.kind === 'button') ||
                    x.kind === 'end' ||
                    x.id === n[field]),
              )
              .map((x) => (
                <option key={x.id} value={x.id}>
                  {graph.nodes.indexOf(x) + 1}. {nodeName(x)} · {x.element?.name || x.result || ''}
                </option>
              ))}
          </select>
        </label>
        <button
          type="button"
          className="secondary"
          aria-label={'Соединить: ' + label}
          aria-pressed={linkMode?.source === n.id && linkMode.field === field}
          disabled={
            m.busy ||
            !graph.nodes.some(
              (x) =>
                x.id !== n.id && (!(n.kind === 'action' && n.element?.kind === 'button') || x.kind === 'end'),
            )
          }
          onClick={() => setLinkMode({ source: n.id, field })}
        >
          <ArrowUpRight size={16} aria-hidden="true" />
        </button>
      </div>
    );
  }
  async function load(d: SavedGraph) {
    if (!(await askConfirm('Заменить текущий граф сохранённым черновиком?'))) return;
    setKey(d.key);
    setRevision(d.revision);
    setDescription(d.autoDescription ? '' : d.description);
    setPositions(d.positions);
    setSelected('');
    edit({
      schema: 2,
      id: 'graph-' + d.key,
      name: d.autoName ? '' : d.name,
      dialog: d.dialog,
      entry: d.entry || '',
      nodes: d.nodes,
    });
  }
  const named = () => ({ ...graph, name: graph.name.trim() || 'Гостевой сценарий' });
  async function save(copy = false) {
    await m.run(async () => {
      const id = copy ? guid() : key;
      const r = await writeAdmin<SavedGraph>('/guest-scenario-graph-drafts', props.session, {
        key: id,
        revision: copy ? 0 : revision,
        name: graph.name.trim() || null,
        description: description.trim() || null,
        dialog: graph.dialog,
        entry: graph.entry || null,
        nodes: graph.nodes,
        positions: currentPositions,
      });
      setKey(r.key);
      setRevision(r.revision);
      edit({ ...graph, id: 'graph-' + r.key });
      saved.refresh();
      m.setNotice('Черновик графа сохранён.');
    });
  }
  async function validate() {
    await m.run(async () => {
      setValidation(null);
      setSimulation(null);
      setObservations([]);
      const result = await writeAdmin<Validation>('/guest-scenario-graph/validate', props.session, named());
      setValidation(result);
      if (result.valid) m.setNotice('Граф прошёл серверную проверку.');
      else m.setError(result.error || 'Граф содержит ошибки.');
    });
  }
  async function simulate(next: Observation[]) {
    await m.run(async () => {
      const result = await writeAdmin<Simulation>('/guest-scenario-graph/simulate', props.session, {
        graph: named(),
        observations: next,
      });
      setObservations(next);
      setSimulation(result);
    });
  }
  const waiting = graph.nodes.find((n) => n.id === simulation?.waitingFor);
  return (
    <section className="settings-card settings-form">
      <div className="studio-shortcuts">
        {props.active && (
          <StudioConnect
            {...props}
            key={graph.dialog}
            dialog={dialog}
            disabled={m.busy || graph.nodes.length >= 12}
            add={(step) => create('action', step)}
          />
        )}
        <details className="graph-settings">
          <summary>Шаблоны, название и сохранённые графы · {graph.name || 'Без названия'}</summary>
          <div className="studio-template-grid">
            <button
              type="button"
              className="studio-template"
              disabled={m.busy || !elements(dialog).length}
              onClick={() => template(false)}
            >
              <strong>Быстрый сценарий</strong>
              <small>Действие → успех / ошибка / таймаут</small>
            </button>
            <button
              type="button"
              className="studio-template"
              disabled={m.busy || !elements(dialog).length}
              onClick={() => template(true)}
            >
              <strong>Проверка и действие</strong>
              <small>Условие → действие → результат</small>
            </button>
          </div>
          <div className="toolbar">
            <button
              className="secondary"
              disabled={m.busy}
              onClick={async () => {
                if (await askConfirm('Создать новый граф?')) {
                  const id = guid();
                  setKey(id);
                  setRevision(0);
                  setDescription('');
                  setPositions([]);
                  setSelected('');
                  edit({ schema: 2, id: 'graph-' + id, name: '', dialog: first, entry: '', nodes: [] });
                }
              }}
            >
              Новый граф
            </button>
            <button className="secondary" disabled={m.busy} onClick={() => void save(true)}>
              Сохранить копию
            </button>
          </div>
          <div className="studio-properties">
            <label>
              Сохранённые графы
              <select
                value=""
                disabled={m.busy}
                onChange={(e) => {
                  const d = saved.data?.find((x) => x.key === e.target.value);
                  if (d) load(d);
                }}
              >
                <option value="">Открыть</option>
                {saved.data?.map((d) => (
                  <option key={d.key} value={d.key}>
                    {d.name} · r{d.revision}
                  </option>
                ))}
              </select>
            </label>
            <label>
              Название
              <input
                value={graph.name}
                maxLength={80}
                disabled={m.busy}
                onChange={(e) => edit({ ...graph, name: e.target.value })}
              />
            </label>
            <details>
              <summary>Описание</summary>
              <label>
                Описание
                <textarea
                  rows={2}
                  maxLength={500}
                  value={description}
                  disabled={m.busy}
                  onChange={(e) => setDescription(e.target.value)}
                />
              </label>
            </details>
            <label>
              Окно
              <select
                value={graph.dialog}
                disabled={m.busy}
                onChange={async (e) => {
                  const dialog = e.target.value;
                  if (!graph.nodes.length || (await askConfirm('Смена окна очистит узлы.'))) {
                    setPositions([]);
                    setSelected('');
                    edit({ ...graph, dialog, entry: '', nodes: [] });
                  }
                }}
              >
                {props.catalog.dialogs.map((d) => (
                  <option key={d.id} value={d.id}>
                    {d.name}
                  </option>
                ))}
              </select>
            </label>
          </div>
        </details>
      </div>
      <div className="studio-add">
        <div className="toolbar">
          {(
            [
              ['action', 'Действие'],
              ['condition', 'Условие'],
              ['end', 'Завершение'],
            ] as const
          ).map(([k, label]) => (
            <button
              className="secondary"
              key={k}
              disabled={m.busy || graph.nodes.length >= 12}
              onClick={() => create(k)}
            >
              + {label}
            </button>
          ))}
        </div>
        <label>
          Вход
          <select
            aria-label="Входной узел"
            value={graph.entry}
            disabled={m.busy}
            onChange={(e) => edit({ ...graph, entry: e.target.value })}
          >
            <option value="">Выберите узел</option>
            {graph.nodes
              .filter((n) => n.kind !== 'end')
              .map((n) => (
                <option key={n.id} value={n.id}>
                  {graph.nodes.indexOf(n) + 1}. {nodeName(n)}
                </option>
              ))}
          </select>
        </label>
      </div>
      {linkMode && (
        <div className="studio-link-prompt" role="status">
          <span>Выберите на графе целевой узел для перехода «{edgeTitle(linkMode.field)}».</span>
          <button type="button" className="secondary" onClick={() => setLinkMode(null)}>
            Отмена связи
          </button>
        </div>
      )}
      <div className="studio-workbench">
        <GraphCanvas
          graph={graph}
          positions={currentPositions}
          selected={selectedNode}
          onSelect={selectNode}
          disabled={m.busy}
          onReset={() => setPositions([])}
          onArrange={() => setPositions(routePositions(graph))}
          reveal={reveal}
          simulation={simulation}
          onMove={(id, x, y) =>
            setPositions((prev) => [...prev.filter((p) => p.nodeId !== id), { nodeId: id, x, y }])
          }
        />
        <div className="studio-inspector">
          <p className="eyebrow">ПАРАМЕТРЫ УЗЛА</p>
          {!selectedNode && <p>Выберите или добавьте узел.</p>}
          {graph.nodes
            .filter((n) => n.id === selectedNode)
            .map((n) => (
              <article className="settings-card" key={n.id}>
                <div className="section-heading">
                  <strong>
                    {n.kind === 'action' ? 'Действие' : n.kind === 'condition' ? 'Условие' : 'Завершение'}
                    {graph.entry === n.id ? ' · вход' : ''}
                  </strong>
                  <button
                    className="secondary"
                    disabled={m.busy}
                    onClick={() =>
                      edit({
                        ...graph,
                        entry: graph.entry === n.id ? '' : graph.entry,
                        nodes: graph.nodes
                          .filter((x) => x.id !== n.id)
                          .map((x) => ({
                            ...x,
                            next: x.next === n.id ? null : x.next,
                            onFailure: x.onFailure === n.id ? null : x.onFailure,
                            onTimeout: x.onTimeout === n.id ? null : x.onTimeout,
                            whenTrue: x.whenTrue === n.id ? null : x.whenTrue,
                            whenFalse: x.whenFalse === n.id ? null : x.whenFalse,
                          })),
                      })
                    }
                  >
                    Удалить
                  </button>
                </div>
                <small>
                  Шаг {graph.nodes.indexOf(n) + 1} из {graph.nodes.length}
                </small>
                {n.kind !== 'end' && (
                  <ElementPicker
                    dialog={dialog}
                    value={n.element}
                    disabled={m.busy}
                    onChange={(element) => node(n.id, { element })}
                  />
                )}
                {n.kind === 'action' && (
                  <>
                    <label>
                      Таймаут, мс
                      <input
                        type="number"
                        min={1000}
                        max={15000}
                        value={n.timeoutMs ?? 5000}
                        disabled={m.busy}
                        onChange={(e) => node(n.id, { timeoutMs: e.target.valueAsNumber })}
                      />
                    </label>
                    {link(n, 'next', 'Успех')}
                    {link(n, 'onFailure', 'Ошибка')}
                    {link(n, 'onTimeout', 'Таймаут')}
                  </>
                )}
                {n.kind === 'condition' && (
                  <>
                    {link(n, 'whenTrue', 'Истина')}
                    {link(n, 'whenFalse', 'Ложь')}
                  </>
                )}
                {n.kind === 'end' && (
                  <label>
                    Результат
                    <select
                      value={n.result || 'success'}
                      disabled={m.busy}
                      onChange={(e) =>
                        node(n.id, { result: e.target.value === 'failure' ? 'failure' : 'success' })
                      }
                    >
                      <option value="success">Успех</option>
                      <option value="failure">Ошибка</option>
                    </select>
                  </label>
                )}
              </article>
            ))}
        </div>
      </div>
      <section className="studio-checks">
        <div className="section-heading">
          <div>
            <h3>Готовность графа</h3>
            <p>Локальные подсказки не заменяют серверную проверку.</p>
          </div>
          <strong className={issues.length ? 'partial-connection' : 'online'}>
            {issues.length ? 'Замечаний: ' + issues.length : 'Основные связи заполнены'}
          </strong>
        </div>
        {issues.length > 0 && (
          <div className="studio-issue-list">
            {issues.map((issue) =>
              issue.nodeId ? (
                <button
                  type="button"
                  className="secondary studio-issue"
                  key={issue.id}
                  disabled={m.busy}
                  onClick={() => {
                    setLinkMode(null);
                    revealNode(issue.nodeId!);
                  }}
                >
                  {issue.text}
                </button>
              ) : (
                <p key={issue.id}>{issue.text}</p>
              ),
            )}
          </div>
        )}
        {validation && (
          <p role="status">
            {validation.valid ? 'Сервер подтвердил граф.' : validation.error || 'Сервер отклонил граф.'}
          </p>
        )}
      </section>
      <div className="toolbar">
        <button disabled={m.busy} onClick={() => void save()}>
          Сохранить · r{revision}
        </button>
        <button
          className="secondary"
          disabled={m.busy || graph.nodes.length < 2}
          onClick={() => void validate()}
        >
          Проверить граф
        </button>
        <button
          className="secondary"
          disabled={m.busy || !validation?.valid}
          onClick={() => void simulate([])}
        >
          Симуляция
        </button>
        <button
          className="secondary"
          disabled={m.busy || !validation?.valid}
          onClick={() => download(graph.id + '.unsigned.json', named())}
        >
          Выгрузить граф на подпись
        </button>
      </div>
      {validation?.valid && (
        <p>
          Максимум действий: {validation.longestActions} · ожидание: {validation.longestTimeoutMs} мс
        </p>
      )}
      {simulation && (
        <div className="settings-card">
          <div className="section-heading">
            <h4>Симуляция · {outcomeLabel[simulation.state] || simulation.state}</h4>
            <div className="toolbar">
              <button
                type="button"
                className="secondary"
                disabled={m.busy || !observations.length}
                onClick={() => void simulate(observations.slice(0, -1))}
              >
                Предыдущий шаг
              </button>
              <button type="button" className="secondary" disabled={m.busy} onClick={() => void simulate([])}>
                Начать заново
              </button>
            </div>
          </div>
          <p>
            Действий: {simulation.actionCount} · бюджет ожидания: {simulation.timeoutBudgetMs} мс
          </p>
          <div className="studio-trace" aria-label="Маршрут симуляции">
            {simulation.trace.map((s, i) => {
              const n = graph.nodes.find((n) => n.id === s.nodeId);
              return (
                <button
                  type="button"
                  className="secondary"
                  key={i}
                  disabled={!n || m.busy}
                  onClick={() => revealNode(s.nodeId)}
                >
                  {graph.nodes.findIndex((n) => n.id === s.nodeId) + 1}.{' '}
                  {n ? nodeName(n) : 'Неизвестный узел'} · {outcomeLabel[s.outcome] || s.outcome} →{' '}
                  {s.next ? 'узел ' + (graph.nodes.findIndex((n) => n.id === s.next) + 1) : 'конец'}
                </button>
              );
            })}
          </div>
          {waiting && (
            <div className="toolbar">
              {(waiting.kind === 'condition' ? ['true', 'false'] : ['success', 'failure', 'timeout']).map(
                (outcome) => (
                  <button
                    className="secondary"
                    key={outcome}
                    disabled={m.busy}
                    onClick={() => void simulate([...observations, { nodeId: waiting.id, outcome }])}
                  >
                    {outcomeLabel[outcome] || outcome}
                  </button>
                ),
              )}
            </div>
          )}
        </div>
      )}
      <Feedback error={saved.error || m.error} notice={m.notice} />
    </section>
  );
}
function SignedLibrary(props: PageProps) {
  const [kind, setKind] = useState<'linear' | 'graph'>('linear'),
    [file, setFile] = useState<File | null>(null),
    [preview, setPreview] = useState<unknown>(null),
    [assignment, setAssignment] = useState<{ row: LibraryRow; ids: string[] } | null>(null),
    m = useMutation(props),
    epoch = useRef(0);
  const fleet = useFleet<Station>(props, 0),
    linear = useResource<LinearLibrary>('/guest-scenario-library', props),
    graphs = useResource<GraphLibrary>('/guest-graph-library', props);
  const path = kind === 'linear' ? '/guest-scenario-library' : '/guest-graph-library',
    keyId = kind === 'linear' ? linear.data?.keyId : graphs.data?.keyId;
  const rows: LibraryRow[] =
    kind === 'linear'
      ? (linear.data?.scenarios || []).map((x) => ({
          ...x.scenario,
          agentIds: x.agentIds,
          revoked: x.revoked,
          verified: x.verified,
          keyId: x.keyId,
          body: x.scenario,
        }))
      : (graphs.data?.graphs || []).map((x) => ({
          ...x.graph,
          expiresAt: x.expiresAt,
          agentIds: x.agentIds,
          revoked: x.revoked,
          verified: x.verified,
          keyId: x.keyId,
          body: x.graph,
        }));
  function reset() {
    epoch.current++;
    setFile(null);
    setPreview(null);
    setAssignment(null);
  }
  function refresh() {
    linear.refresh();
    graphs.refresh();
  }
  async function choose(f?: File) {
    const id = ++epoch.current;
    setFile(null);
    setPreview(null);
    if (!f) return;
    try {
      if (f.size > limits.signedScenario) throw Error('Максимальный размер — 16 КиБ.');
      const data = JSON.parse(await f.text());
      if (
        !data ||
        typeof data !== 'object' ||
        typeof data.signature !== 'string' ||
        typeof data.keyId !== 'string' ||
        !data[kind === 'linear' ? 'scenario' : 'graph']
      )
        throw Error('Требуется подписанный JSON-конверт.');
      if (id === epoch.current) {
        setFile(f);
        setPreview(data);
      }
    } catch (e) {
      if (id === epoch.current) m.setError(messageOf(e));
    }
  }
  async function publish() {
    if (
      !file ||
      !keyId ||
      !(await askConfirm('Опубликовать подписанный сценарий? Сервер проверит подпись и ограничения.'))
    )
      return;
    await m.run(async () => {
      await adminTransfer(path, props.session.token, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: await file.text(),
      });
      reset();
      refresh();
      m.setNotice('Подписанный сценарий опубликован.');
    });
  }
  return (
    <section className="settings-card settings-form">
      <h3>Подписанная библиотека</h3>
      <p>Подпись выполняется отдельно, доверенный закрытый ключ не передаётся в браузер.</p>
      <div className="toolbar">
        <select
          value={kind}
          disabled={m.busy}
          onChange={(e) => {
            reset();
            setKind(e.target.value === 'graph' ? 'graph' : 'linear');
          }}
        >
          <option value="linear">Линейные</option>
          <option value="graph">Графы</option>
        </select>
      </div>
      <code className="break-code">{keyId || 'Доверенный ключ не настроен'}</code>
      <label>
        Импорт подписанного файла
        <input
          type="file"
          accept=".json,application/json"
          disabled={m.busy || !keyId}
          onChange={(e) => {
            void choose(e.target.files?.[0]);
            e.target.value = '';
          }}
        />
      </label>
      {file && (
        <>
          <p>{file.name}</p>
          <pre className="job-result">{JSON.stringify(preview, null, 2)}</pre>
          <button disabled={m.busy} onClick={() => void publish()}>
            Опубликовать
          </button>
        </>
      )}
      {rows.map((x) => (
        <article className="settings-card" key={x.id}>
          <div className="section-heading">
            <strong>{x.name}</strong>
            <span>{x.revoked ? 'Отозван' : x.verified ? 'Подпись подтверждена' : 'Недоступен'}</span>
          </div>
          <p>
            {x.dialog} · до {date(x.expiresAt)} · {x.agentIds.length} ПК
          </p>
          <details>
            <summary>Содержимое</summary>
            <pre className="job-result">{JSON.stringify(x.body, null, 2)}</pre>
          </details>
          <div className="toolbar">
            <button
              className="secondary"
              disabled={m.busy || !x.verified}
              onClick={() => setAssignment({ row: x, ids: [...x.agentIds] })}
            >
              Назначить ПК
            </button>
            <button
              className="secondary"
              disabled={m.busy || x.revoked}
              onClick={async () => {
                if (await askConfirm('Отозвать ' + x.name + '?'))
                  void m.run(async () => {
                    await writeAdmin(path + '/' + encodeURIComponent(x.id) + '/revoke', props.session, {
                      confirmed: true,
                    });
                    setAssignment(null);
                    refresh();
                  });
              }}
            >
              Отозвать
            </button>
          </div>
        </article>
      ))}
      {assignment && (
        <div className="settings-card">
          <h3>Назначение · {assignment.row.name}</h3>
          <ScenarioTargets
            {...props}
            stations={fleet.data || []}
            allowed={(s) => s.online}
            selected={assignment.ids}
            change={(ids) => setAssignment({ ...assignment, ids })}
            disabled={m.busy}
          />
          <div className="toolbar">
            <button
              disabled={
                m.busy ||
                !!fleet.error ||
                assignment.ids.length > 100 ||
                assignment.ids.some(
                  (id) =>
                    !assignment.row.agentIds.includes(id) &&
                    !fleet.data?.some((s) => s.online && s.id === id),
                )
              }
              onClick={async () => {
                if (await askConfirm('Сохранить назначение на ' + assignment.ids.length + ' ПК?'))
                  void m.run(async () => {
                    await writeAdmin(
                      path + '/' + encodeURIComponent(assignment.row.id) + '/assign',
                      props.session,
                      { confirmed: true, agentIds: assignment.ids, expected: assignment.row.agentIds },
                    );
                    setAssignment(null);
                    refresh();
                    m.setNotice('Назначение сохранено.');
                  });
              }}
            >
              Сохранить
            </button>
            <button className="secondary" disabled={m.busy} onClick={() => setAssignment(null)}>
              Отмена
            </button>
          </div>
        </div>
      )}
      <Feedback error={linear.error || graphs.error || fleet.error || m.error} notice={m.notice} />
    </section>
  );
}
type Page =
  | { kind: 'flow'; draft?: SavedRecording }
  | { kind: 'linear'; draft?: SavedLinear }
  | { kind: 'graph'; draft?: SavedGraph }
  | { kind: 'signed' | 'app' | 'installer' };
const createOptions: [string, LucideIcon, Page][] = [
  ['Системное окно', AppWindow, { kind: 'linear' }],
  ['С условиями', GitBranch, { kind: 'graph' }],
  ['Получить элементы окна', ScanSearch, { kind: 'app' }],
];
const publicationOptions: [string, LucideIcon, Page][] = [
  ['Подписанные сценарии', FileCheck2, { kind: 'signed' }],
  ['Установщики', Package, { kind: 'installer' }],
];

function StudioMenu({
  title,
  icon: Icon,
  options,
  open,
}: {
  title: string;
  icon: LucideIcon;
  options: typeof createOptions;
  open: (page: Page) => void;
}) {
  const id = useId(),
    root = useRef<HTMLDivElement>(null),
    toggle = useRef<HTMLButtonElement>(null);
  const [side, setSide] = useState<'above' | 'below' | null>(null);
  const items = () => root.current?.querySelectorAll<HTMLButtonElement>('[role=group] button');
  function show() {
    toggle.current?.focus({ preventScroll: true });
    const button = toggle.current?.getBoundingClientRect();
    setSide(
      button && window.innerHeight - button.bottom < 180 && button.top > window.innerHeight - button.bottom
        ? 'above'
        : 'below',
    );
  }
  useEffect(() => {
    if (!side) return;
    function outside(e: Event) {
      if (root.current && !e.composedPath().includes(root.current)) setSide(null);
    }
    document.addEventListener('pointerdown', outside);
    document.addEventListener('focusin', outside);
    return () => {
      document.removeEventListener('pointerdown', outside);
      document.removeEventListener('focusin', outside);
    };
  }, [side]);
  return (
    <div
      ref={root}
      className="studio-menu"
      onKeyDown={(event) => {
        if (event.key === 'Escape' && side) {
          event.preventDefault();
          event.stopPropagation();
          setSide(null);
          toggle.current?.focus();
          return;
        }
        if (!['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(event.key)) return;
        if (!side && (event.key === 'ArrowDown' || event.key === 'ArrowUp')) {
          event.preventDefault();
          show();
          const target = event.key === 'ArrowDown' ? 0 : options.length - 1;
          requestAnimationFrame(() => items()?.[target]?.focus());
          return;
        }
        const buttons = items();
        if (!buttons?.length) return;
        event.preventDefault();
        const index = Array.from(buttons).findIndex((button) => button === event.target);
        const target =
          event.key === 'Home'
            ? 0
            : event.key === 'End'
              ? buttons.length - 1
              : event.key === 'ArrowDown'
                ? (index + 1) % buttons.length
                : index <= 0
                  ? buttons.length - 1
                  : index - 1;
        buttons[target].focus();
      }}
    >
      <button
        type="button"
        ref={toggle}
        aria-controls={side ? id : undefined}
        aria-expanded={!!side}
        className="secondary studio-menu-trigger"
        onClick={() => (side ? setSide(null) : show())}
      >
        <Icon size={16} aria-hidden="true" />
        {title}
        <ChevronDown size={15} aria-hidden="true" />
      </button>
      {side && (
        <div id={id} role="group" aria-label={title} className="studio-menu-items" data-side={side}>
          {options.map(([name, ItemIcon, page]) => (
            <button type="button" key={name} onClick={() => open(page)}>
              <ItemIcon size={17} aria-hidden="true" />
              {name}
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
export function ScenarioStudio(props: PageProps) {
  const [page, open] = useState<Page | null>(null),
    [filter, setFilter] = useState('');
  const catalog = useResource<Catalog>('/guest-scenario-catalog', props);
  const recorded = useResource<SavedRecording[]>(page ? null : '/recordings', props, timing.poll.fleet);
  const linear = useResource<SavedLinear[]>(page ? null : '/guest-scenario-drafts', props, timing.poll.fleet);
  const graphs = useResource<SavedGraph[]>(
    page ? null : '/guest-scenario-graph-drafts',
    props,
    timing.poll.fleet,
  );
  const back = () => open(null);
  if (page?.kind === 'flow') return <RecordingPanel {...props} back={back} draft={page.draft} />;
  if (page)
    return (
      <section className="panel settings-form studio-page">
        <button className="secondary studio-back" onClick={back}>
          <ArrowLeft size={16} />К сценариям
        </button>
        {page.kind === 'app' ? (
          <ApplicationDraft {...props} active />
        ) : page.kind === 'signed' ? (
          <SignedLibrary {...props} />
        ) : page.kind === 'installer' ? (
          <AssetsPanel {...props} />
        ) : !catalog.data ? (
          <Feedback error={catalog.error} />
        ) : page.kind === 'linear' ? (
          <LinearEditor {...props} draft={page.draft} active catalog={catalog.data} />
        ) : page.kind === 'graph' ? (
          <GraphEditor {...props} draft={page.draft} active catalog={catalog.data} />
        ) : null}
      </section>
    );
  const dialog = (id: string) => catalog.data?.dialogs.find((d) => d.id === id)?.name || id;
  const rows = [
    ...(recorded.data || []).map((d) => ({
      key: d.key,
      name: d.name,
      app: d.application || (d.target === 'free' ? 'Несколько окон' : dialog(d.target)),
      steps: d.steps.length,
      type: d.sha256 ? 'Установщик' : d.target === 'free' ? 'Свободный режим' : 'Запись',
      updated: d.updatedAt,
      show: () => open({ kind: 'flow', draft: d }),
    })),
    ...(linear.data || []).map((d) => ({
      key: d.key,
      name: d.name,
      app: dialog(d.dialog),
      steps: d.steps.length,
      type: 'Системное окно',
      updated: d.updatedAt,
      show: () => open({ kind: 'linear', draft: d }),
    })),
    ...(graphs.data || []).map((d) => ({
      key: d.key,
      name: d.name,
      app: dialog(d.dialog),
      steps: d.nodes.length,
      type: 'С условиями',
      updated: d.updatedAt,
      show: () => open({ kind: 'graph', draft: d }),
    })),
  ]
    .filter((x) => (x.name + ' ' + x.app).toLowerCase().includes(filter.trim().toLowerCase()))
    .sort((a, b) => b.updated.localeCompare(a.updated));
  const error = recorded.error || linear.error || graphs.error || catalog.error;
  return (
    <section className="panel studio-catalog">
      <div className="section-heading">
        <h2>Студия сценариев</h2>
        <button onClick={() => open({ kind: 'flow' })}>
          <CircleDot size={17} />
          Записать сценарий
        </button>
      </div>
      <div className="studio-tools">
        <label className="studio-search">
          <Search size={16} aria-hidden="true" />
          <input
            type="search"
            aria-label="Поиск сценария"
            value={filter}
            onChange={(e) => setFilter(e.target.value)}
            placeholder="Название или приложение"
          />
        </label>
        <StudioMenu title="Создать вручную" icon={Plus} options={createOptions} open={open} />
        <StudioMenu title="Публикации" icon={Library} options={publicationOptions} open={open} />
      </div>
      <Feedback error={error} />
      <LightingScenarios {...props} filter={filter} />
      {rows.length > 0 && (
        <DataTable key={filter} listOnly columns={['Сценарий', 'Приложение', 'Тип', 'Шаги', 'Изменён']}>
          {rows.map((x) => (
            <tr key={x.type + x.key}>
              <td>
                <button className="secondary studio-link" onClick={x.show}>
                  <Workflow size={16} />
                  {x.name}
                  <ChevronRight size={14} />
                </button>
              </td>
              <td>{x.app}</td>
              <td>{x.type}</td>
              <td>{x.steps}</td>
              <td>{date(x.updated)}</td>
            </tr>
          ))}
        </DataTable>
      )}
      {!rows.length && !error && !filter && (
        <div className="rec-empty">
          <Workflow size={30} />
          <b>{recorded.loading ? 'Загрузка…' : 'Нет пользовательских сценариев'}</b>
          <span>Запишите действия на ПК или начните с шаблона системного окна.</span>
        </div>
      )}
    </section>
  );
}

const scanHints: Record<string, string> = {
  'studio-busy':
    'Агент занят. Дождитесь окончания операции или завершения гостевого сеанса и повторите чтение окна.',
  'studio-focus': 'Оставьте нужное окно на переднем плане и проверьте тип окна в редакторе.',
  'uia-unsupported':
    'FlaUI запущен, но окно не поддерживает запрошенное свойство UI Automation. Проверьте, доступны ли элементы окна для чтения.',
  'studio-interrupted': 'Исполнитель FlaUI не подтвердил чтение. Проверьте сеанс Windows и журнал Agent.',
  'studio-incomplete':
    'Agent не успел прочитать всё окно в пределах лимитов. Откройте нужный диалог отдельно.',
  'studio-empty': 'FlaUI прочитал окно, но не нашёл доступных кнопок или вкладок с уникальными названиями.',
};
interface ConnectedWindow {
  dialog: string;
  pid: number;
  controls: Step[];
  application?: string;
}
type Frame = { at: string; window: ConnectedWindow };
function StudioConnect({
  dialog,
  disabled,
  add,
  ...props
}: PageProps & { dialog?: Dialog; disabled: boolean; add: (step: Step, snapshot: ConnectedWindow) => void }) {
  const application = dialog?.id === 'application';
  const [open, setOpen] = useState(application),
    [pc, setPc] = useState(''),
    [mode, run] = useState<'once' | 'watch' | null>(null);
  const [history, remember] = useState<Frame[]>([]),
    [chosen, pick] = useState(-1);
  const [error, setError] = useState(''),
    [scanHint, setScanHint] = useState(''),
    [query, filter] = useState('');
  const fleet = useResource<Station[]>(open ? '/agents' : null, props);
  const { session, onExpire } = props;
  const index = chosen < 0 ? history.length - 1 : chosen;
  const frame = history[index],
    previous = history[index - 1],
    windowData = frame?.window;
  const matches =
    windowData?.controls.filter((x) =>
      x.name.toLocaleLowerCase().includes(query.trim().toLocaleLowerCase()),
    ) ?? [];
  const same = (a: Step, b: Step) => a.kind === b.kind && a.name === b.name;
  const changed = previous && windowData && previous.window.pid === windowData.pid;
  const added = changed
    ? windowData.controls.filter((x) => !previous.window.controls.some((y) => same(x, y)))
    : [];
  const removed = changed
    ? previous.window.controls.filter((x) => !windowData.controls.some((y) => same(x, y)))
    : [];
  function reset() {
    remember([]);
    pick(-1);
    setError('');
    setScanHint('');
    filter('');
  }
  useEffect(() => {
    reset();
    run(null);
  }, [pc, dialog?.id]);
  useEffect(() => {
    if (!pc || !dialog || !mode || !open) return;
    const path = '/agents/' + pc + '/process-view';
    const id = dialog.id,
      watch = mode === 'watch';
    const deadline = Date.now() + (watch ? 60000 : 25000);
    const controller = new AbortController();
    let active = true,
      timer = 0,
      lease = guid(),
      checks = 0;
    async function release() {
      const old = lease;
      lease = '';
      if (old) await writeAdmin(path + '/stop', session, { leaseId: old }).catch(() => {});
    }
    function stop() {
      active = false;
      controller.abort();
      run(null);
    }
    function timeout() {
      if (!checks) setError('Не удалось получить окно. Проверьте активное приложение на ПК.');
      stop();
    }
    const expiry = window.setTimeout(timeout, deadline - Date.now());
    async function inspect() {
      if (!active || document.hidden || Date.now() >= deadline) {
        stop();
        return;
      }
      if (!lease) lease = guid();
      try {
        const report = await writeAdmin<{ window?: ConnectedWindow; result?: string | null; at?: string }>(
          path,
          session,
          { leaseId: lease, studioDialog: id },
          controller.signal,
        );
        if (!active) return;
        if (report.window?.dialog === id) {
          const result = { at: report.at || new Date().toISOString(), window: report.window };
          remember((old) => {
            const last = old.at(-1)?.window;
            return last && JSON.stringify(last) === JSON.stringify(result.window) ? old : [...old, result];
          });
          checks++;
          // Each observation uses a new read-only lease. End the old one before
          // requesting a new foreground snapshot, including on hidden tabs.
          await release();
          if (!active) return;
          if (!watch || checks >= 12) {
            stop();
            return;
          }
          setScanHint('Наблюдение · проверок ' + checks + ' из 12');
          timer = window.setTimeout(inspect, 4800);
          return;
        }
        const reason = report.result || '';
        const hint = Object.hasOwn(scanHints, reason) ? scanHints[reason] : '';
        if (hint && reason !== 'studio-busy' && reason !== 'studio-focus') {
          setError(hint);
          stop();
          return;
        }
        setScanHint(hint);
        timer = window.setTimeout(inspect, 1500);
      } catch (e) {
        if (active) {
          if (e instanceof ApiError && e.status === 401) onExpire();
          setError(messageOf(e));
          stop();
        }
      }
    }
    function hide() {
      if (document.hidden) stop();
    }
    document.addEventListener('visibilitychange', hide);
    void inspect();
    return () => {
      active = false;
      controller.abort();
      clearTimeout(timer);
      clearTimeout(expiry);
      document.removeEventListener('visibilitychange', hide);
      void release();
    };
  }, [pc, mode, open, dialog?.id, session, onExpire]);
  const canRead = !!pc && !!dialog && !fleet.error && fleet.data?.some((p) => p.id === pc && p.online);
  return (
    <details
      className="studio-connect"
      open={open}
      onToggle={(e) => {
        setOpen(e.currentTarget.open);
        if (!e.currentTarget.open) {
          run(null);
          reset();
        }
      }}
    >
      <summary>Подключиться к открытому окну · {dialog?.name}</summary>
      <p>
        FlaUI читает кнопки и вкладки активного окна. Выбор элемента добавляет шаг в черновик. На ПК ничего не
        нажимается.
      </p>
      <div className="toolbar">
        <label>
          ПК для подключения
          <select value={pc} disabled={!!mode} onChange={(e) => setPc(e.target.value)}>
            <option value="">Выберите станцию</option>
            {fleet.data
              ?.filter((p) => p.online)
              .map((p) => (
                <option key={p.id} value={p.id}>
                  {p.name}
                </option>
              ))}
          </select>
        </label>
        {mode ? (
          <button type="button" onClick={() => run(null)}>
            Остановить поиск
          </button>
        ) : (
          <>
            <button
              type="button"
              disabled={!canRead}
              onClick={() => {
                reset();
                run('once');
              }}
            >
              Получить элементы окна
            </button>
            <button
              type="button"
              className="secondary"
              disabled={!canRead}
              onClick={() => {
                reset();
                run('watch');
              }}
            >
              Наблюдать 1 минуту
            </button>
          </>
        )}
      </div>
      {mode && <p role="status">{scanHint || 'FlaUI · ожидаем ответ агента…'}</p>}
      {(error || fleet.error) && <p role="alert">{error || fleet.error}</p>}
      {windowData && (
        <section className="window-observation">
          <div className="section-heading">
            <h4>
              {windowData.application || dialog?.name} · PID {windowData.pid}
            </h4>
            <small>
              {windowData.controls.length} элементов · {date(frame.at)}
            </small>
            <button
              type="button"
              className="secondary"
              onClick={() =>
                download('flaui-windows.json', {
                  schema: 1,
                  source: 'FlaUI',
                  readOnly: true,
                  frames: history,
                })
              }
            >
              Скачать наблюдения JSON
            </button>
          </div>
          {history.length > 1 && (
            <div className="toolbar">
              <button
                type="button"
                className="secondary"
                aria-pressed={chosen === -1}
                onClick={() => pick(-1)}
              >
                Последний снимок
              </button>
              {history.map((item, i) => (
                <button
                  type="button"
                  className="secondary"
                  aria-pressed={chosen === i}
                  key={i}
                  onClick={() => pick(i)}
                >
                  {i + 1} · {item.window.application || dialog?.name}
                </button>
              ))}
            </div>
          )}
          {changed && (
            <p>
              Появилось · {added.length}　Исчезло · {removed.length}
              {removed.length ? ' (' + removed.map((x) => x.name).join(', ') + ')' : ''}
            </p>
          )}
          {windowData.controls.length > 6 && (
            <input
              type="search"
              aria-label="Поиск элемента окна"
              placeholder="Кнопка или вкладка"
              value={query}
              onChange={(e) => filter(e.target.value)}
            />
          )}
          <div className="toolbar">
            {matches.map((step, i) => (
              <button
                type="button"
                className="secondary"
                disabled={disabled}
                key={i}
                data-added={added.includes(step)}
                onClick={() => add(step, windowData)}
              >
                ＋ {step.kind === 'tab' ? 'Вкладка' : 'Кнопка'} · {step.name}
              </button>
            ))}
            {!matches.length && <small>Нет совпадений</small>}
          </div>
        </section>
      )}
    </details>
  );
}

function ApplicationDraft({ active, ...props }: PageProps & { active: boolean }) {
  const [steps, setSteps] = useState<(Step & { application: string })[]>([]);
  const [name, setName] = useState('');
  const dialog = { id: 'application', name: 'Активное приложение', buttons: [], tabs: [] };
  function move(index: number, offset: number) {
    const next = steps.slice();
    const [step] = next.splice(index, 1);
    next.splice(index + offset, 0, step);
    setSteps(next);
  }
  return (
    <div className="settings-stack">
      {active && (
        <StudioConnect
          {...props}
          dialog={dialog}
          disabled={steps.length >= 40}
          add={(step, win) => setSteps([...steps, { ...step, application: win.application! }])}
        />
      )}
      <section className="settings-card">
        <div className="section-heading">
          <h3>Сценарий приложения · {steps.length} / 40</h3>
          <button
            type="button"
            disabled={!steps.length}
            onClick={() =>
              download('application-draft.json', {
                schema: 1,
                kind: 'manual-guide',
                name: name.trim(),
                steps,
              })
            }
          >
            Скачать черновик JSON
          </button>
        </div>
        <p>
          Порядок действий для ручного выполнения. Для автоматического запуска используйте подписанный
          сценарий из разрешённого каталога.
        </p>
        <label>
          Название сценария
          <input value={name} onChange={(e) => setName(e.target.value)} maxLength={80} />
        </label>
        {steps.map((s, i) => (
          <div className="feature-card" key={i}>
            <strong>
              {i + 1}. {s.application} · {s.kind === 'tab' ? 'Вкладка' : 'Кнопка'} · {s.name}
            </strong>
            <div className="toolbar">
              <button className="secondary" disabled={!i} onClick={() => move(i, -1)}>
                Выше
              </button>
              <button className="secondary" disabled={i === steps.length - 1} onClick={() => move(i, 1)}>
                Ниже
              </button>
              <button className="secondary" onClick={() => setSteps(steps.filter((_, index) => index !== i))}>
                Удалить шаг
              </button>
            </div>
          </div>
        ))}
      </section>
    </div>
  );
}
