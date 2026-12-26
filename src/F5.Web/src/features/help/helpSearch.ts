import { topics, walkthroughs, type HelpTopic, type Walkthrough } from './helpContent.ts';

export type HelpResult =
  | { kind: 'topic'; id: string; title: string; description: string; item: HelpTopic }
  | { kind: 'guide'; id: string; title: string; description: string; item: Walkthrough };

const results: HelpResult[] = [
  ...walkthroughs.map(item => ({ kind: 'guide' as const, id: item.id, title: item.title, description: item.description, item })),
  ...topics.map(item => ({ kind: 'topic' as const, id: item.id, title: item.title, description: item.description, item })),
];
const quiet = new Set(['как', 'где', 'что', 'это', 'мне', 'ли', 'можно', 'в', 'на', 'по', 'для', 'и', 'к', 'с', 'со', 'у', 'из']);
function normalize(value: string) {
  return value.normalize('NFC').toLocaleLowerCase().replaceAll('ё', 'е');
}
function words(value: string) {
  return normalize(value).match(/[\p{L}\p{N}]+/gu) ?? [];
}

/** Deterministic local search. No AI, fuzzy action execution, API or storage. */
export function findHelp(query: string): HelpResult[] {
  const tokens = words(query).filter(t => !quiet.has(t));
  if (!tokens.length) return results.slice();
  return results.flatMap((result, index) => {
    const title = normalize(result.title), keys = normalize(result.item.keywords);
    const description = normalize(result.description);
    let score = 0;
    for (const token of tokens) {
      if (title.includes(token)) score += 12;
      else if (keys.includes(token)) score += 8;
      else if (description.includes(token)) score += 4;
      else return [];
    }
    if (title.includes(tokens.join(' '))) score += 18;
    return [{ result, index, score }];
  }).sort((a, b) => b.score - a.score || a.index - b.index).map(row => row.result);
}
