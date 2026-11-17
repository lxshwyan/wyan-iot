import { describe, expect, it } from 'vitest';
import { createSchemaDefaults, parseObjectSchema, validateSchemaValue } from './SchemaForm';

const schema = JSON.stringify({
  type: 'object',
  required: ['host', 'port'],
  properties: {
    host: { type: 'string', title: '主机地址', minLength: 1 },
    port: { type: 'integer', minimum: 1, maximum: 65535, default: 502 },
    secure: { type: 'boolean', default: false },
    byteOrder: { enum: ['BigEndian', 'LittleEndian'], default: 'BigEndian' },
    credentials: {
      type: 'object',
      properties: { username: { type: 'string', default: 'operator' } },
    },
  },
});

describe('SchemaForm helpers', () => {
  it('creates nested defaults without inventing missing required values', () => {
    expect(createSchemaDefaults(schema)).toEqual({
      port: 502,
      secure: false,
      byteOrder: 'BigEndian',
      credentials: { username: 'operator' },
    });
  });

  it('validates required and numeric constraints', () => {
    expect(validateSchemaValue(schema, { host: '', port: 70000 })).toEqual([
      '主机地址为必填项。',
      'Port不能大于 65535。',
    ]);
    expect(validateSchemaValue(schema, { host: '10.0.0.8', port: 502 })).toEqual([]);
  });

  it('rejects malformed or non-object root schemas', () => {
    expect(parseObjectSchema('{')).toMatchObject({ ok: false });
    expect(parseObjectSchema('{"type":"array"}')).toEqual({ ok: false, error: '根节点类型必须是 object。' });
  });
});
