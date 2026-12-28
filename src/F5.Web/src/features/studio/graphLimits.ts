import type { GraphNode } from './GraphCard';

// Mirrors GuestScenarioGraph.Validate. The server still validates every executable graph.
const maxActions = 4;
const maxTimeoutMs = 60_000;

export interface GraphIssue {
  id: string;
  nodeId?: string;
  text: string;
}

/**
 * Propagate path budgets in topological order. At a join, retain all possible
 * action counts, the longest timeout and the union of possible preceding
 * actions. Mutually exclusive branches never consume each other's budgets.
 */
export function pathIssues(nodes: GraphNode[], order: GraphNode[], targets: (n: GraphNode) => string[]) {
  const issues: GraphIssue[] = [];
  const paths = new Map<string, { counts: Set<number>; timeout: number; actions: Set<string> }>();
  for (const n of order) {
    const path = paths.get(n.id) ?? { counts: new Set([0]), timeout: 0, actions: new Set<string>() };
    if (n.kind === 'action') {
      const warn = (code: string, text: string) => issues.push({
        id: n.id + '-' + code, nodeId: n.id, text: (nodes.indexOf(n) + 1) + '. Действие: ' + text,
      });
      if (path.counts.has(maxActions))
        warn('budget', 'пятое действие на пути. Допустимо не более ' + maxActions + '.');
      path.counts = new Set([...path.counts].map(count => count + 1));
      const timeout = Number.isFinite(n.timeoutMs) ? n.timeoutMs! : 0;
      if (path.timeout <= maxTimeoutMs && path.timeout + timeout > maxTimeoutMs)
        warn('duration', 'ожидание на пути превысит 60 секунд.');
      path.timeout += timeout;
      if (n.element) {
        const name = n.element.kind + ':' + n.element.name;
        if (path.actions.has(name)) warn('repeat', '«' + n.element.name + '» повторяется на одном пути.');
        path.actions.add(name);
      }
    }
    for (const id of targets(n)) {
      const next = paths.get(id) ?? { counts: new Set<number>(), timeout: 0, actions: new Set<string>() };
      path.counts.forEach(count => next.counts.add(count));
      path.actions.forEach(name => next.actions.add(name));
      next.timeout = Math.max(path.timeout, next.timeout);
      paths.set(id, next);
    }
  }
  return issues;
}
