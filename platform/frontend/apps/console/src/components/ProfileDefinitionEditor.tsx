import { Children, useState } from 'react';
import { Plus, Trash2 } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { FormField, Notice, TableToolbar } from './ProductUI';
import { SearchableSelect } from './SearchableSelect';
import { TablePagination } from './TablePagination';
import { paginationRange } from './pagination';

type DataRow = Record<string, unknown>;
type EditorTab = 'general' | 'properties' | 'functions' | 'events' | 'schemas' | 'advanced';

export function ProfileDefinitionEditor({ value, onChange, mode = 'full', hideName = false, driverOptions = [] }: { value: string; onChange: (value: string) => void; mode?: 'full' | 'capabilities'; hideName?: boolean; driverOptions?: DataRow[] }) {
  const [tab, setTab] = useState<EditorTab>('properties');
  const parsed = parseDefinition(value);
  const definition = parsed.definition;

  function update(patch: DataRow) {
    onChange(JSON.stringify({ ...definition, ...patch }, null, 2));
  }

  const properties = arrayValue(definition.properties);
  const events = arrayValue(definition.events);
  const functions = arrayValue(definition.functions);
  const activeTab = parsed.error ? 'advanced' : mode === 'capabilities' && !['properties', 'functions', 'events'].includes(tab) ? 'properties' : tab;
  const tabs = mode === 'capabilities'
    ? ([['properties', '属性'], ['functions', '功能'], ['events', '事件']] as const)
    : ([['general', '基本信息'], ['properties', '属性'], ['functions', '功能'], ['events', '事件'], ['schemas', '连接配置'], ['advanced', '高级 JSON']] as const);

  return <div className="profile-editor">
    <div className="profile-editor-summary">
      <div><span>属性</span><strong>{properties.length}</strong></div>
      <div><span>功能</span><strong>{functions.length}</strong></div>
      <div><span>事件</span><strong>{events.length}</strong></div>
    </div>
    <div className="section-tabs profile-editor-tabs" role="tablist">
      {tabs.map(([key, label]) => <button type="button" key={key} role="tab" aria-selected={activeTab === key} data-active={activeTab === key} onClick={() => setTab(key)}>{label}</button>)}
    </div>
    {parsed.error ? <Notice tone="danger">Profile JSON 无法解析：{parsed.error}。请在高级 JSON 中修正。</Notice> : null}

    {activeTab === 'general' && !parsed.error ? <div className="form-grid">
      {'manufacturer' in definition ? <FormField label="设备厂商"><input maxLength={128} value={textValue(definition.manufacturer)} onChange={(event) => update({ manufacturer: event.target.value })} /></FormField> : null}
      {'model' in definition ? <FormField label="产品型号"><input maxLength={128} value={textValue(definition.model)} onChange={(event) => update({ model: event.target.value })} /></FormField> : null}
      {!hideName ? <FormField label="产品名称" wide><input value={textValue(definition.name)} onChange={(event) => update({ name: event.target.value })} /></FormField> : null}
      <SearchableSelect label="接入驱动" value={textValue(definition.driverId)} onChange={(driverId) => { const manifest = driverOptions.find((item) => item.driverId === driverId); update({ driverId, ...(manifest ? { driverVersionRange: String(manifest.version) } : driverId === 'mqtt.normalized' ? { driverVersionRange: '1.x' } : {}) }); }} options={[
        { value: 'mqtt.normalized', label: 'MQTT / HTTP 标准主动上报' },
        ...driverOptions.filter((item, index) => item.driverId !== 'mqtt.normalized' && driverOptions.findIndex((other) => other.driverId === item.driverId) === index).map((item) => ({ value: String(item.driverId), label: String(item.protocol), description: `${String(item.driverId)} · ${String(item.version)}` })),
        ...(definition.driverId && definition.driverId !== 'mqtt.normalized' && !driverOptions.some((item) => item.driverId === definition.driverId) ? [{ value: String(definition.driverId), label: `当前驱动 · ${String(definition.driverId)}` }] : []),
      ]} />
      <FormField label="驱动版本"><input value={textValue(definition.driverVersionRange)} onChange={(event) => update({ driverVersionRange: event.target.value })} /></FormField>
      <FormField label="平台契约"><input value={textValue(definition.platformContractRange)} onChange={(event) => update({ platformContractRange: event.target.value })} /></FormField>
    </div> : null}

    {activeTab === 'properties' && !parsed.error ? <div className="profile-editor-stack">
      <CapabilitySection title="属性" items={properties} onAdd={() => update({ properties: [...properties, newProperty()] })}>
        {properties.map((point, index) => <PointEditor
          key={`property-${index}`}
          point={point}
          onChange={(next) => update({ properties: replaceAt(properties, index, next) })}
          onRemove={() => update({ properties: removeAt(properties, index) })}
        />)}
      </CapabilitySection>
    </div> : null}

    {activeTab === 'functions' && !parsed.error ? <div className="profile-editor-stack">
      <CapabilitySection title="功能" items={functions} onAdd={() => update({ functions: [...functions, newFunction()] })}>
        {functions.map((item, index) => <FunctionEditor key={`function-${index}`} item={item} onChange={(next) => update({ functions: replaceAt(functions, index, next) })} onRemove={() => update({ functions: removeAt(functions, index) })} />)}
      </CapabilitySection>
    </div> : null}

    {activeTab === 'events' && !parsed.error ? <div className="profile-editor-stack">
      <CapabilitySection title="事件" items={events} onAdd={() => update({ events: [...events, newEvent()] })}>
        {events.map((event, index) => <EventEditor key={`event-${index}`} event={event} onChange={(next) => update({ events: replaceAt(events, index, next) })} onRemove={() => update({ events: removeAt(events, index) })} />)}
      </CapabilitySection>
    </div> : null}

    {activeTab === 'schemas' && !parsed.error ? <div className="profile-editor-stack">
      <JsonObjectEditor key={`transport-${JSON.stringify(definition.transportConfigSchema)}`} label="传输配置 Schema" value={definition.transportConfigSchema} onChange={(transportConfigSchema) => update({ transportConfigSchema })} />
      <JsonObjectEditor key={`device-${JSON.stringify(definition.deviceConfigSchema)}`} label="设备配置 Schema" value={definition.deviceConfigSchema} onChange={(deviceConfigSchema) => update({ deviceConfigSchema })} />
      <JsonObjectEditor key={`widgets-${JSON.stringify(definition.widgetHints)}`} label="组件提示" value={definition.widgetHints} nullable onChange={(widgetHints) => update({ widgetHints })} />
    </div> : null}

    {activeTab === 'advanced' ? <FormField label="标准物模型 JSON" wide hint="结构固定为 properties、functions、events；常规维护请使用对应页签"><textarea rows={25} value={value} onChange={(event) => onChange(event.target.value)} spellCheck={false} className="mono-input" /></FormField> : null}
  </div>;
}

function CapabilitySection({ title, items, onAdd, children }: { title: string; items: DataRow[]; onAdd: () => void; children: React.ReactNode }) {
  const [page, setPage] = useState(1); const [size, setSize] = useState(10); const [locate, setLocate] = useState('');
  const count = items.length;
  const { currentPage, start, end } = paginationRange(page, count, size);
  const editors = Children.toArray(children);
  const index = locate.trim() ? items.findIndex(item => [item.name, item.pointId, item.functionId, item.eventType].some(value => String(value ?? '').toLocaleLowerCase().includes(locate.trim().toLocaleLowerCase()))) : -1;
  function locateItem(value: string) {
    setLocate(value);
    const keyword = value.trim().toLocaleLowerCase();
    const found = keyword ? items.findIndex(item => [item.name, item.pointId, item.functionId, item.eventType].some(text => String(text ?? '').toLocaleLowerCase().includes(keyword))) : -1;
    if (found >= 0) setPage(Math.floor(found / size) + 1);
  }
  return <section className="capability-editor-section">
    <header><div><strong>{title}</strong><span>{count}</span></div><Button type="button" variant="secondary" size="small" onClick={() => { setLocate(''); setPage(Math.floor(count / size) + 1); onAdd(); }}><Plus />新增</Button></header>
    {count > 10 ? <TableToolbar search={locate} onSearch={locateItem} placeholder={`定位${title}名称或标识`} /> : null}
    {locate.trim() && index < 0 ? <Notice>没有匹配的{title}</Notice> : null}
    {count === 0 ? <div className="capability-editor-empty">暂无{title}</div> : <div className="capability-editor-list">{editors.slice(start - 1, end)}</div>}
    {count > 10 ? <TablePagination current={currentPage} pageSize={size} total={count} start={start} end={end} onChange={(next, nextSize) => { setPage(next); setSize(nextSize); setLocate(''); }} /> : null}
  </section>;
}

function PointEditor({ point, onChange, onRemove }: { point: DataRow; onChange: (value: DataRow) => void; onRemove: () => void }) {
  const patch = (value: DataRow) => onChange({ ...point, ...value });
  return <article className="capability-editor-item">
    <div className="capability-editor-item__head"><strong>{textValue(point.name) || '未命名属性'}</strong><code>{textValue(point.pointId) || 'property.id'}</code><button type="button" aria-label="删除属性" onClick={onRemove}><Trash2 /></button></div>
    <div className="capability-field-grid">
      <FormField label="属性标识"><input className="mono-value" value={textValue(point.pointId)} onChange={(event) => patch({ pointId: event.target.value })} /></FormField>
      <FormField label="显示名称"><input value={textValue(point.name)} onChange={(event) => patch({ name: event.target.value })} /></FormField>
      <FormField label="数据类型"><select value={textValue(point.dataType, 'Decimal')} onChange={(event) => patch({ dataType: event.target.value })}>{['Boolean', 'Integer', 'Decimal', 'String', 'Enumeration', 'Timestamp', 'Object'].map(option)}</select></FormField>
      <FormField label="读写模式"><select value={textValue(point.accessMode, 'Read')} onChange={(event) => patch({ accessMode: event.target.value })}>{['Read', 'Write', 'ReadWrite'].map(option)}</select></FormField>
      <FormField label="协议地址" wide><input className="mono-value" value={textValue(point.address)} onChange={(event) => patch({ address: nullableText(event.target.value) })} /></FormField>
      <FormField label="采集方式"><select value={textValue(point.samplingMode, 'None')} onChange={(event) => patch({ samplingMode: event.target.value, ...(event.target.value === 'Calculated' ? { accessMode: 'Read', scale: 1, offset: 0, dataType: ['Decimal', 'Integer'].includes(String(point.dataType)) ? point.dataType : 'Decimal', address: null, samplingIntervalMilliseconds: null } : {}) })}>{['None', 'Poll', 'Push', 'Subscribe', 'Calculated'].map(option)}</select></FormField>
      <FormField label="采集周期（毫秒）"><input type="number" min={100} max={86_400_000} value={numberText(point.samplingIntervalMilliseconds)} onChange={(event) => patch({ samplingIntervalMilliseconds: nullableNumber(event.target.value) })} /></FormField>
      <FormField label="历史死区"><input type="number" min="0" step="any" value={point.deadband == null ? '' : String(point.deadband)} onChange={(input) => patch({ deadband: input.target.value === '' ? null : Number(input.target.value) })} /></FormField>
      <FormField label="历史品质"><select value={textValue(point.qualityPolicy, 'accept')} onChange={(input) => patch({ qualityPolicy: input.target.value })}><option value="accept">保留全部品质</option><option value="good-or-uncertain">正常与不确定</option><option value="good-only">仅正常</option></select></FormField>
      <FormField label="单位"><input value={textValue(point.unit)} onChange={(event) => patch({ unit: nullableText(event.target.value) })} /></FormField>
      <FormField label="精度"><input type="number" min={0} max={12} value={numberText(point.precision)} onChange={(event) => patch({ precision: nullableNumber(event.target.value) })} /></FormField>
      <FormField label="缩放"><input type="number" step="any" value={numberText(point.scale, 1)} onChange={(event) => patch({ scale: numericValue(event.target.value, 1) })} /></FormField>
      <FormField label="偏移"><input type="number" step="any" value={numberText(point.offset, 0)} onChange={(event) => patch({ offset: numericValue(event.target.value, 0) })} /></FormField>
    </div>
  </article>;
}

function EventEditor({ event, onChange, onRemove }: { event: DataRow; onChange: (value: DataRow) => void; onRemove: () => void }) {
  const patch = (value: DataRow) => onChange({ ...event, ...value });
  return <article className="capability-editor-item">
    <div className="capability-editor-item__head"><strong>{textValue(event.name) || '未命名事件'}</strong><code>{textValue(event.eventType) || 'event.type'}</code><button type="button" aria-label="删除事件" onClick={onRemove}><Trash2 /></button></div>
    <div className="capability-field-grid">
      <FormField label="事件类型"><input className="mono-value" value={textValue(event.eventType)} onChange={(input) => patch({ eventType: input.target.value })} /></FormField>
      <FormField label="显示名称"><input value={textValue(event.name)} onChange={(input) => patch({ name: input.target.value })} /></FormField>
      <FormField label="敏感级别"><select value={textValue(event.sensitivity, 'Internal')} onChange={(input) => patch({ sensitivity: input.target.value })}>{['Public', 'Internal', 'Confidential', 'Secret'].map(option)}</select></FormField>
      <FormField label="Payload Schema" wide><textarea rows={5} value={textValue(event.payloadSchema, '{}')} onChange={(input) => patch({ payloadSchema: input.target.value })} /></FormField>
    </div>
  </article>;
}

function FunctionEditor({ item, onChange, onRemove }: { item: DataRow; onChange: (value: DataRow) => void; onRemove: () => void }) {
  const patch = (value: DataRow) => onChange({ ...item, ...value });
  return <article className="capability-editor-item">
    <div className="capability-editor-item__head"><strong>{textValue(item.name) || '未命名功能'}</strong><code>{textValue(item.functionId) || 'function.id'}</code><button type="button" aria-label="删除功能" onClick={onRemove}><Trash2 /></button></div>
    <div className="capability-field-grid">
      <FormField label="功能标识"><input className="mono-value" value={textValue(item.functionId)} onChange={(input) => patch({ functionId: input.target.value })} /></FormField>
      <FormField label="显示名称"><input value={textValue(item.name)} onChange={(input) => patch({ name: input.target.value })} /></FormField>
      <FormField label="风险级别"><select value={textValue(item.riskLevel, 'Low')} onChange={(input) => patch({ riskLevel: input.target.value })}>{['Low', 'Medium', 'High', 'Critical'].map(option)}</select></FormField>
      <FormField label="执行超时（毫秒）"><input type="number" min={100} max={3600000} value={numberText(item.timeoutMilliseconds, 10000)} onChange={(input) => patch({ timeoutMilliseconds: numericValue(input.target.value, 10000) })} /></FormField>
      <FormField label="离线策略"><select value={textValue(item.offlinePolicy, 'Reject')} onChange={(input) => patch({ offlinePolicy: input.target.value })}>{['Reject', 'QueueUntilOnline'].map(option)}</select></FormField>
      <FormField label="成功判据"><select value={textValue(item.successCriterion, 'DeviceAcknowledged')} onChange={(input) => patch({ successCriterion: input.target.value })}>{['Accepted', 'DeviceAcknowledged', 'StateConfirmed'].map(option)}</select></FormField>
      <FormField label="互斥范围"><input value={textValue(item.mutualExclusionScope, 'device')} onChange={(input) => patch({ mutualExclusionScope: input.target.value })} /></FormField>
      <FormField label="状态回读表达式"><input className="mono-value" value={textValue(item.readbackExpression)} onChange={(input) => patch({ readbackExpression: nullableText(input.target.value) })} /></FormField>
      <label className="schema-checkbox"><input type="checkbox" checked={item.idempotent === true} onChange={(input) => patch({ idempotent: input.target.checked, ...(input.target.checked ? {} : { retryable: false }) })} /><span><strong>幂等执行</strong><small>相同幂等键可安全重复提交</small></span></label>
      <label className="schema-checkbox"><input type="checkbox" checked={item.retryable === true} disabled={item.idempotent !== true} onChange={(input) => patch({ retryable: input.target.checked })} /><span><strong>允许自动重试</strong><small>仅幂等功能可以开启</small></span></label>
      <FormField label="输入参数 Schema" wide><textarea rows={5} value={textValue(item.inputSchema, '{}')} onChange={(input) => patch({ inputSchema: input.target.value })} /></FormField>
    </div>
  </article>;
}

function JsonObjectEditor({ label, value, nullable = false, onChange }: { label: string; value: unknown; nullable?: boolean; onChange: (value: DataRow | null) => void }) {
  const [text, setText] = useState(() => value == null && nullable ? '' : JSON.stringify(objectValue(value), null, 2));
  const [error, setError] = useState<string | null>(null);
  function apply() {
    if (nullable && !text.trim()) { setError(null); onChange(null); return; }
    try {
      const parsed: unknown = JSON.parse(text);
      if (!isObject(parsed)) { setError('必须是 JSON 对象。'); return; }
      setError(null); onChange(parsed);
    } catch { setError('JSON 格式不正确。'); }
  }
  return <FormField label={label} wide><textarea rows={9} value={text} onChange={(event) => setText(event.target.value)} onBlur={apply} />{error ? <span className="schema-field-error">{error}</span> : null}</FormField>;
}

function parseDefinition(value: string): { definition: DataRow; error: string | null } {
  try {
    const parsed: unknown = JSON.parse(value);
    return isObject(parsed) ? { definition: parsed, error: null } : { definition: {}, error: '根节点必须是对象' };
  } catch (reason) {
    return { definition: {}, error: reason instanceof Error ? reason.message : '未知错误' };
  }
}

function newProperty(): DataRow {
  const suffix = Date.now().toString(36);
  return {
    pointId: `property.${suffix}`, name: '新属性', dataType: 'Decimal', accessMode: 'Read',
    unit: null, precision: null, scale: 1, offset: 0, minimum: null, maximum: null, enumMap: null,
    samplingMode: 'Poll', samplingIntervalMilliseconds: 5000,
    deadband: null, qualityPolicy: 'accept', sensitivity: 'Internal', address: null, length: 0,
  };
}

function newEvent(): DataRow {
  return { eventType: `event.${Date.now().toString(36)}`, name: '新事件', payloadSchema: '{}', sensitivity: 'Internal' };
}

function newFunction(): DataRow {
  return {
    functionId: `function.${Date.now().toString(36)}`, name: '新功能', inputSchema: '{}', riskLevel: 'Low',
    mutualExclusionScope: 'device', timeoutMilliseconds: 10000, offlinePolicy: 'Reject', idempotent: true,
    retryable: false, successCriterion: 'DeviceAcknowledged', readbackExpression: null,
  };
}

function arrayValue(value: unknown): DataRow[] { return Array.isArray(value) ? value.filter(isObject) : []; }
function objectValue(value: unknown): DataRow { return isObject(value) ? value : {}; }
function isObject(value: unknown): value is DataRow { return typeof value === 'object' && value !== null && !Array.isArray(value); }
function replaceAt(values: DataRow[], index: number, value: DataRow): DataRow[] { return values.map((item, itemIndex) => itemIndex === index ? value : item); }
function removeAt(values: DataRow[], index: number): DataRow[] { return values.filter((_, itemIndex) => itemIndex !== index); }
function textValue(value: unknown, fallback = ''): string { return typeof value === 'string' ? value : fallback; }
function numberText(value: unknown, fallback?: number): number | '' { return typeof value === 'number' ? value : fallback ?? ''; }
function nullableNumber(value: string): number | null { return value === '' ? null : Number(value); }
function numericValue(value: string, fallback: number): number { return value === '' ? fallback : Number(value); }
function nullableText(value: string): string | null { return value.trim() ? value : null; }
const optionLabels: Record<string, string> = { Boolean: '开关', Integer: '整数', Decimal: '数值', String: '文本', Enumeration: '枚举', Timestamp: '时间', Object: '结构化数据', Read: '只读', Write: '只写', ReadWrite: '读写', None: '不主动采集', Poll: '轮询采集', Push: '设备上报', Subscribe: '订阅更新', Calculated: '平台计算', Public: '公开', Internal: '内部', Confidential: '敏感', Secret: '机密', Low: '低', Medium: '中', High: '高', Critical: '关键', Reject: '拒绝', QueueUntilOnline: '等待上线', Accepted: '已接收', DeviceAcknowledged: '设备已响应', StateConfirmed: '状态已确认' };
function option(value: string) { return <option key={value} value={value}>{optionLabels[value] ?? value}</option>; }
