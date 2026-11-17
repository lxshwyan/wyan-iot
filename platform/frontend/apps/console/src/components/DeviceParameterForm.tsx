import './device-parameters.css';
import type { DataRow } from '../app/PlatformContext';
import { Button } from '@iot-platform/ui';
import { FormField } from './ProductUI';
import { SchemaForm, type JsonObject } from './SchemaForm';
import { SearchableSelect } from './SearchableSelect';

function object(value: unknown): JsonObject { return value && typeof value === 'object' && !Array.isArray(value) ? value as JsonObject : {}; }
function schema(value: unknown): JsonObject { try { return typeof value === 'string' ? object(JSON.parse(value)) : object(value); } catch { return {}; } }

export function DeviceParameterForm({ profile, value, onChange, emptyText }: { profile: DataRow | null | undefined; value: JsonObject; onChange: (value: JsonObject) => void; emptyText: string }) {
  const functions = (profile?.functions as DataRow[] | undefined) ?? [];
  const original = schema(profile?.deviceConfigSchema);
  const supported = Object.prototype.hasOwnProperty.call(object(original.properties), 'functionMappings');
  const fields = { ...object(original.properties) };
  if (supported) delete fields.functionMappings;
  const points = ((profile?.properties as DataRow[] | undefined) ?? []).filter(p => p.accessMode === 'Write' || p.accessMode === 'ReadWrite');
  const mappings = object(value.functionMappings);
  function update(id: string, mapping: JsonObject | null) {
    const next = { ...mappings }; if (mapping) next[id] = mapping; else delete next[id];
    onChange({ ...value, functionMappings: next });
  }
  return <div className="device-parameter-form">
    <SchemaForm schemaText={JSON.stringify(supported ? { ...original, properties: fields } : original)} value={value} onChange={onChange} emptyText={emptyText} />
    {supported && functions.length ? <section className="function-mappings"><h4>功能与设备点位</h4>{functions.map(fn => {
      const id = String(fn.functionId); const enabled = id in mappings; const mapping = object(mappings[id]);
      const point = points.find(p => p.pointId === mapping.pointId);
      const numeric = point?.dataType === 'Integer' || point?.dataType === 'Decimal';
      const parameters = Object.entries(object(schema(fn.inputSchema).properties)).filter(([, p]) => ['number', 'integer', 'string', 'boolean'].includes(String(object(p).type)));
      const fixed = 'value' in mapping;
      function patch(change: JsonObject) { update(id, { ...mapping, ...change }); }
      function selectPoint(next: string) {
        const target = points.find(p => p.pointId === next);
        update(id, { pointId: next, valueMode: 'Engineering', ...(parameters[0] ? { valueParameter: parameters[0][0] } : { value: target?.dataType === 'Boolean' ? false : target?.dataType === 'String' ? '' : 0 }) });
      }
      return <div key={id} className="function-mapping-row">
        <div className="section-heading-row"><strong>{String(fn.name)}</strong><Button size="small" variant="secondary" disabled={!enabled && !points.length} onClick={() => enabled ? update(id, null) : selectPoint(String(points[0]?.pointId))}>{enabled ? '移除映射' : '配置点位'}</Button></div>
        {enabled ? <div className="capability-field-grid">
          <SearchableSelect label="可写点位" value={String(mapping.pointId ?? '')} onChange={selectPoint} options={points.map(p => ({ value: String(p.pointId), label: String(p.name), description: String(p.address ?? p.pointId) }))} />
          <FormField label="写入来源"><select value={fixed ? 'fixed' : 'parameter'} onChange={e => update(id, { pointId: mapping.pointId, valueMode: mapping.valueMode ?? 'Raw', ...(e.target.value === 'fixed' ? { value: point?.dataType === 'Boolean' ? false : numeric ? 0 : '' } : { valueParameter: parameters[0]?.[0] ?? '' }) })}><option value="parameter" disabled={!parameters.length}>功能输入参数</option><option value="fixed">固定值</option></select></FormField>
          {fixed ? <FormField label="固定写入值">{point?.dataType === 'Boolean' ? <select value={String(mapping.value)} onChange={e => patch({ value: e.target.value === 'true' })}><option value="true">开启 / true</option><option value="false">关闭 / false</option></select> : <input type={numeric ? 'number' : 'text'} step="any" value={String(mapping.value ?? '')} onChange={e => patch({ value: numeric && e.target.value !== '' ? Number(e.target.value) : e.target.value })} />}</FormField> : <FormField label="输入参数"><select value={String(mapping.valueParameter ?? 'value')} onChange={e => patch({ valueParameter: e.target.value })}>{parameters.map(([key, field]) => <option key={key} value={key}>{String(object(field).title ?? key)}</option>)}</select></FormField>}
          {numeric ? <FormField label="写入单位"><select value={String(mapping.valueMode ?? 'Raw')} onChange={e => patch({ valueMode: e.target.value })}><option value="Engineering">物模型值{point.unit ? `（${String(point.unit)}）` : ''}</option><option value="Raw">设备原始值</option></select></FormField> : null}
          {numeric && (Number(point.scale ?? 1) !== 1 || Number(point.offset ?? 0) !== 0) ? <output className="field-hint">物模型值 = 原始值 × {String(point.scale ?? 1)} + {String(point.offset ?? 0)}</output> : null}
        </div> : null}
      </div>;
    })}</section> : null}
  </div>;
}
