import { SearchableSelect } from '../components/SearchableSelect';
import { CompactText } from '../components/CompactText';
import { useEffect, useMemo, useRef, useState } from 'react';
import { Download, FilePlus2, LayoutTemplate, Plus, SquarePen, Upload, WandSparkles } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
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
  formatDate,
  formatValue,
  useFilteredRows,
  type TableColumn,
} from '../components/ProductUI';

const searchKeys = ['name', 'manufacturer', 'model', 'driverId', 'status'];

const emptyProductDraft = { name: '', manufacturer: '', model: '', driverId: 'mqtt.normalized', driverVersionRange: '1.x' };

export function ProductsPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const canManage = platform.can('products.write', 'product-profile');
  const query = useApiQuery<DataRow[]>(async (signal) => {
    return platform.api.requestAll<DataRow>(`/api/v1/products/?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal });
  }, [platform.api, tenantId], Boolean(tenantId));
  const devices = useApiQuery<DataRow[]>(async (signal) => {
    return platform.api.requestAll<DataRow>(`/api/v1/devices/?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal });
  }, [platform.api, tenantId], Boolean(tenantId));
  const driverInventory = useApiQuery<DataRow>(
    (signal) => platform.api.request(`/api/v1/operations/drivers?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));
  const [search, setSearch] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [selected, setSelected] = useState<DataRow | null>(null);
  const [createOpen, setCreateOpen] = useState(false);
  const [createStep, setCreateStep] = useState<1 | 2 | 3 | 4>(1);
  const [importOpen, setImportOpen] = useState(false);
  const [definitionOpen, setDefinitionOpen] = useState(false);
  const [mutationError, setMutationError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [draft, setDraft] = useState(emptyProductDraft);
  const [createDefinition, setCreateDefinition] = useState(() => JSON.stringify(createProductDefinition(emptyProductDraft), null, 2));
  const [importText, setImportText] = useState('');
  const [importFilename, setImportFilename] = useState('');
  const appliedDriver = useRef('');
  const [importKind, setImportKind] = useState<'profile' | 'aliyun-tsl'>('profile');
  const [importMeta, setImportMeta] = useState({ name: '', manufacturer: '', model: '', driverId: 'mqtt.normalized', driverVersionRange: '1.x' });
  const [definitionText, setDefinitionText] = useState('');
  useEffect(() => {
    if (new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('create') === 'true') setCreateOpen(true);
  }, []);
  const versionsByProductKey = useMemo(() => groupProductVersions(query.data ?? []), [query.data]);
  const deviceCountByProductKey = useMemo(() => countDevicesByProduct(devices.data ?? [], query.data ?? []), [devices.data, query.data]);
  const products = useMemo<DataRow[]>(() => [...versionsByProductKey.values()].flatMap((versions) => {
    const latest = versions[0];
    if (!latest) return [];
    return [{
      ...latest,
      __versionCount: versions.length,
      __deviceCount: deviceCountByProductKey.get(String(latest.profileKey)) ?? 0,
      __capabilityCount: capabilityCount(latest),
    }];
  }), [deviceCountByProductKey, versionsByProductKey]);
  const statusRows = statusFilter ? products.filter((product) => String(product.status) === statusFilter) : products;
  const rows = useFilteredRows(statusRows, search, searchKeys);
  const driverCatalog = (driverInventory.data?.catalog as DataRow[] | undefined) ?? [];
  const driverOptions = driverCatalog.filter((manifest, index) => driverCatalog.findIndex((item) => item.driverId === manifest.driverId) === index);
  const selectedManifest = driverOptions.find((manifest) => manifest.driverId === draft.driverId);
  useEffect(() => {
    const requested = new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('driverId');
    if (!requested || appliedDriver.current === requested) return;
    const manifest = (driverInventory.data?.catalog as DataRow[] | undefined)?.find((item) => item.driverId === requested);
    if (!manifest) return;
    appliedDriver.current = requested;
    const next = { ...emptyProductDraft, driverId: requested, driverVersionRange: String(manifest.version) };
    setDraft(next); setCreateDefinition(mergeProductDefinition(JSON.stringify(createProductDefinition(next)), next, manifest));
  }, [driverInventory.data]);
  async function loadProductFile(file: File | undefined) {
    if (!file) return;
    setMutationError(null);
    if (file.size > 2 * 1024 * 1024) { setMutationError('文件不能超过 2 MB。'); return; }
    try { const text = await file.text(); JSON.parse(text); setImportText(text); setImportFilename(file.name); }
    catch { setMutationError('请选择有效的 JSON 文件。'); }
  }


  useEffect(() => {
    const pendingId = window.sessionStorage.getItem('iot.openProductId');
    if (!pendingId || !query.data) return;
    const created = query.data.find((item) => String(item.id) === pendingId);
    if (!created) return;
    window.sessionStorage.removeItem('iot.openProductId');
    setSelected(created);
    setDefinitionText(JSON.stringify(toEditableDefinition(created), null, 2));
    setDefinitionOpen(true);
  }, [query.data]);

  const columns: readonly TableColumn[] = [
    { key: 'name', label: '产品名称', width: '20%', render: (row) => <span className="device-scope-picker__device"><strong>{String(row.name)}</strong><small>{String(row.manufacturer)} · {String(row.model)}</small></span> },
    { key: '__capabilityCount', label: '物模型', width: '18%', render: (row) => capabilitySummary(row) },
    { key: 'driverId', label: '接入方式', width: '20%', render: (row) => <span className="device-scope-picker__device"><strong>{String(row.driverId)}</strong><small>驱动 {String(row.driverVersionRange)}</small></span> },
    { key: 'version', label: '当前版本', width: '13%', render: (row) => <span className="device-scope-picker__device"><strong>V{formatValue(row.version)}</strong><small>共 {formatValue(row.__versionCount)} 个版本</small></span> },
    { key: '__deviceCount', label: '设备数', width: '9%' },
    { key: 'status', label: '状态', width: '10%', render: (row) => <StatusText status={row.status} /> },
    { key: 'createdAt', label: '更新时间', width: '14%', render: (row) => formatDate(row.createdAt) },
  ];

  async function createProduct() {
    if (!draft.name.trim() || !draft.manufacturer.trim() || !draft.model.trim()) return;
    await mutate(async () => {
      const definition = JSON.parse(createDefinition) as Record<string, unknown>;
      const created = await platform.api.request<DataRow>('/api/v1/products/', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          tenantId, name: draft.name.trim(), manufacturer: draft.manufacturer.trim(), model: draft.model.trim(),
          driverId: requiredText(definition.driverId, '接入驱动'),
          driverVersionRange: requiredText(definition.driverVersionRange, '驱动版本'),
          transportConfigSchema: stringifyObject(definition.transportConfigSchema, '传输配置 Schema'),
          deviceConfigSchema: stringifyObject(definition.deviceConfigSchema, '设备配置 Schema'),
          properties: requiredArray(definition.properties, '属性'),
          functions: requiredArray(definition.functions, '功能'),
          events: requiredArray(definition.events, '事件'),
          widgetHints: definition.widgetHints == null ? null : stringifyObject(definition.widgetHints, '组件提示'),
          platformContractRange: requiredText(definition.platformContractRange, '平台契约范围'),
        }),
      });
      setCreateOpen(false);
      setCreateStep(1);
      setDraft(emptyProductDraft);
      setCreateDefinition(JSON.stringify(createProductDefinition(emptyProductDraft), null, 2));
      query.reload();
      setSelected(created);
    });
  }

  async function importProduct() {
    await mutate(async () => {
      const document = JSON.parse(importText) as unknown;
      let imported: DataRow;
      if (importKind === 'profile') {
        imported = await platform.api.request<DataRow>('/api/v1/products/import', {
          method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ document }),
        });
      } else {
        imported = await platform.api.request<DataRow>('/api/v1/products/import/aliyun-tsl', {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ tenantId, ...importMeta, tsl: document }),
        });
      }
      setImportOpen(false);
      setImportText('');
      query.reload();
      setSelected(imported);
      setDefinitionText(JSON.stringify(toEditableDefinition(imported), null, 2));
      setDefinitionOpen(true);
    });
  }

  async function lifecycle(action: 'publish' | 'versions' | 'deprecate') {
    if (!selected) return;
    await mutate(async () => {
      const suffix = action === 'versions' ? 'versions' : action;
      const body = action === 'versions' ? undefined : JSON.stringify({ expectedRevision: selected.revision, allowBreakingChanges: false });
      const updated = await platform.api.request<DataRow>(`/api/v1/products/${encodeURIComponent(String(selected.id))}/${suffix}?tenantId=${encodeURIComponent(tenantId)}`, {
        method: 'POST', ...(body ? { headers: { 'Content-Type': 'application/json' }, body } : {}),
      });
      setSelected(updated);
      if (action === 'versions') {
        setDefinitionText(JSON.stringify(toEditableDefinition(updated), null, 2));
        setDefinitionOpen(true);
      }
      query.reload();
    });
  }

  async function exportProduct() {
    if (!selected) return;
    await mutate(async () => {
      const document = await platform.api.request<unknown>(`/api/v1/products/${encodeURIComponent(String(selected.id))}/export?tenantId=${encodeURIComponent(tenantId)}`);
      const blob = new Blob([JSON.stringify(document, null, 2)], { type: 'application/json' });
      const url = URL.createObjectURL(blob);
      const anchor = window.document.createElement('a');
      anchor.href = url;
      anchor.download = `${String(selected.name)}-v${String(selected.version)}.json`;
      anchor.click();
      URL.revokeObjectURL(url);
    });
  }

  async function exportAliyunTsl() {
    if (!selected) return;
    await mutate(async () => {
      const document = await platform.api.request<unknown>(`/api/v1/products/${encodeURIComponent(String(selected.id))}/export/aliyun-tsl?tenantId=${encodeURIComponent(tenantId)}`);
      const blob = new Blob([JSON.stringify(document, null, 2)], { type: 'application/json' });
      const url = URL.createObjectURL(blob);
      const anchor = window.document.createElement('a');
      anchor.href = url;
      anchor.download = `${String(selected.name)}-aliyun-tsl.json`;
      anchor.click();
      URL.revokeObjectURL(url);
    });
  }

  function openDefinitionEditor() {
    if (!selected) return;
    setMutationError(null);
    setDefinitionText(JSON.stringify(toEditableDefinition(selected), null, 2));
    setDefinitionOpen(true);
  }

  async function saveDefinition() {
    if (!selected) return;
    await mutate(async () => {
      const definition = JSON.parse(definitionText) as Record<string, unknown>;
      const updated = await platform.api.request<DataRow>(`/api/v1/products/${encodeURIComponent(String(selected.id))}/definition?tenantId=${encodeURIComponent(tenantId)}`, {
        method: 'PUT', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          expectedRevision: selected.revision,
          name: requiredText(definition.name, '产品名称'),
          manufacturer: requiredText(definition.manufacturer ?? selected.manufacturer, '设备厂商'),
          model: requiredText(definition.model ?? selected.model, '产品型号'),
          driverId: requiredText(definition.driverId, '驱动标识'),
          driverVersionRange: requiredText(definition.driverVersionRange, '驱动版本范围'),
          transportConfigSchema: stringifyObject(definition.transportConfigSchema, '传输配置 Schema'),
          deviceConfigSchema: stringifyObject(definition.deviceConfigSchema, '设备配置 Schema'),
          properties: requiredArray(definition.properties, '属性'),
          functions: requiredArray(definition.functions, '功能'),
          events: requiredArray(definition.events, '事件'),
          widgetHints: definition.widgetHints == null ? null : stringifyObject(definition.widgetHints, '组件提示'),
          platformContractRange: requiredText(definition.platformContractRange, '平台契约范围'),
        }),
      });
      setSelected(updated);
      setDefinitionOpen(false);
      query.reload();
    });
  }

  function useModbusTemplate() {
    setDefinitionText(JSON.stringify(modbusDefinitionTemplate(String(selected?.name ?? 'Modbus TCP 物模型')), null, 2));
  }

  function openCreate() {
    setMutationError(null);
    setCreateStep(1);
    setDraft(emptyProductDraft);
    setCreateDefinition(JSON.stringify(createProductDefinition(emptyProductDraft), null, 2));
    setCreateOpen(true);
  }

  function selectCreateDriver(driverId: string) {
    const manifest = driverOptions.find((item) => item.driverId === driverId);
    const nextDraft = { ...draft, driverId, driverVersionRange: manifest ? String(manifest.version) : '1.x' };
    setDraft(nextDraft);
    setCreateDefinition((current) => mergeProductDefinition(current, nextDraft, manifest));
    setMutationError(null);
  }

  function advanceCreate() {
    setMutationError(null);
    if (createStep === 1) {
      if (!draft.name.trim() || !draft.manufacturer.trim() || !draft.model.trim()) {
        setMutationError('请填写产品名称、厂商和型号。');
        return;
      }
      setCreateStep(2);
      return;
    }
    if (createStep === 2) {
      try {
        const definition = JSON.parse(createDefinition) as Record<string, unknown>;
        requiredArray(definition.properties, '属性');
        requiredArray(definition.functions, '功能');
        requiredArray(definition.events, '事件');
        setCreateStep(3);
      } catch (reason) {
        setMutationError(reason instanceof Error ? reason.message : '物模型定义无效');
      }
      return;
    }
    if (createStep === 3) {
      if (!draft.driverId) {
        setMutationError('请选择接入驱动。');
        return;
      }
      setCreateDefinition((current) => mergeProductDefinition(current, draft, selectedManifest));
      setCreateStep(4);
    }
  }

  async function mutate(action: () => Promise<void>) {
    setSubmitting(true);
    setMutationError(null);
    try { await action(); } catch (reason) { setMutationError(reason instanceof Error ? reason.message : '操作失败'); }
    finally { setSubmitting(false); }
  }

  return (
    <>
      <PageHeader title="产品管理" description="产品、物模型、接入配置和版本统一管理" actions={<><Button variant="secondary" onClick={() => { window.location.hash = '/product-templates'; }}><LayoutTemplate />产品模板</Button><Button variant="secondary" disabled={!canManage} onClick={() => setImportOpen(true)}><Upload />导入产品定义</Button><Button disabled={!canManage} onClick={openCreate}><Plus />新建产品</Button></>} />
      <TableToolbar search={search} onSearch={setSearch} placeholder="搜索产品、厂商、型号或驱动" actions={<select className="table-filter" aria-label="按产品状态筛选" value={statusFilter} onChange={(event) => setStatusFilter(event.target.value)}><option value="">全部状态</option><option value="Draft">草稿</option><option value="Published">已发布</option><option value="Deprecated">已废弃</option></select>} />
      <LoadingTable loading={query.loading || devices.loading} error={query.error ?? devices.error}><DataTable rows={rows} columns={columns} onRowClick={setSelected} empty="暂无产品，可从空白、模板或导入定义创建" /></LoadingTable>

      <Modal open={createOpen && canManage} title="新建产品" description="" onClose={() => setCreateOpen(false)} wide footer={<><Button variant="secondary" onClick={() => createStep === 1 ? setCreateOpen(false) : setCreateStep((createStep - 1) as 1 | 2 | 3)}> {createStep === 1 ? '取消' : '上一步'}</Button>{createStep < 4 ? <Button onClick={advanceCreate}>{createStep === 1 ? '下一步：物模型' : createStep === 2 ? '下一步：接入配置' : '下一步：确认'}</Button> : <Button onClick={() => void createProduct()} disabled={submitting}>{submitting ? '创建中' : '创建产品草稿'}</Button>}</>}>
        <div className="creation-steps" aria-label="产品创建进度"><span data-active={createStep === 1} data-complete={createStep > 1}><b>1</b>产品信息</span><i /><span data-active={createStep === 2} data-complete={createStep > 2}><b>2</b>物模型</span><i /><span data-active={createStep === 3} data-complete={createStep > 3}><b>3</b>接入配置</span><i /><span data-active={createStep === 4}><b>4</b>确认</span></div>
        {createStep === 1 ? <SubmitForm onSubmit={advanceCreate}>
          <FormField label="产品名称" wide><input autoFocus value={draft.name} onChange={(event) => setDraft({ ...draft, name: event.target.value })} placeholder="例如：机房温湿度传感器" /></FormField>
          <FormField label="厂商"><input value={draft.manufacturer} onChange={(event) => setDraft({ ...draft, manufacturer: event.target.value })} placeholder="设备厂商或自有品牌" /></FormField>
          <FormField label="产品型号"><input value={draft.model} onChange={(event) => setDraft({ ...draft, model: event.target.value })} placeholder="设备铭牌型号" /></FormField>
        </SubmitForm> : null}
        {createStep === 2 ? <ProfileDefinitionEditor driverOptions={driverOptions} value={createDefinition} onChange={setCreateDefinition} mode="capabilities" /> : null}
        {createStep === 3 ? <div className="detail-stack">
          <SearchableSelect label="接入驱动" value={draft.driverId} onChange={selectCreateDriver} options={[{ value: 'mqtt.normalized', label: 'MQTT / HTTP 标准主动上报' }, ...driverOptions.filter((item) => item.driverId !== 'mqtt.normalized').map((manifest) => ({ value: String(manifest.driverId), label: String(manifest.protocol), description: `${String(manifest.vendor)} · ${String(manifest.version)} · ${String(manifest.driverId)}` }))]} />
          {selectedManifest ? <div className="driver-selection-summary"><div><span>驱动</span><strong>{String(selectedManifest.driverId)}</strong></div><div><span>版本</span><strong>{String(selectedManifest.version)}</strong></div><div><span>传输</span><strong>{formatValue(selectedManifest.transportTypes)}</strong></div><div><span>能力</span><strong>{formatValue(selectedManifest.capabilities)}</strong></div></div> : <Notice>标准主动上报适用于设备按平台 MQTT/HTTP 数据格式上报属性与事件，并接收功能调用。</Notice>}
        </div> : null}
        {createStep === 4 ? <ProductCreateReview draft={draft} definitionText={createDefinition} manifest={selectedManifest} /> : null}
        {!driverInventory.loading && !driverInventory.error && driverCatalog.length === 0 ? <Notice tone="warning">当前没有活动 DeviceGateway 上报驱动。仍可创建 MQTT/HTTP 主动上报产品；工业协议产品请先启动 Gateway。</Notice> : null}
        {mutationError ? <Notice tone="danger">{mutationError}</Notice> : null}
      </Modal>

      <Modal open={importOpen && canManage} title="导入产品定义" description="" onClose={() => setImportOpen(false)} footer={<><Button variant="secondary" onClick={() => setImportOpen(false)}>取消</Button><Button onClick={() => void importProduct()} disabled={submitting || !importText.trim() || (importKind === 'aliyun-tsl' && (!importMeta.name.trim() || !importMeta.manufacturer.trim() || !importMeta.model.trim()))}>导入为产品草稿</Button></>} wide>
        <div className="detail-stack">
          <FormField label="导入格式"><select value={importKind} onChange={(event) => setImportKind(event.target.value as 'profile' | 'aliyun-tsl')}><option value="profile">平台 Profile 1.0</option><option value="aliyun-tsl">阿里云 TSL</option></select></FormField>
          {importKind === 'aliyun-tsl' ? <div className="form-grid">
            <FormField label="产品名称"><input value={importMeta.name} onChange={(event) => setImportMeta({ ...importMeta, name: event.target.value })} /></FormField>
            <FormField label="厂商"><input value={importMeta.manufacturer} onChange={(event) => setImportMeta({ ...importMeta, manufacturer: event.target.value })} /></FormField>
            <FormField label="型号"><input value={importMeta.model} onChange={(event) => setImportMeta({ ...importMeta, model: event.target.value })} /></FormField>
            <SearchableSelect label="接入驱动" value={importMeta.driverId} onChange={(value) => { const manifest = driverOptions.find((item) => item.driverId === value); setImportMeta({ ...importMeta, driverId: value, driverVersionRange: manifest ? String(manifest.version) : '1.x' }); }} options={[{ value: 'mqtt.normalized', label: 'MQTT / HTTP 标准主动上报' }, ...driverOptions.filter((item) => item.driverId !== 'mqtt.normalized').map((manifest) => ({ value: String(manifest.driverId), label: String(manifest.protocol), description: String(manifest.driverId) }))]} />
            <FormField label="驱动版本"><input value={importMeta.driverVersionRange} onChange={(event) => setImportMeta({ ...importMeta, driverVersionRange: event.target.value })} /></FormField>
          </div> : null}
          <FormField label="JSON 文件" wide><input type="file" accept="application/json,.json" onChange={(event) => void loadProductFile(event.target.files?.[0])} /></FormField>
          {importFilename ? <div className="import-file-name">{importFilename}</div> : null}
          <details className="workflow-advanced"><summary>查看或粘贴 JSON</summary>
          <FormField label={importKind === 'profile' ? 'Profile JSON' : '阿里云 TSL JSON'} wide><textarea rows={10} value={importText} onChange={(event) => setImportText(event.target.value)} placeholder={importKind === 'profile' ? '{"schemaVersion":"1.0","profile":{...}}' : '{"schema":"...","profile":{"version":"1.0"},"properties":[],"events":[],"services":[]}' } /></FormField></details>
        </div>
        {mutationError ? <Notice tone="danger">{mutationError}</Notice> : null}
      </Modal>

      <Modal open={Boolean(selected) && !definitionOpen} title={String(selected?.name ?? '')} description={`${String(selected?.manufacturer ?? '')} · ${String(selected?.model ?? '')}`} onClose={() => setSelected(null)} wide footer={<><Button variant="secondary" onClick={() => void exportProduct()}><Download />Profile</Button><Button variant="secondary" onClick={() => void exportAliyunTsl()}><Download />阿里 TSL</Button>{selected?.status === 'Draft' && canManage ? <><Button variant="secondary" onClick={openDefinitionEditor}><SquarePen />编辑产品定义</Button><Button onClick={() => void lifecycle('publish')} disabled={submitting}>发布产品版本</Button></> : null}{selected?.status === 'Published' && canManage ? <><a className="ui-button ui-button--primary" href={`#/devices?create=true&productProfileId=${encodeURIComponent(String(selected.id))}`}>注册该产品设备</a><Button variant="secondary" onClick={() => void lifecycle('versions')}><FilePlus2 />新建产品版本</Button><ConfirmAction title="废弃产品版本" description="废弃后不能再分配给新设备，现有设备仍保留该版本。" confirmation={`确认废弃“${String(selected.name)} V${String(selected.version)}”？`} confirmLabel="确认废弃" pendingLabel="处理中…" disabled={submitting} onConfirm={() => lifecycle('deprecate')}>废弃版本</ConfirmAction></> : null}</>}>
        {selected ? <ProductDetails product={selected} versions={versionsByProductKey.get(String(selected.profileKey)) ?? [selected]} deviceCount={deviceCountByProductKey.get(String(selected.profileKey)) ?? 0} /> : null}
        {mutationError ? <Notice tone="danger">{mutationError}</Notice> : null}
      </Modal>

      <Modal open={definitionOpen} title="编辑产品定义" description="维护该产品版本的物模型、接入配置和展示提示" onClose={() => setDefinitionOpen(false)} wide footer={<><Button variant="secondary" onClick={useModbusTemplate}><WandSparkles />填入 Modbus 示例</Button><Button variant="secondary" onClick={() => setDefinitionOpen(false)}>取消</Button><Button onClick={() => void saveDefinition()} disabled={submitting}>{submitting ? '保存中' : '保存产品定义'}</Button></>}>
        <ProfileDefinitionEditor driverOptions={driverOptions} value={definitionText} onChange={setDefinitionText} />
        {mutationError ? <Notice tone="danger">{mutationError}</Notice> : null}
      </Modal>
    </>
  );
}

function createProductDefinition(draft: typeof emptyProductDraft, manifest?: DataRow): Record<string, unknown> {
  return {
    name: draft.name,
    driverId: draft.driverId || 'mqtt.normalized',
    driverVersionRange: draft.driverVersionRange || '1.x',
    transportConfigSchema: parseEmbeddedObject(manifest?.transportConfigSchema ?? '{}'),
    deviceConfigSchema: parseEmbeddedObject(manifest?.deviceConfigSchema ?? '{}'),
    properties: [],
    functions: [],
    events: [],
    widgetHints: null,
    platformContractRange: manifest?.platformContractRange ?? '1.x',
  };
}

function mergeProductDefinition(currentText: string, draft: typeof emptyProductDraft, manifest?: DataRow): string {
  let current: Record<string, unknown> = {};
  try { current = JSON.parse(currentText) as Record<string, unknown>; } catch { /* replaced with valid defaults */ }
  const defaults = createProductDefinition(draft, manifest);
  return JSON.stringify({
    ...defaults,
    ...current,
    name: draft.name,
    driverId: draft.driverId,
    driverVersionRange: draft.driverVersionRange,
    transportConfigSchema: defaults.transportConfigSchema,
    deviceConfigSchema: defaults.deviceConfigSchema,
    platformContractRange: defaults.platformContractRange,
  }, null, 2);
}

function ProductCreateReview({ draft, definitionText, manifest }: { draft: typeof emptyProductDraft; definitionText: string; manifest: DataRow | undefined }) {
  const definition = JSON.parse(definitionText) as Record<string, unknown>;
  const counts = [
    ['属性', requiredArray(definition.properties, '属性').length],
    ['功能', requiredArray(definition.functions, '功能').length],
    ['事件', requiredArray(definition.events, '事件').length],
  ] as const;
  return <div className="product-create-review">
    <dl className="definition-grid">
      <div><dt>产品</dt><dd>{draft.name}</dd></div>
      <div><dt>厂商 / 型号</dt><dd>{draft.manufacturer} / {draft.model}</dd></div>
      <div><dt>接入驱动</dt><dd>{manifest ? `${String(manifest.protocol)} · ${String(manifest.driverId)}` : 'MQTT / HTTP 标准主动上报'}</dd></div>
      <div><dt>产品版本</dt><dd>创建 V1 草稿，发布后不可修改</dd></div>
    </dl>
    <div className="profile-editor-summary">{counts.map(([label, count]) => <div key={label}><span>{label}</span><strong>{count}</strong></div>)}</div>
    <Notice>产品内同时保存物模型与接入配置。发布该版本后，同型号设备可直接选择它完成注册。</Notice>
  </div>;
}

function toEditableDefinition(product: DataRow): Record<string, unknown> {
  return {
    manufacturer: product.manufacturer,
    model: product.model,
    name: product.name,
    driverId: product.driverId,
    driverVersionRange: product.driverVersionRange,
    transportConfigSchema: parseEmbeddedObject(product.transportConfigSchema),
    deviceConfigSchema: parseEmbeddedObject(product.deviceConfigSchema),
    properties: Array.isArray(product.properties) ? product.properties : [],
    functions: Array.isArray(product.functions) ? product.functions : [],
    events: Array.isArray(product.events) ? product.events : [],
    widgetHints: product.widgetHints ? parseEmbeddedObject(product.widgetHints) : null,
    platformContractRange: product.platformContractRange ?? '1.x',
  };
}

function parseEmbeddedObject(value: unknown): Record<string, unknown> {
  if (value && typeof value === 'object' && !Array.isArray(value)) return value as Record<string, unknown>;
  if (typeof value !== 'string' || !value.trim()) return {};
  const parsed = JSON.parse(value) as unknown;
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) throw new Error('Profile 中包含无效的 JSON 对象');
  return parsed as Record<string, unknown>;
}

function stringifyObject(value: unknown, label: string): string {
  if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error(`${label}必须是 JSON 对象`);
  return JSON.stringify(value);
}

function requiredText(value: unknown, label: string): string {
  if (typeof value !== 'string' || !value.trim()) throw new Error(`${label}不能为空`);
  return value.trim();
}

function requiredArray(value: unknown, label: string): unknown[] {
  if (!Array.isArray(value)) throw new Error(`${label}必须是数组`);
  return value;
}

function modbusDefinitionTemplate(name: string): Record<string, unknown> {
  return {
    name,
    driverId: 'core.modbus-tcp',
    driverVersionRange: '1.x',
    transportConfigSchema: {
      type: 'object', required: ['host'], additionalProperties: false,
      properties: {
        host: { type: 'string', minLength: 1 }, port: { type: 'integer', minimum: 1, maximum: 65535, default: 502 },
        connectTimeoutMs: { type: 'integer', minimum: 100, maximum: 60000, default: 5000 },
        requestTimeoutMs: { type: 'integer', minimum: 100, maximum: 60000, default: 3000 },
      },
    },
    deviceConfigSchema: {
      type: 'object', additionalProperties: true,
      properties: {
        unitId: { type: 'integer', minimum: 0, maximum: 255, default: 1 },
        byteOrder: { enum: ['BigEndian', 'LittleEndian'], default: 'BigEndian' },
        wordOrder: { enum: ['BigEndian', 'LittleEndian'], default: 'BigEndian' },
        functionMappings: { type: 'object' },
      },
    },
    properties: [
      { pointId: 'door.output', name: '门禁开门输出', dataType: 'Boolean', accessMode: 'ReadWrite', samplingMode: 'Poll', samplingIntervalMilliseconds: 1000, qualityPolicy: 'accept', sensitivity: 'Internal', address: 'coil:0:boolean', length: 0 },
      { pointId: 'temperature', name: '温度', dataType: 'Decimal', accessMode: 'Read', unit: '℃', precision: 1, scale: 0.1, offset: 0, samplingMode: 'Poll', samplingIntervalMilliseconds: 5000, qualityPolicy: 'accept', sensitivity: 'Internal', address: 'holding:1:int16', length: 0 },
    ],
    events: [],
    functions: [{ functionId: 'door.open', name: '远程开门', inputSchema: '{}', riskLevel: 'High', mutualExclusionScope: 'device', timeoutMilliseconds: 5000, offlinePolicy: 'Reject', idempotent: true, retryable: true, successCriterion: 'StateConfirmed', readbackExpression: 'door.output == true' }],
    widgetHints: null,
    platformContractRange: '1.x',
  };
}

function ProductDetails({ product, versions, deviceCount }: { product: DataRow; versions: DataRow[]; deviceCount: number }) {
  const versionColumns: readonly TableColumn[] = [
    { key: 'version', label: '版本', render: (row) => `V${formatValue(row.version)}` },
    { key: 'status', label: '状态', render: (row) => <StatusText status={row.status} /> },
    { key: 'createdAt', label: '创建时间', render: (row) => formatDate(row.createdAt) },
    { key: 'publishedAt', label: '发布时间', render: (row) => formatDate(row.publishedAt) },
    { key: 'checksum', label: '校验和', render: (row) => <span className="mono-value">{formatValue(row.checksum)}</span> },
  ];
  return <div className="detail-stack">
    {product.status === 'Draft'
      ? <Notice tone="info">当前产品版本是可编辑草稿。请完成物模型与接入配置后再发布。</Notice>
      : <Notice tone="success">该产品版本已发布并锁定。修改点位、命令或驱动配置时，应创建新版本再逐步迁移设备。</Notice>}
    <section className="detail-section">
      <div className="section-heading"><div><h3>产品信息</h3><p className="muted">同厂商、同型号设备的稳定身份</p></div></div>
      <dl className="definition-grid">
        <div><dt>状态</dt><dd><StatusText status={product.status} /></dd></div>
        <div><dt>当前版本</dt><dd>V{formatValue(product.version)}</dd></div>
        <div><dt>已绑定设备</dt><dd>{deviceCount} 台</dd></div>
        <div><dt>厂商</dt><dd>{formatValue(product.manufacturer)}</dd></div>
        <div><dt>型号</dt><dd>{formatValue(product.model)}</dd></div>
        <div><dt>ProductKey</dt><dd className="mono-value">{formatValue(product.profileKey)}</dd></div>
      </dl>
    </section>
    <section className="detail-section">
      <div className="section-heading"><div><h3>物模型</h3><p className="muted">用属性、功能和事件描述设备能力</p></div></div>
      <ProductCapabilities product={product} />
    </section>
    <section className="detail-section">
      <div className="section-heading"><div><h3>接入配置</h3><p className="muted">规定设备使用的驱动，以及注册时需要的连接参数</p></div></div>
      <dl className="definition-grid">
        <div><dt>驱动</dt><dd>{formatValue(product.driverId)}</dd></div>
        <div><dt>驱动版本</dt><dd>{formatValue(product.driverVersionRange)}</dd></div>
        <div><dt>平台契约</dt><dd>{formatValue(product.platformContractRange)}</dd></div>
        <div><dt>传输配置项</dt><dd>{schemaFieldCount(product.transportConfigSchema)} 项</dd></div>
        <div><dt>设备配置项</dt><dd>{schemaFieldCount(product.deviceConfigSchema)} 项</dd></div>
        <div><dt>修订号</dt><dd>{formatValue(product.revision)}</dd></div>
      </dl>
    </section>
    <section className="detail-section">
      <div className="section-heading"><div><h3>版本记录</h3><p className="muted">已发布版本保持不变，设备可追溯到实际使用的定义</p></div></div>
      <DataTable rows={versions} columns={versionColumns} empty="暂无产品版本" />
    </section>
  </div>;
}

function ProductCapabilities({ product }: { product: DataRow }) {
  const [tab, setTab] = useState<'properties' | 'functions' | 'events'>('properties');
  const [search, setSearch] = useState('');
  const definitions = (Array.isArray(product[tab]) ? product[tab] : []) as DataRow[];
  const rows = useFilteredRows(definitions, search, ['name', 'pointId', 'functionId', 'eventType', 'unit', 'dataType']);
  const names: Record<string, string> = { Boolean: '布尔', Integer: '整数', Decimal: '数值', String: '文本', Enumeration: '枚举', Timestamp: '时间', Object: '对象', Read: '只读', Write: '只写', ReadWrite: '读写', Low: '低风险', Medium: '中风险', High: '高风险', Critical: '极高风险' };
  const label = (value: unknown) => names[String(value)] ?? formatValue(value);
  const columns: TableColumn[] = [
    { key: 'name', label: '名称', width: '30%', render: row => <CompactText value={formatValue(row.name)} /> },
    { key: '__identifier', label: '标识', width: '24%', render: row => String(row.pointId ?? row.functionId ?? row.eventType) },
    ...(tab === 'properties' ? [
      { key: 'dataType', label: '数据类型', render: (row: DataRow) => label(row.dataType) },
      { key: 'accessMode', label: '读写', render: (row: DataRow) => label(row.accessMode) },
      { key: 'unit', label: '单位' },
    ] : tab === 'functions' ? [
      { key: 'riskLevel', label: '风险', render: (row: DataRow) => label(row.riskLevel) },
      { key: 'inputSchema', label: '输入 Schema', render: (row: DataRow) => <CompactText value={formatValue(row.inputSchema)} /> },
    ] : [
      { key: 'sensitivity', label: '敏感级别' },
      { key: 'payloadSchema', label: 'Payload Schema', render: (row: DataRow) => <CompactText value={formatValue(row.payloadSchema)} /> },
    ]),
  ];
  return <div>
    <div className="section-tabs" role="tablist" aria-label="物模型能力">
      {([['properties', '属性'], ['functions', '功能'], ['events', '事件']] as const).map(([key, title]) => <button type="button" key={key} role="tab" aria-selected={tab === key} data-active={tab === key} onClick={() => { setTab(key); setSearch(''); }}>{title} {Array.isArray(product[key]) ? product[key].length : 0}</button>)}
    </div>
    <TableToolbar search={search} onSearch={setSearch} placeholder="搜索物模型名称或标识" />
    <DataTable key={`${tab}-${search}`} rows={rows} rowKey={tab === 'properties' ? 'pointId' : tab === 'functions' ? 'functionId' : 'eventType'} columns={columns} empty="没有匹配的定义" />
  </div>;
}

function groupProductVersions(rows: DataRow[]): Map<string, DataRow[]> {
  const grouped = new Map<string, DataRow[]>();
  rows.forEach((row) => {
    const key = String(row.profileKey ?? row.id);
    const current = grouped.get(key) ?? [];
    current.push(row);
    grouped.set(key, current);
  });
  grouped.forEach((versions) => versions.sort((left, right) => {
    const versionOrder = Number(right.version ?? 0) - Number(left.version ?? 0);
    if (versionOrder !== 0) return versionOrder;
    return new Date(String(right.createdAt ?? 0)).getTime() - new Date(String(left.createdAt ?? 0)).getTime();
  }));
  return grouped;
}

function countDevicesByProduct(devices: DataRow[], versions: DataRow[]): Map<string, number> {
  const productKeyByVersionId = new Map(versions.map((version) => [String(version.id), String(version.profileKey ?? version.id)]));
  const counts = new Map<string, number>();
  devices.forEach((device) => {
    const key = productKeyByVersionId.get(String(device.productProfileId));
    if (key) counts.set(key, (counts.get(key) ?? 0) + 1);
  });
  return counts;
}

function capabilityCount(product: DataRow): number {
  return ['properties', 'functions', 'events']
    .reduce((total, key) => total + (Array.isArray(product[key]) ? product[key].length : 0), 0);
}

function capabilitySummary(product: DataRow) {
  const properties = arrayLength(product.properties);
  const events = arrayLength(product.events);
  const functions = arrayLength(product.functions);
  return <span className="device-scope-picker__device"><strong>{properties} 属性</strong><small>{functions} 功能 · {events} 事件</small></span>;
}

function arrayLength(value: unknown): number {
  return Array.isArray(value) ? value.length : 0;
}

function schemaFieldCount(value: unknown): number {
  try {
    const schema = parseEmbeddedObject(value);
    return schema.properties && typeof schema.properties === 'object' && !Array.isArray(schema.properties)
      ? Object.keys(schema.properties as Record<string, unknown>).length
      : 0;
  } catch {
    return 0;
  }
}
