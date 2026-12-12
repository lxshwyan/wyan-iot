import { useMemo, useState } from 'react';
import { ArrowLeft, CopyPlus, Download, Plus, SquarePen, Trash2 } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { downloadJson } from '../components/export-data';
import { createSchemaDefaults } from '../components/SchemaForm';
import { ProfileDefinitionEditor } from '../components/ProfileDefinitionEditor';
import {
  ConfirmAction,
  DataTable,
  FormField,
  LoadingTable,
  Modal,
  Notice,
  PageHeader,
  StatusText,
  SubmitForm,
  TableToolbar,
  formatValue,
  useFilteredRows,
  type TableColumn,
} from '../components/ProductUI';

const searchKeys = ['name', 'category', 'driverId', 'description'];
const emptyProductDraft = { name: '', manufacturer: '', model: '' };

type TemplateEditor = {
  templateId: string | undefined;
  revision: number | undefined;
  name: string;
  category: string;
  description: string;
  definition: string;
};

export function ProductTemplatesPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const templates = useApiQuery<DataRow[]>(
    (signal) => platform.api.request(`/api/v1/products/templates?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId],
    Boolean(tenantId),
  );
  const [search, setSearch] = useState('');
  const [category, setCategory] = useState('');
  const [selected, setSelected] = useState<DataRow | null>(null);
  const [createTemplate, setCreateTemplate] = useState<DataRow | null>(null);
  const [productDraft, setProductDraft] = useState(emptyProductDraft);
  const [editor, setEditor] = useState<TemplateEditor | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const categories = useMemo(
    () => [...new Set((templates.data ?? []).map((item) => String(item.category)).filter(Boolean))].sort((left, right) => left.localeCompare(right, 'zh-CN')),
    [templates.data],
  );
  const categoryRows = category ? (templates.data ?? []).filter((item) => String(item.category) === category) : (templates.data ?? []);
  const rows = useFilteredRows(categoryRows, search, searchKeys);

  const columns: readonly TableColumn[] = [
    { key: 'name', label: '模板名称', width: '23%', render: (row) => <span className="device-scope-picker__device"><strong>{formatValue(row.name)}</strong><small>{formatValue(row.category)}</small></span> },
    { key: 'source', label: '来源', width: '11%', render: (row) => <StatusText status={row.editable ? 'Draft' : 'Published'} label={row.editable ? '我的模板' : '平台内置'} /> },
    { key: 'driverId', label: '接入驱动', width: '19%', render: (row) => <span className="mono-value">{formatValue(row.driverId)}</span> },
    { key: 'capabilities', label: '物模型能力', width: '21%', render: (row) => <span className="device-scope-picker__device"><strong>{formatValue(row.propertyCount)} 属性</strong><small>{formatValue(row.functionCount)} 功能 · {formatValue(row.eventCount)} 事件</small></span> },
    { key: 'description', label: '适用说明', width: '26%' },
  ];

  function startNew() {
    setEditor({ templateId: undefined, revision: undefined, name: '', category: '通用设备', description: '', definition: JSON.stringify(blankDefinition(), null, 2) });
    setSelected(null);
    setError(null);
  }

  async function downloadSimulatorDevices() {
    setSubmitting(true);
    setError(null);
    try {
      const detail = await platform.api.request<DataRow>(`/api/v1/products/templates/modbus-tcp-environment-controller?tenantId=${encodeURIComponent(tenantId)}`);
      const transport = createSchemaDefaults(detail.transportConfigSchema);
      const device = createSchemaDefaults(detail.deviceConfigSchema);
      const rows = [1, 2].map(unitId => ({
        name: `联调环境控制器 ${unitId}`,
        externalId: `modbus-env-${String(unitId).padStart(3, '0')}`,
        kind: 'Device',
        connectionMode: 'DriverManaged',
        transportConfig: { ...transport, host: 'modbus-simulator', port: 1502 },
        deviceConfig: { ...device, unitId },
      }));
      downloadJson('Modbus联调设备-01-02', { rows });
    } catch (reason) {
      setError(messageOf(reason, '无法下载联调设备，请重试'));
    } finally {
      setSubmitting(false);
    }
  }

  async function startEdit(template: DataRow) {
    setSubmitting(true);
    setError(null);
    try {
      const detail = await platform.api.request<DataRow>(`/api/v1/products/templates/${encodeURIComponent(String(template.templateId))}?tenantId=${encodeURIComponent(tenantId)}`);
      const editable = Boolean(detail.editable);
      const name = editable ? String(detail.name) : `${String(detail.name)} 副本`;
      setEditor({
        templateId: editable ? String(detail.templateId) : undefined,
        revision: editable ? Number(detail.revision) : undefined,
        name,
        category: String(detail.category),
        description: String(detail.description),
        definition: JSON.stringify(toEditableDefinition(detail, name), null, 2),
      });
      setSelected(null);
    } catch (reason) {
      setError(messageOf(reason, '模板详情读取失败'));
    } finally {
      setSubmitting(false);
    }
  }

  async function saveTemplate() {
    if (!editor || !editor.name.trim() || !editor.category.trim() || !editor.description.trim()) return;
    setSubmitting(true);
    setError(null);
    try {
      const definition = JSON.parse(editor.definition) as DataRow;
      const body = {
        tenantId,
        ...(editor.templateId ? { expectedRevision: editor.revision } : {}),
        name: editor.name.trim(),
        category: editor.category.trim(),
        description: editor.description.trim(),
        driverId: requiredText(definition.driverId, '接入驱动'),
        driverVersionRange: requiredText(definition.driverVersionRange, '驱动版本'),
        transportConfigSchema: stringifyObject(definition.transportConfigSchema, '传输配置 Schema'),
        deviceConfigSchema: stringifyObject(definition.deviceConfigSchema, '设备配置 Schema'),
        properties: requiredArray(definition.properties, '属性'),
        functions: requiredArray(definition.functions, '功能'),
        events: requiredArray(definition.events, '事件'),
        widgetHints: definition.widgetHints == null ? null : stringifyObject(definition.widgetHints, '组件提示'),
        platformContractRange: requiredText(definition.platformContractRange, '平台契约范围'),
      };
      await platform.api.request(editor.templateId ? `/api/v1/products/templates/${encodeURIComponent(editor.templateId)}` : '/api/v1/products/templates', {
        method: editor.templateId ? 'PUT' : 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
      });
      setEditor(null);
      templates.reload();
    } catch (reason) {
      setError(messageOf(reason, '模板保存失败'));
    } finally {
      setSubmitting(false);
    }
  }

  async function deleteTemplate() {
    if (!selected?.editable) return;
    setSubmitting(true);
    setError(null);
    try {
      await platform.api.request(`/api/v1/products/templates/${encodeURIComponent(String(selected.templateId))}?tenantId=${encodeURIComponent(tenantId)}&expectedRevision=${encodeURIComponent(String(selected.revision))}`, { method: 'DELETE' });
      setSelected(null);
      templates.reload();
    } catch (reason) {
      setError(messageOf(reason, '模板删除失败'));
      throw reason;
    } finally {
      setSubmitting(false);
    }
  }

  function openCreateProduct(template: DataRow) {
    setSelected(null);
    setCreateTemplate(template);
    setProductDraft({ ...emptyProductDraft, name: String(template.name ?? '') });
    setError(null);
  }

  async function createProduct() {
    if (!createTemplate || !productDraft.name.trim() || !productDraft.manufacturer.trim() || !productDraft.model.trim()) return;
    setSubmitting(true);
    setError(null);
    try {
      const created = await platform.api.request<DataRow>(`/api/v1/products/templates/${encodeURIComponent(String(createTemplate.templateId))}`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ tenantId, name: productDraft.name.trim(), manufacturer: productDraft.manufacturer.trim(), model: productDraft.model.trim() }),
      });
      window.sessionStorage.setItem('iot.openProductId', String(created.id));
      window.location.hash = '/products';
    } catch (reason) {
      setError(messageOf(reason, '产品草稿创建失败'));
    } finally {
      setSubmitting(false);
    }
  }

  if (editor) {
    return <>
      <PageHeader
        title={editor.templateId ? '编辑产品模板' : '新建产品模板'}
        description={editor.templateId ? '修改后只影响后续创建的产品，不会改动已有产品和设备' : '把同型号设备的物模型和接入配置沉淀为可复用模板'}
        actions={<><Button variant="secondary" disabled={submitting} onClick={() => setEditor(null)}><ArrowLeft />返回模板列表</Button><Button disabled={submitting || !editor.name.trim() || !editor.category.trim() || !editor.description.trim()} onClick={() => void saveTemplate()}>{submitting ? '保存中…' : '保存模板'}</Button></>}
      />
      <section className="detail-section">
        <header><div><h3>模板信息</h3><p>用于区分型号和使用场景，创建产品时可以继续调整。</p></div></header>
        <SubmitForm onSubmit={saveTemplate}>
          <FormField label="模板名称"><input autoFocus value={editor.name} onChange={(event) => setEditor({ ...editor, name: event.target.value })} placeholder="例如：Modbus TCP 环境控制器" /></FormField>
          <FormField label="模板分类"><input value={editor.category} onChange={(event) => setEditor({ ...editor, category: event.target.value })} placeholder="例如：环境监测" /></FormField>
          <FormField label="适用说明" wide><textarea rows={3} value={editor.description} onChange={(event) => setEditor({ ...editor, description: event.target.value })} placeholder="说明适用设备、已经验证的能力与交付注意事项" /></FormField>
        </SubmitForm>
      </section>
      <section className="detail-section">
        <header><div><h3>物模型与接入配置</h3><p>维护属性、功能、事件、驱动和连接字段。</p></div></header>
        <ProfileDefinitionEditor value={editor.definition} onChange={(definition) => setEditor({ ...editor, definition })} hideName />
      </section>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </>;
  }

  return <>
    <PageHeader title="产品模板" description="复用物模型、接入驱动和默认配置创建产品草稿" actions={<><Button variant="secondary" onClick={() => { window.location.hash = '/products'; }}><ArrowLeft />返回产品管理</Button><Button disabled={!platform.can('products.write', 'product-template')} onClick={startNew}><Plus />新增模板</Button></>} />
    <TableToolbar search={search} onSearch={setSearch} placeholder="搜索模板、分类、驱动或说明" actions={<select className="table-filter" aria-label="按模板分类筛选" value={category} onChange={(event) => setCategory(event.target.value)}><option value="">全部分类</option>{categories.map((item) => <option key={item} value={item}>{item}</option>)}</select>} />
    <LoadingTable loading={templates.loading} error={templates.error} onRetry={templates.reload}><DataTable rows={rows} columns={columns} rowKey="templateId" onRowClick={setSelected} rowActionLabel="查看" empty="没有符合条件的产品模板" /></LoadingTable>
    {error && !selected && !createTemplate ? <Notice tone="danger">{error}</Notice> : null}

    <Modal open={Boolean(selected)} title={String(selected?.name ?? '')} description={`${String(selected?.category ?? '')} · ${String(selected?.driverId ?? '')}`} onClose={() => { setSelected(null); setError(null); }} footer={<>
      {selected?.editable ? <ConfirmAction title="删除产品模板" description="删除后不能再用它创建产品，已创建的产品和设备不受影响。" confirmation={`确认删除“${String(selected?.name ?? '')}”？`} confirmLabel="确认删除" pendingLabel="删除中…" disabled={submitting} onConfirm={deleteTemplate}><Trash2 />删除模板</ConfirmAction> : null}
      <Button variant="secondary" disabled={submitting} onClick={() => selected && void startEdit(selected)}>{selected?.editable ? <><SquarePen />编辑模板</> : <><CopyPlus />复制后编辑</>}</Button>
      <Button disabled={submitting} onClick={() => selected && openCreateProduct(selected)}><CopyPlus />使用此模板</Button>
    </>}>
      <div className="detail-stack">
        <dl className="definition-grid">
          <div><dt>来源</dt><dd>{selected?.editable ? '我的模板，可修改' : '平台内置，只读'}</dd></div>
          <div><dt>模板分类</dt><dd>{formatValue(selected?.category)}</dd></div>
          <div><dt>接入驱动</dt><dd className="mono-value">{formatValue(selected?.driverId)}</dd></div>
          <div><dt>模板标识</dt><dd className="mono-value">{formatValue(selected?.templateId)}</dd></div>
          <div><dt>属性</dt><dd>{formatValue(selected?.propertyCount)}</dd></div>
          <div><dt>功能 / 事件</dt><dd>{formatValue(selected?.functionCount)} / {formatValue(selected?.eventCount)}</dd></div>
        </dl>
        <p className="muted">{formatValue(selected?.description)}</p>
        {selected?.templateId === 'modbus-tcp-environment-controller' && (
          <Button variant="secondary" disabled={submitting} onClick={() => void downloadSimulatorDevices()}>
            <Download />下载联调设备 JSON（1、2 号）
          </Button>
        )}
        {error ? <Notice tone="danger">{error}</Notice> : null}
      </div>
    </Modal>

    <Modal open={Boolean(createTemplate)} title="创建产品草稿" description={`基于“${String(createTemplate?.name ?? '')}”复制物模型与接入配置`} onClose={() => { if (!submitting) setCreateTemplate(null); }} footer={<><Button variant="secondary" disabled={submitting} onClick={() => setCreateTemplate(null)}>取消</Button><Button disabled={submitting || !productDraft.name.trim() || !productDraft.manufacturer.trim() || !productDraft.model.trim()} onClick={() => void createProduct()}>{submitting ? '创建中…' : '创建并编辑'}</Button></>}>
      <SubmitForm onSubmit={createProduct}>
        <FormField label="产品名称" wide><input autoFocus value={productDraft.name} onChange={(event) => setProductDraft({ ...productDraft, name: event.target.value })} placeholder="同一类设备的统一名称" /></FormField>
        <FormField label="厂商"><input value={productDraft.manufacturer} onChange={(event) => setProductDraft({ ...productDraft, manufacturer: event.target.value })} placeholder="设备厂商或自有品牌" /></FormField>
        <FormField label="产品型号"><input value={productDraft.model} onChange={(event) => setProductDraft({ ...productDraft, model: event.target.value })} placeholder="设备铭牌型号" /></FormField>
      </SubmitForm>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
  </>;
}

function blankDefinition(): DataRow {
  return { name: '', driverId: 'mqtt.normalized', driverVersionRange: '1.x', transportConfigSchema: {}, deviceConfigSchema: {}, properties: [], functions: [], events: [], widgetHints: null, platformContractRange: '1.x' };
}

function toEditableDefinition(template: DataRow, name: string): DataRow {
  return {
    name,
    driverId: template.driverId,
    driverVersionRange: template.driverVersionRange,
    transportConfigSchema: parseEmbeddedObject(template.transportConfigSchema),
    deviceConfigSchema: parseEmbeddedObject(template.deviceConfigSchema),
    properties: Array.isArray(template.properties) ? template.properties : [],
    functions: Array.isArray(template.functions) ? template.functions : [],
    events: Array.isArray(template.events) ? template.events : [],
    widgetHints: template.widgetHints == null ? null : parseEmbeddedObject(template.widgetHints),
    platformContractRange: template.platformContractRange,
  };
}

function parseEmbeddedObject(value: unknown): DataRow {
  if (typeof value === 'object' && value !== null && !Array.isArray(value)) return value as DataRow;
  if (typeof value !== 'string' || !value.trim()) return {};
  const parsed = JSON.parse(value) as unknown;
  if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) throw new Error('模板中的 JSON Schema 不是对象');
  return parsed as DataRow;
}

function requiredText(value: unknown, label: string): string {
  if (typeof value !== 'string' || !value.trim()) throw new Error(`${label}不能为空`);
  return value.trim();
}

function requiredArray(value: unknown, label: string): unknown[] {
  if (!Array.isArray(value)) throw new Error(`${label}必须是数组`);
  return value;
}

function stringifyObject(value: unknown, label: string): string {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new Error(`${label}必须是 JSON 对象`);
  return JSON.stringify(value);
}

function messageOf(reason: unknown, fallback: string): string {
  return reason instanceof Error ? reason.message : fallback;
}
