import './graph-card.css';

export interface Step {
  kind: 'tab' | 'button';
  name: string;
}
export interface GraphNode {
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

export type Position = { nodeId: string; x: number; y: number };
export const nodeName = (n: GraphNode) =>
  n.kind === 'action' ? 'Действие' : n.kind === 'condition' ? 'Условие' : 'Завершение';
const edgeFields = {
  next: { label: 'Успех', tone: 'success' },
  onFailure: { label: 'Ошибка', tone: 'failure' },
  onTimeout: { label: 'Таймаут', tone: 'timeout' },
  whenTrue: { label: 'Истина', tone: 'success' },
  whenFalse: { label: 'Ложь', tone: 'failure' },
} as const;
export type EdgeField = keyof typeof edgeFields;
export const outgoing = (n: GraphNode): EdgeField[] =>
  n.kind === 'action'
    ? ['next', 'onFailure', 'onTimeout']
    : n.kind === 'condition'
      ? ['whenTrue', 'whenFalse']
      : [];
export const edgeTitle = (field: EdgeField) => edgeFields[field].label;

const cardWidth = 220;
const inputY = 53;
const outletY = (index: number) => 101 + 24 * index;
const resultLabel = (node: GraphNode) =>
  node.result === 'failure' ? 'Ошибка' : node.result === 'success' ? 'Успех' : 'Нет результата';

function operation(node: GraphNode) {
  if (node.kind === 'end') return 'Завершение';
  if (!node.element) return nodeName(node);
  const object = node.element.kind === 'button' ? 'кнопку' : 'вкладку';
  if (node.kind === 'condition') return 'Проверить ' + object;
  return node.element.kind === 'button' ? 'Нажать кнопку' : 'Открыть вкладку';
}

export function nodeCaption(node: GraphNode) {
  if (node.kind === 'end') return 'Завершение · ' + resultLabel(node);
  return operation(node) + (node.element ? ' «' + node.element.name + '»' : ' · выберите элемент');
}

/** Описывает ближайший переход. Конечный результат известен только у завершающего узла. */
export function describeNode(node: GraphNode, nodes: GraphNode[]) {
  const branches = outgoing(node).map((field) => {
    const index = nodes.findIndex((other) => other.id === node[field]);
    const target = nodes[index];
    const label = edgeTitle(field);
    const number = index + 1 + '. ';
    const destination = target ? number + (target.kind === 'end' ? resultLabel(target) : nodeName(target)) : 'Нет связи';
    const description = label + ' → ' + (target ? number + nodeCaption(target) : 'Нет связи');
    return { field, label, destination, description, connected: !!target };
  });
  const timeout = node.kind === 'action' && node.timeoutMs && Number.isFinite(node.timeoutMs)
    ? (node.timeoutMs / 1000).toLocaleString('ru-RU') + ' с' : '';
  const description = [nodeCaption(node), timeout, ...branches.map((b) => b.description)].filter(Boolean).join('. ');
  return { node, branches, timeout, description };
}

export function GraphCard({ card, number, entry }: {
  card: ReturnType<typeof describeNode>;
  number: number;
  entry: boolean;
}) {
  const { node, branches, timeout, description } = card;
  const end = node.kind === 'end';
  return (
    <>
      <title>{description}</title>
      <rect width={cardWidth} height={end ? 106 : 95 + branches.length * 24} rx="14" />
      <circle cx="0" cy={inputY} r="4" fill="var(--f5-accent)" />
      <text x="14" y="23" className="studio-node-meta">
        {number}. {nodeName(node)}{entry ? ' · вход' : ''}
      </text>
      {timeout && <text x="206" y="23" textAnchor="end" className="studio-node-meta">{timeout}</text>}
      {end ? (
        <text x="14" y="68" className="studio-node-result">{resultLabel(node)}</text>
      ) : (
        <>
          <text x="14" y="47" className="studio-node-title">{operation(node)}</text>
          <text x="14" y="68" className="studio-node-object">
            {node.element ? '«' + node.element.name + '»' : 'Выберите элемент'}
          </text>
          <path d="M14 80H206" stroke="var(--line)" />
          {branches.map(({ field, label, destination, connected }, index) => (
            <g key={field} className="studio-node-branch" data-tone={edgeFields[field].tone} data-linked={connected}
              transform={'translate(0 ' + outletY(index) + ')'}>
              <text x="14" className="studio-branch-label">{label}</text>
              <text x="91" textAnchor="middle">→</text>
              <text x="107" className="studio-branch-destination">{destination}</text>
              <circle cx={cardWidth} cy="-5" r="4" />
            </g>
          ))}
        </>
      )}
    </>
  );
}

// A link that skips a neighbour on the same row goes below the cards. Its caption stays on the source card.
function connector(a: Position, b: Position, index: number) {
  const dir = b.x >= a.x ? 1 : -1;
  const x = a.x + (dir === 1 ? cardWidth : 0);
  const y = a.y + outletY(index) - 5;
  const to = b.x + (dir === 1 ? 0 : cardWidth);
  const end = b.y + inputY;
  const path = `M${x} ${y}`;
  if (Math.abs(b.x - a.x) > 2 * cardWidth && Math.abs(a.y - b.y) < 40) {
    // Stay in the gap between rows of the automatic layout, with separate tracks for parallel branches.
    const lane = Math.min(1095, Math.max(a.y, b.y) + 175 + index * 10);
    const turn = dir * (52 - index * 12);
    const r = dir * 10;
    return [
      path, `h${turn - r} q${r} 0 ${r} 10 V${lane - 10} q0 10 ${r} 10`,
      `H${to - turn - r} q${r} 0 ${r} -10 V${end + 10} q0 -10 ${r} -10 H${to}`,
    ].join(' ');
  }
  const curve = dir * Math.max(50, Math.abs(to - x) * 0.45);
  return `${path} C${x + curve} ${y} ${to - curve} ${end} ${to} ${end}`;
}

export function GraphConnections({ nodes, position }: {
  nodes: GraphNode[];
  position: (id: string) => Position | undefined;
}) {
  return (
    <g aria-hidden="true">
      {nodes.map((node) => {
        const a = position(node.id);
        if (!a) return null;
        return outgoing(node).map((field, index) => {
          const id = node[field];
          const b = id && position(id);
          if (!b) return null;
          return (
            <path
              key={node.id + field}
              className="studio-edge"
              data-tone={edgeFields[field].tone}
              d={connector(a, b, index)}
            />
          );
        });
      })}
    </g>
  );
}
