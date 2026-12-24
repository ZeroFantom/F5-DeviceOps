import {routes} from '../../config/protocol';

/** Read-only subset of the local OpenAPI 3.1 contract. Do not fetch external references. */
export interface Schema {
  $ref?: string;
  type?: string | string[];
  format?: string;
  items?: Schema;
  properties?: Record<string, Schema>;
  required?: string[];
  anyOf?: Schema[];
  oneOf?: Schema[];
  allOf?: Schema[];
  description?: string;
  enum?: unknown[];
  const?: unknown;
  default?: unknown;
  example?: unknown;
  readOnly?: boolean;
  writeOnly?: boolean;
  nullable?: boolean;
  [constraint: string]: unknown;
}

export interface Parameter {
  name: string;
  in: string;
  description?: string;
  required?: boolean;
  schema?: Schema;
}

export interface Payload {
  description?: string;
  content?: Record<string, {schema?: Schema; example?: unknown}>;
  required?: boolean;
  headers?: Record<string, {description?: string; schema?: Schema}>;
}

interface Operation {
  operationId?: string;
  summary: string;
  tags?: string[];
  description?: string;
  parameters?: Parameter[];
  requestBody?: Payload;
  responses: Record<string, Payload>;
  security?: Record<string, string[]>[];
  deprecated?: boolean;
  'x-access'?: string;
}

export interface Spec {
  info: {title: string; version: string; description?: string};
  openapi: string;
  paths: Record<string, Record<string, Operation>>;
  components?: {
    schemas?: Record<string, Schema>;
    securitySchemes?: Record<string, {description?: string; name?: string; scheme?: string}>;
  };
}

export interface Route {
  method: string;
  path: string;
  id: string;
  group: string;
  operation: Operation;
  search: string;
  models: string[];
}

const referencePrefix = '#/components/schemas/';
export const contractUrl = routes.openapi;
export const methods = ['get', 'post', 'put', 'patch', 'delete', 'head', 'options'];

/** Resolve only local names from the contract delivered with this server. */
export function schemaName(schema: Schema) {
  return schema.$ref?.startsWith(referencePrefix) ? schema.$ref.slice(referencePrefix.length) : '';
}

export function schemaType(schema: Schema): string {
  const name = schemaName(schema);
  const variants = schema.anyOf ?? schema.oneOf ?? schema.allOf;
  if (name) return name;
  if (variants) return variants.map(schemaType).join(schema.allOf ? ' & ' : ' | ');
  const types = Array.isArray(schema.type) ? schema.type : [schema.type];
  if (schema.const !== undefined && schema.type == null) return typeof schema.const;
  const type = types.map(t => t === 'array' ? schemaType(schema.items ?? {}) + '[]' : t || 'значение').join(' | ');
  return [type, schema.format, schema.nullable && 'null'].filter(Boolean).join(' · ');
}

const constraintLabels = {
  minimum: 'от', maximum: 'до', minLength: 'мин. длина', maxLength: 'макс. длина',
  minItems: 'мин. элементов', maxItems: 'макс. элементов', multipleOf: 'шаг',
  pattern: 'шаблон', const: 'значение', default: 'по умолчанию', contentEncoding: 'кодировка'
};

/** Keep zero and false visible. Both carry meaning in update and policy requests. */
export function constraints(schema: Schema) {
  const list = Object.entries(constraintLabels)
    .filter(([key]) => schema[key] !== undefined)
    .map(([key, label]) => label + ' ' + String(schema[key]));
  if (schema.readOnly) list.push('только чтение');
  if (schema.writeOnly) list.push('только запись');
  if (schema.uniqueItems) list.push('уникальные элементы');
  if (schema.additionalProperties === false) list.push('только указанные поля');
  return list;
}

/** Index direct model references for the reverse links in the model catalogue. */
export function routesOf(spec: Spec): Route[] {
  return Object.entries(spec.paths).flatMap(([path, operations]) =>
    Object.entries(operations).filter(([method]) => methods.includes(method)).map(([method, operation]) => {
      const id = operation.operationId ?? method + path;
      const group = operation.tags?.[0] ?? 'Прочее';
      const text = JSON.stringify(operation);
      const models = [...new Set([...text.matchAll(/"#\/components\/schemas\/([^"]+)"/g)].map(match => match[1]))];
      return {method, path, operation, id, group, models, search: (method + ' ' + path + ' ' + text).toLowerCase()};
    })
  ).sort((a, b) => a.path.localeCompare(b.path) || methods.indexOf(a.method) - methods.indexOf(b.method));
}

/** Example only. Never read credentials, station state or live data to build it. */
export function sample(schema: Schema, models: Record<string, Schema>, field = '', depth = 0): unknown {
  if (schema.writeOnly || schema.format === 'password' || /token|password|secret|pin$|key$/i.test(field)) return '<скрыто>';
  if (depth > 4) return '…';
  const name = schemaName(schema);
  if (name && Object.hasOwn(models, name)) return sample(models[name], models, field, depth + 1);
  const variants = schema.anyOf ?? schema.oneOf ?? schema.allOf;
  if (variants?.length) return sample(variants.find(s => s.type !== 'null') ?? variants[0], models, field, depth + 1);
  for (const value of [schema.example, schema.const, schema.default, schema.enum?.[0]]) {
    if (value !== undefined) return value;
  }
  if (schema.properties) {
    const keys = schema.required?.length ? schema.required : Object.keys(schema.properties);
    return Object.fromEntries(keys.map(key => [key, sample(schema.properties?.[key] ?? {}, models, key, depth + 1)]));
  }
  const type = Array.isArray(schema.type) ? schema.type.find(t => t !== 'null') : schema.type;
  if (type === 'array') return [sample(schema.items ?? {}, models, field, depth + 1)];
  if (type === 'object') return {};
  if (type === 'integer' || type === 'number') return schema.minimum ?? 0;
  if (type === 'boolean') return false;
  if (type === 'null') return null;
  if (schema.format === 'date-time') return '2026-01-15T12:00:00Z';
  if (schema.format === 'date') return '2026-01-15';
  if (String(schema.pattern).includes('{32}')) return '0123456789abcdef0123456789abcdef';
  return '<' + (field || type || 'значение') + '>';
}

/** Text for inspection, not an executable command. Use placeholders even on a live server. */
export function httpTemplate(route: Route, schemas: Record<string, Schema>) {
  const {operation, path, method} = route;
  const params = operation.parameters ?? [];
  const query = params.filter(item => item.in === 'query' && item.required)
    .map(item => item.name + '={' + item.name + '}').join('&');
  const target = query ? path + '?' + query : path;
  const lines = [method.toUpperCase() + ' ' + target + ' HTTP/1.1', 'Host: {server}'];
  const schemes = (operation.security ?? []).flatMap(rule => Object.keys(rule));
  if (schemes.includes('bearerAuth') || schemes.includes('setupSession')) lines.push('Authorization: Bearer {token}');
  if (schemes.includes('adminSessionCookie')) lines.push('Cookie: F5.AdminSession={session}');
  for (const header of params.filter(item => item.in === 'header' && item.required)) {
    const value = header.schema?.enum?.length === 1 ? header.schema.enum[0] : '{' + header.name + '}';
    lines.push(header.name + ': ' + value);
  }
  const content = Object.entries(operation.requestBody?.content ?? {})[0];
  if (content) {
    const [mime, media] = content;
    const body = mime.includes('json') ? JSON.stringify(media.example ?? sample(media.schema ?? {}, schemas), null, 2) : '<байты файла>';
    lines.push('Content-Type: ' + mime, '', body);
  }
  return lines.join('\n');
}
