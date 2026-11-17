import { useState } from 'react';
import { FormField, Notice } from './ProductUI';

export type JsonObject = Record<string, unknown>;

export interface JsonSchemaNode {
  type?: 'object' | 'string' | 'integer' | 'number' | 'boolean' | 'array';
  title?: string;
  description?: string;
  default?: unknown;
  enum?: unknown[];
  properties?: Record<string, JsonSchemaNode>;
  required?: string[];
  minimum?: number;
  maximum?: number;
  minLength?: number;
  maxLength?: number;
  pattern?: string;
  format?: string;
  writeOnly?: boolean;
  additionalProperties?: boolean | JsonSchemaNode;
}

interface SchemaFormProps {
  schemaText: unknown;
  value: JsonObject;
  onChange: (value: JsonObject) => void;
  emptyText: string;
}

export function SchemaForm({ schemaText, value, onChange, emptyText }: SchemaFormProps) {
  const parsed = parseObjectSchema(schemaText);
  if (!parsed.ok) return <Notice tone="danger">配置 Schema 无法解析：{parsed.error}</Notice>;
  const properties = Object.entries(parsed.schema.properties ?? {});
  if (properties.length === 0) return <Notice>{emptyText}</Notice>;

  const required = new Set(parsed.schema.required ?? []);
  return <div className="schema-form-grid">
    {properties.map(([name, property]) => <SchemaField
      key={name}
      name={name}
      path={name}
      schema={property}
      required={required.has(name)}
      value={value[name]}
      onChange={(next) => onChange(updateObject(value, name, next))}
    />)}
  </div>;
}

interface SchemaFieldProps {
  name: string;
  path: string;
  schema: JsonSchemaNode;
  required: boolean;
  value: unknown;
  onChange: (value: unknown) => void;
}

function SchemaField({ name, path, schema, required, value, onChange }: SchemaFieldProps) {
  const label = `${fieldLabel(name, schema)}${required ? ' *' : ''}`;
  const hint = schema.description || constraintHint(schema);

  if (schema.type === 'object' && schema.properties) {
    const objectValue = isObject(value) ? value : {};
    const nestedRequired = new Set(schema.required ?? []);
    return <fieldset className="schema-fieldset">
      <legend>{label}</legend>
      {hint ? <p>{hint}</p> : null}
      <div className="schema-form-grid">
        {Object.entries(schema.properties).map(([childName, child]) => <SchemaField
          key={`${path}.${childName}`}
          name={childName}
          path={`${path}.${childName}`}
          schema={child}
          required={nestedRequired.has(childName)}
          value={objectValue[childName]}
          onChange={(next) => onChange(updateObject(objectValue, childName, next))}
        />)}
      </div>
    </fieldset>;
  }

  if (schema.type === 'object' || schema.type === 'array') {
    return <JsonValueField label={label} hint={hint} value={value} expectedType={schema.type} onChange={onChange} />;
  }

  if (schema.type === 'boolean') {
    return <label className="schema-checkbox">
      <input type="checkbox" checked={value === true} onChange={(event) => onChange(event.target.checked)} />
      <span><strong>{label}</strong>{hint ? <small>{hint}</small> : null}</span>
    </label>;
  }

  if (schema.enum?.length) {
    return <FormField label={label} {...(hint ? { hint } : {})}>
      <select value={value == null ? '' : String(value)} onChange={(event) => {
        const next = schema.enum?.find((item) => String(item) === event.target.value);
        onChange(event.target.value === '' ? undefined : next);
      }}>
        <option value="">请选择</option>
        {schema.enum.map((item) => <option key={String(item)} value={String(item)}>{String(item)}</option>)}
      </select>
    </FormField>;
  }

  if (schema.type === 'integer' || schema.type === 'number') {
    return <FormField label={label} {...(hint ? { hint } : {})}>
      <input
        type="number"
        step={schema.type === 'integer' ? 1 : 'any'}
        min={schema.minimum}
        max={schema.maximum}
        value={typeof value === 'number' ? value : ''}
        onChange={(event) => onChange(event.target.value === '' ? undefined : Number(event.target.value))}
      />
    </FormField>;
  }

  if (schema.format === 'textarea') return <FormField label={label} {...(hint ? { hint } : {})}>
    <textarea rows={4} maxLength={schema.maxLength} value={typeof value === 'string' ? value : ''}
      onChange={(event) => onChange(event.target.value === '' ? undefined : event.target.value)} />
  </FormField>;
  return <FormField label={label} {...(hint ? { hint } : {})}>
    <input
      type={schema.writeOnly || schema.format === 'password' ? 'password' : 'text'}
      minLength={schema.minLength}
      maxLength={schema.maxLength}
      pattern={schema.pattern}
      value={typeof value === 'string' ? value : ''}
      onChange={(event) => onChange(event.target.value === '' ? undefined : event.target.value)}
      autoComplete={schema.writeOnly || schema.format === 'password' ? 'new-password' : undefined}
    />
  </FormField>;
}

function JsonValueField({ label, hint, value, expectedType, onChange }: {
  label: string;
  hint: string | undefined;
  value: unknown;
  expectedType: 'object' | 'array';
  onChange: (value: unknown) => void;
}) {
  const initialValue = value ?? (expectedType === 'array' ? [] : {});
  const [text, setText] = useState(() => JSON.stringify(initialValue, null, 2));
  const [error, setError] = useState<string | null>(null);

  function apply() {
    try {
      const parsed: unknown = JSON.parse(text);
      if ((expectedType === 'array' && !Array.isArray(parsed)) || (expectedType === 'object' && !isObject(parsed))) {
        setError(expectedType === 'array' ? '请输入 JSON 数组。' : '请输入 JSON 对象。');
        return;
      }
      setError(null);
      onChange(parsed);
    } catch {
      setError('JSON 格式不正确。');
    }
  }

  return <FormField label={label} {...(hint ? { hint } : {})} wide>
    <textarea rows={5} value={text} onChange={(event) => setText(event.target.value)} onBlur={apply} />
    {error ? <span className="schema-field-error">{error}</span> : null}
  </FormField>;
}

export function parseObjectSchema(schemaText: unknown): { ok: true; schema: JsonSchemaNode } | { ok: false; error: string } {
  try {
    const parsed: unknown = typeof schemaText === 'string' ? JSON.parse(schemaText || '{}') : schemaText ?? {};
    if (!isObject(parsed)) return { ok: false, error: '根节点必须是 JSON 对象。' };
    const schema = parsed as JsonSchemaNode;
    if (schema.type && schema.type !== 'object') return { ok: false, error: '根节点类型必须是 object。' };
    return { ok: true, schema };
  } catch (reason) {
    return { ok: false, error: reason instanceof Error ? reason.message : '未知错误' };
  }
}

export function createSchemaDefaults(schemaText: unknown): JsonObject {
  const parsed = parseObjectSchema(schemaText);
  if (!parsed.ok) return {};
  const value = defaultForSchema(parsed.schema);
  return isObject(value) ? value : {};
}

export function validateSchemaValue(schemaText: unknown, value: JsonObject): string[] {
  const parsed = parseObjectSchema(schemaText);
  if (!parsed.ok) return [`配置 Schema 无法解析：${parsed.error}`];
  const errors: string[] = [];
  validateNode(parsed.schema, value, '', errors);
  return errors;
}

function defaultForSchema(schema: JsonSchemaNode): unknown {
  if (schema.default !== undefined) return cloneJson(schema.default);
  if (schema.type !== 'object' && !schema.properties) return undefined;
  const result: JsonObject = {};
  for (const [name, property] of Object.entries(schema.properties ?? {})) {
    const value = defaultForSchema(property);
    if (value !== undefined) result[name] = value;
  }
  return result;
}

function validateNode(schema: JsonSchemaNode, value: unknown, path: string, errors: string[]) {
  const label = schema.title?.trim() || (path ? fieldLabel(path.split('.').at(-1) ?? path, schema) : '配置');
  if (schema.type === 'object' || schema.properties) {
    if (!isObject(value)) {
      errors.push(`${label}必须是对象。`);
      return;
    }
    for (const required of schema.required ?? []) {
      const requiredSchema = schema.properties?.[required];
      const requiredLabel = requiredSchema ? fieldLabel(required, requiredSchema) : humanize(required);
      if (isMissing(value[required])) errors.push(`${requiredLabel}为必填项。`);
    }
    for (const [name, property] of Object.entries(schema.properties ?? {})) {
      if (!isMissing(value[name])) validateNode(property, value[name], path ? `${path}.${name}` : name, errors);
    }
    return;
  }
  if (isMissing(value)) return;
  if (schema.enum && !schema.enum.some((item) => Object.is(item, value))) errors.push(`${label}不在允许范围内。`);
  if (schema.type === 'string') {
    if (typeof value !== 'string') errors.push(`${label}必须是文本。`);
    else {
      if (schema.minLength !== undefined && value.length < schema.minLength) errors.push(`${label}至少需要 ${schema.minLength} 个字符。`);
      if (schema.maxLength !== undefined && value.length > schema.maxLength) errors.push(`${label}不能超过 ${schema.maxLength} 个字符。`);
      if (schema.pattern) {
        try { if (!new RegExp(schema.pattern).test(value)) errors.push(`${label}格式不正确。`); } catch { errors.push(`${label}的 Schema 正则表达式无效。`); }
      }
    }
  }
  if (schema.type === 'integer' && (!Number.isInteger(value))) errors.push(`${label}必须是整数。`);
  if (schema.type === 'number' && typeof value !== 'number') errors.push(`${label}必须是数字。`);
  if ((schema.type === 'integer' || schema.type === 'number') && typeof value === 'number') {
    if (schema.minimum !== undefined && value < schema.minimum) errors.push(`${label}不能小于 ${schema.minimum}。`);
    if (schema.maximum !== undefined && value > schema.maximum) errors.push(`${label}不能大于 ${schema.maximum}。`);
  }
  if (schema.type === 'boolean' && typeof value !== 'boolean') errors.push(`${label}必须是布尔值。`);
  if (schema.type === 'array' && !Array.isArray(value)) errors.push(`${label}必须是数组。`);
}

function updateObject(source: JsonObject, key: string, value: unknown): JsonObject {
  const next = { ...source };
  if (value === undefined) delete next[key];
  else next[key] = value;
  return next;
}

function constraintHint(schema: JsonSchemaNode): string | undefined {
  const values: string[] = [];
  if (schema.minimum !== undefined || schema.maximum !== undefined) values.push(`范围 ${schema.minimum ?? '不限'} 至 ${schema.maximum ?? '不限'}`);
  if (schema.minLength !== undefined || schema.maxLength !== undefined) values.push(`长度 ${schema.minLength ?? 0} 至 ${schema.maxLength ?? '不限'}`);
  return values.length ? values.join('；') : undefined;
}

function humanize(value: string): string {
  return value
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/[._-]+/g, ' ')
    .replace(/^./, (character) => character.toUpperCase());
}

function fieldLabel(name: string, schema: JsonSchemaNode): string {
  if (schema.title?.trim()) return schema.title.trim();
  return ({ value: '目标值', enabled: '启用状态', timeout: '超时时间', duration: '持续时间' } as Record<string, string>)[name]
    ?? humanize(name);
}

function isMissing(value: unknown): boolean {
  return value === undefined || value === null || (typeof value === 'string' && value.trim() === '');
}

function isObject(value: unknown): value is JsonObject {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function cloneJson(value: unknown): unknown {
  if (value === undefined) return undefined;
  return JSON.parse(JSON.stringify(value)) as unknown;
}
