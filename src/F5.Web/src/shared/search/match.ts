/** Match a multi-word query without invoking actions or fetching data. */
export function searchTerms(query: string) {
  return query.toLocaleLowerCase().trim().split(/\s+/).filter(Boolean);
}
export function includesTerms(text: string, terms: readonly string[]) {
  const haystack = text.toLocaleLowerCase();
  return terms.every(term => haystack.includes(term));
}
