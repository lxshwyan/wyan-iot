import { useMemo, useState, type ChangeEvent } from 'react';
import {
  Building2,
  Database,
  Download,
  FileCheck2,
  HardDrive,
  MapPin,
  Pencil,
  Plus,
  RefreshCw,
  Server,
  Trash2,
  Unlink,
  Upload,
  Warehouse,
} from 'lucide-react';
import { Button, Card } from '@iot-platform/ui';
import { ApiError } from '@iot-platform/api-client';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import {
  assetPath,
  buildAssetTree,
  rackOccupiedUnits,
  type AssetKind,
  type AssetTreeNode,
} from '../components/AssetTree';
import {
  DataTable,
  EmptyState,
  FormField,
  LoadingTable,
  MetricCard,
  Modal,
  Notice,
  PageHeader,
  StatusText,
  SubmitForm,
  formatDate,
  type TableColumn,
} from '../components/ProductUI';

interface AssetNode extends DataRow {
  id: string;
  tenantId: string;
  parentId: string | null;
  kind: AssetKind;
  code: string;
  name: string;
  description: string | null;
  rackUnits: number | null;
  createdAt: string;
  updatedAt: string;
  revision: number;
}

interface AssetPlacement extends DataRow {
  tenantId: string;
  deviceId: string;
  deviceName: string | null;
  deviceExternalId: string | null;
  nodeId: string;
  startUnit: number | null;
  unitHeight: number | null;
  createdAt: string;
  updatedAt: string;
  revision: number;
}

interface AssetCatalogue {
  tenantId: string;
  revision: number;
  nodes: AssetNode[];
  placements: AssetPlacement[];
  summary: { sites: number; rooms: number; racks: number; placedDevices: number; unplacedDevices: number };
}

interface AssetImportPlan extends DataRow {
  id: string;
  status: 'Prepared' | 'Completed';
  expectedCatalogueRevision: number;
  nodes: { action: 'Create' | 'Preserve'; node: AssetNode }[];
  placements: { action: 'Create' | 'Preserve'; deviceExternalId: string; placement: AssetPlacement }[];
  createNodeCount: number;
  preserveNodeCount: number;
  createPlacementCount: number;
  preservePlacementCount: number;
  createdAt: string;
  expiresAt: string;
  completedAt: string | null;
}

interface NodeEditorState {
  mode: 'create' | 'edit';
  kind: AssetKind;
  parent: AssetNode | null;
}

interface AssetImportIssue {
  section: string;
  row: number;
  field: string;
  errorCode: string;
  message: string;
}

const emptyNodeDraft = { code: '', name: '', description: '', rackUnits: '42' };

export function AssetsPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const catalogue = useApiQuery<AssetCatalogue>(
    (signal) => platform.api.request(`/api/v1/assets/catalogue?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId],
    Boolean(tenantId),
  );
  const devices = useApiQuery<DataRow[]>(async (signal) => {
    return platform.api.requestAll<DataRow>(
      `/api/v1/devices/?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal },
    );
  }, [platform.api, tenantId], Boolean(tenantId));
  const imports = useApiQuery<AssetImportPlan[]>(
    (signal) => platform.api.request(`/api/v1/assets/imports?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId],
    Boolean(tenantId),
  );
  const [selectedId, setSelectedId] = useState('');
  const [nodeEditor, setNodeEditor] = useState<NodeEditorState | null>(null);
  const [nodeDraft, setNodeDraft] = useState(emptyNodeDraft);
  const [placementOpen, setPlacementOpen] = useState(false);
  const [placementDraft, setPlacementDraft] = useState({ deviceId: '', nodeId: '', startUnit: '1', unitHeight: '1' });
  const [importOpen, setImportOpen] = useState(false);
  const [importPayload, setImportPayload] = useState('');
  const [importPlan, setImportPlan] = useState<AssetImportPlan | null>(null);
  const [importIssues, setImportIssues] = useState<AssetImportIssue[]>([]);
  const [deleteTarget, setDeleteTarget] = useState<AssetNode | null>(null);
  const [detachTarget, setDetachTarget] = useState<AssetPlacement | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const tree = useMemo(() => buildAssetTree(catalogue.data?.nodes ?? []), [catalogue.data?.nodes]);
  const selected = catalogue.data?.nodes.find((node) => node.id === selectedId) ?? null;
  const selectedPlacements = useMemo(
    () => (catalogue.data?.placements ?? []).filter((item) => item.nodeId === selectedId),
    [catalogue.data?.placements, selectedId],
  );
  const children = useMemo(
    () => (catalogue.data?.nodes ?? []).filter((item) => item.parentId === selectedId),
    [catalogue.data?.nodes, selectedId],
  );
  const placedDeviceIds = useMemo(
    () => new Set((catalogue.data?.placements ?? []).map((item) => item.deviceId)),
    [catalogue.data?.placements],
  );
  const selectedPlacementNode = catalogue.data?.nodes.find((item) => item.id === placementDraft.nodeId) ?? null;

  function refreshAll() {
    catalogue.reload();
    devices.reload();
    imports.reload();
  }

  function openCreate(parent: AssetNode | null) {
    const kind: AssetKind = parent?.kind === 'Site' ? 'Room' : parent?.kind === 'Room' ? 'Rack' : 'Site';
    setNodeDraft({ ...emptyNodeDraft, rackUnits: kind === 'Rack' ? '42' : '' });
    setNodeEditor({ mode: 'create', kind, parent });
    setError(null);
  }

  function openEdit(node: AssetNode) {
    setNodeDraft({
      code: node.code,
      name: node.name,
      description: node.description ?? '',
      rackUnits: node.rackUnits === null ? '' : String(node.rackUnits),
    });
    setNodeEditor({ mode: 'edit', kind: node.kind, parent: node.parentId ? catalogue.data?.nodes.find((item) => item.id === node.parentId) ?? null : null });
    setError(null);
  }

  async function saveNode() {
    if (!nodeEditor || !catalogue.data) return;
    if (!nodeDraft.code.trim() || !nodeDraft.name.trim()) {
      setError('请填写资产编码和名称。');
      return;
    }
    setSubmitting(true); setError(null);
    try {
      const body = {
        tenantId,
        expectedCatalogueRevision: catalogue.data.revision,
        parentId: nodeEditor.parent?.id ?? null,
        code: nodeDraft.code.trim(),
        name: nodeDraft.name.trim(),
        description: nodeDraft.description.trim() || null,
        rackUnits: nodeEditor.kind === 'Rack' ? Number(nodeDraft.rackUnits) : null,
      };
      const saved = nodeEditor.mode === 'create'
        ? await platform.api.request<AssetNode>('/api/v1/assets/nodes', {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ ...body, kind: nodeEditor.kind }),
        })
        : await platform.api.request<AssetNode>(`/api/v1/assets/nodes/${encodeURIComponent(selectedId)}`, {
          method: 'PUT', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ ...body, expectedNodeRevision: selected?.revision }),
        });
      setSelectedId(saved.id);
      setNodeEditor(null);
      catalogue.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '资产保存失败'); }
    finally { setSubmitting(false); }
  }

  async function deleteNode() {
    if (!deleteTarget || !catalogue.data) return;
    setSubmitting(true); setError(null);
    try {
      const query = new URLSearchParams({
        tenantId,
        expectedNodeRevision: String(deleteTarget.revision),
        expectedCatalogueRevision: String(catalogue.data.revision),
      });
      await platform.api.request(`/api/v1/assets/nodes/${encodeURIComponent(deleteTarget.id)}?${query}`, { method: 'DELETE' });
      setDeleteTarget(null); setSelectedId(''); catalogue.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '资产删除失败'); }
    finally { setSubmitting(false); }
  }

  function openPlacement(node = selected) {
    const firstDevice = (devices.data ?? []).find((device) => !placedDeviceIds.has(String(device.id))) ?? devices.data?.[0];
    setPlacementDraft({
      deviceId: String(firstDevice?.id ?? ''),
      nodeId: node?.id ?? catalogue.data?.nodes[0]?.id ?? '',
      startUnit: '1',
      unitHeight: '1',
    });
    setPlacementOpen(true);
    setError(null);
  }

  async function savePlacement() {
    if (!catalogue.data || !placementDraft.deviceId || !placementDraft.nodeId) {
      setError('请选择设备和物理位置。');
      return;
    }
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/assets/devices/${encodeURIComponent(placementDraft.deviceId)}/placement`, {
        method: 'PUT', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          tenantId,
          expectedCatalogueRevision: catalogue.data.revision,
          nodeId: placementDraft.nodeId,
          startUnit: selectedPlacementNode?.kind === 'Rack' ? Number(placementDraft.startUnit) : null,
          unitHeight: selectedPlacementNode?.kind === 'Rack' ? Number(placementDraft.unitHeight) : null,
        }),
      });
      setPlacementOpen(false); catalogue.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '设备位置保存失败'); }
    finally { setSubmitting(false); }
  }

  async function detachPlacement() {
    if (!detachTarget || !catalogue.data) return;
    setSubmitting(true); setError(null);
    try {
      const query = new URLSearchParams({
        tenantId,
        expectedPlacementRevision: String(detachTarget.revision),
        expectedCatalogueRevision: String(catalogue.data.revision),
      });
      await platform.api.request(
        `/api/v1/assets/devices/${encodeURIComponent(detachTarget.deviceId)}/placement?${query}`,
        { method: 'DELETE' },
      );
      setDetachTarget(null); catalogue.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '设备位置解绑失败'); }
    finally { setSubmitting(false); }
  }

  function openImport() {
    setImportPayload(createImportTemplate());
    setImportPlan(null);
    setImportIssues([]);
    setImportOpen(true);
    setError(null);
  }

  async function readImportFile(event: ChangeEvent<HTMLInputElement>) {
    const file = event.target.files?.[0];
    if (!file) return;
    setImportPayload(await file.text());
    setImportPlan(null);
    setImportIssues([]);
    setError(null);
  }

  async function previewImport() {
    setSubmitting(true); setError(null); setImportIssues([]);
    try {
      const parsed = JSON.parse(importPayload) as DataRow;
      const plan = await platform.api.request<AssetImportPlan>('/api/v1/assets/imports/preview', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ ...parsed, tenantId }),
      });
      setImportPlan(plan);
      imports.reload();
    } catch (reason) {
      if (reason instanceof ApiError && reason.problem.issues) setImportIssues(reason.problem.issues);
      setError(reason instanceof Error ? reason.message : '导入预检失败');
    }
    finally { setSubmitting(false); }
  }

  async function commitImport() {
    if (!importPlan) return;
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(
        `/api/v1/assets/imports/${encodeURIComponent(importPlan.id)}/commit?tenantId=${encodeURIComponent(tenantId)}`,
        { method: 'POST' },
      );
      setImportOpen(false); setImportPlan(null); refreshAll();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '导入提交失败'); }
    finally { setSubmitting(false); }
  }

  function downloadTemplate() {
    const url = URL.createObjectURL(new Blob([createImportTemplate()], { type: 'application/json' }));
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = 'idc-assets-template.json';
    anchor.click();
    URL.revokeObjectURL(url);
  }

  const placementColumns: readonly TableColumn<AssetPlacement>[] = [
    { key: 'deviceName', label: '设备', width: '28%', render: (row) => <span><strong>{row.deviceName ?? '未知设备'}</strong><small className="table-subline">{row.deviceExternalId ?? row.deviceId}</small></span> },
    { key: 'startUnit', label: 'U 位', width: '16%', render: (row) => row.startUnit === null ? '空间级绑定' : `U${row.startUnit}–U${row.startUnit + (row.unitHeight ?? 1) - 1}` },
    { key: 'unitHeight', label: '高度', width: '12%', render: (row) => row.unitHeight === null ? '暂无' : `${row.unitHeight}U` },
    { key: 'updatedAt', label: '更新时间', width: '24%', render: (row) => formatDate(row.updatedAt) },
    { key: 'actions', label: '操作', width: '12%', render: (row) => <Button variant="ghost" size="small" onClick={() => setDetachTarget(row)}><Unlink />解绑</Button> },
  ];
  const importColumns: readonly TableColumn<AssetImportPlan>[] = [
    { key: 'createdAt', label: '预检时间', width: '27%', render: (row) => formatDate(row.createdAt) },
    { key: 'status', label: '状态', width: '16%', render: (row) => <StatusText status={row.status} /> },
    { key: 'nodes', label: '节点', width: '17%', render: (row) => `${row.createNodeCount} 新增 / ${row.preserveNodeCount} 保留` },
    { key: 'placements', label: '设备位置', width: '20%', render: (row) => `${row.createPlacementCount} 新增 / ${row.preservePlacementCount} 保留` },
    { key: 'expiresAt', label: '有效期', width: '20%', render: (row) => row.status === 'Completed' ? formatDate(row.completedAt) : formatDate(row.expiresAt) },
  ];

  return (
    <>
      <PageHeader title="IDC 资产" description="园区、机房、机柜、U 位和设备物理位置" actions={<><Button variant="secondary" onClick={openImport}><Upload />批量导入</Button><Button onClick={() => openCreate(null)}><Plus />新建园区</Button></>} />
      <div className="summary-grid">
        <MetricCard label="园区" value={catalogue.data?.summary.sites ?? 0} note="物理根节点" icon={<Building2 />} />
        <MetricCard label="机房" value={catalogue.data?.summary.rooms ?? 0} note="园区下空间" icon={<Warehouse />} />
        <MetricCard label="机柜" value={catalogue.data?.summary.racks ?? 0} note="带容量与 U 位" icon={<Server />} />
        <MetricCard label="已定位设备" value={catalogue.data?.summary.placedDevices ?? 0} note="唯一物理位置" tone="healthy" icon={<MapPin />} />
        <MetricCard label="待定位设备" value={catalogue.data?.summary.unplacedDevices ?? 0} note="尚未纳入资产" tone={(catalogue.data?.summary.unplacedDevices ?? 0) > 0 ? 'warning' : 'neutral'} icon={<HardDrive />} />
      </div>

      <LoadingTable loading={catalogue.loading} error={catalogue.error} onRetry={catalogue.reload}>
        <div className="asset-workbench">
          <Card className="asset-tree-panel">
            <header className="asset-panel-header"><div><strong>资产目录</strong><small>修订 {catalogue.data?.revision ?? 0}</small></div><Button variant="ghost" size="icon" onClick={refreshAll} aria-label="刷新资产目录"><RefreshCw /></Button></header>
            <button type="button" className="asset-tree-overview" data-active={!selectedId} onClick={() => setSelectedId('')}><Database /><span><strong>目录总览</strong><small>导入记录与待定位设备</small></span></button>
            <div className="asset-tree" role="tree" aria-label="IDC 资产目录">
              {tree.length ? tree.map((item) => <AssetTreeItem key={item.node.id} item={item} depth={0} selectedId={selectedId} onSelect={setSelectedId} />) : <EmptyState label="尚未建立资产目录" detail="先创建园区，再逐级添加机房和机柜。" action={<Button size="small" onClick={() => openCreate(null)}><Plus />新建园区</Button>} />}
            </div>
          </Card>

          <Card className="asset-detail-panel">
            {selected ? <>
              <header className="asset-detail-header">
                <div><span className="asset-kind-label">{kindLabel(selected.kind)}</span><h2>{selected.name}</h2><p>{assetPath(selected, catalogue.data?.nodes ?? [])}</p></div>
                <div className="asset-detail-actions">
                  {selected.kind !== 'Rack' ? <Button size="small" onClick={() => openCreate(selected)}><Plus />添加{selected.kind === 'Site' ? '机房' : '机柜'}</Button> : null}
                  <Button variant="secondary" size="small" onClick={() => openPlacement()}><MapPin />绑定设备</Button>
                  <Button variant="ghost" size="icon" onClick={() => openEdit(selected)} aria-label="编辑资产"><Pencil /></Button>
                  <Button variant="ghost" size="icon" onClick={() => { setDeleteTarget(selected); setError(null); }} aria-label="删除资产"><Trash2 /></Button>
                </div>
              </header>
              <div className="asset-definition-grid">
                <div><span>资产编码</span><strong className="mono-value">{selected.code}</strong></div>
                <div><span>节点类型</span><strong>{kindLabel(selected.kind)}</strong></div>
                <div><span>直接子项</span><strong>{children.length}</strong></div>
                <div><span>直接设备</span><strong>{selectedPlacements.length}</strong></div>
                {selected.kind === 'Rack' ? <div><span>机柜容量</span><strong>{selected.rackUnits}U</strong></div> : null}
                {selected.kind === 'Rack' ? <div><span>U 位占用</span><strong>{rackOccupiedUnits(selected.id, selectedPlacements)}U / {selected.rackUnits}U</strong></div> : null}
              </div>
              {selected.description ? <p className="asset-description">{selected.description}</p> : null}
              {selected.kind === 'Rack' ? <RackElevation node={selected} placements={selectedPlacements} /> : children.length ? <section className="asset-child-section"><h3>下级资产</h3><div className="asset-child-grid">{children.map((child) => <button type="button" key={child.id} onClick={() => setSelectedId(child.id)}>{kindIcon(child.kind)}<span><strong>{child.name}</strong><small>{child.code}</small></span></button>)}</div></section> : null}
              <section className="asset-device-section"><div className="asset-section-heading"><div><h3>设备位置</h3><small>设备只允许绑定一个物理位置，机柜内还会校验连续 U 位。</small></div><Button variant="secondary" size="small" onClick={() => openPlacement()}><Plus />绑定设备</Button></div><DataTable rows={selectedPlacements} columns={placementColumns} rowKey="deviceId" empty="当前节点暂无设备" /></section>
            </> : <AssetOverview devices={devices.data ?? []} placements={catalogue.data?.placements ?? []} imports={imports.data ?? []} importColumns={importColumns} onImport={openImport} onSelectNode={setSelectedId} nodes={catalogue.data?.nodes ?? []} />}
          </Card>
        </div>
      </LoadingTable>

      <Modal open={Boolean(nodeEditor)} title={nodeEditor?.mode === 'edit' ? `编辑${kindLabel(nodeEditor.kind)}` : `新建${kindLabel(nodeEditor?.kind ?? 'Site')}`} description={nodeEditor?.parent ? `上级位置：${assetPath(nodeEditor.parent, catalogue.data?.nodes ?? [])}` : '园区是 IDC 物理资产目录的根节点。'} onClose={() => setNodeEditor(null)} footer={<><Button variant="secondary" onClick={() => setNodeEditor(null)}>取消</Button><Button onClick={() => void saveNode()} disabled={submitting}>{submitting ? '保存中' : '保存资产'}</Button></>}>
        <SubmitForm onSubmit={saveNode}>
          <FormField label="资产编码" hint="用于批量导入和跨系统映射，保存后仍可按修订更新"><input value={nodeDraft.code} onChange={(event) => setNodeDraft({ ...nodeDraft, code: event.target.value })} placeholder="例如 RACK-A01" /></FormField>
          <FormField label="资产名称"><input value={nodeDraft.name} onChange={(event) => setNodeDraft({ ...nodeDraft, name: event.target.value })} placeholder={`输入${kindLabel(nodeEditor?.kind ?? 'Site')}名称`} /></FormField>
          {nodeEditor?.kind === 'Rack' ? <FormField label="机柜容量"><select value={nodeDraft.rackUnits} onChange={(event) => setNodeDraft({ ...nodeDraft, rackUnits: event.target.value })}>{[18, 22, 27, 32, 37, 42, 45, 47, 52].map((unit) => <option key={unit} value={unit}>{unit}U</option>)}</select></FormField> : null}
          <FormField label="说明" wide><textarea value={nodeDraft.description} onChange={(event) => setNodeDraft({ ...nodeDraft, description: event.target.value })} rows={3} placeholder="可选：楼层、区域、承重或现场说明" /></FormField>
        </SubmitForm>
        {error ? <Notice tone="danger">{error}</Notice> : null}
      </Modal>

      <Modal open={placementOpen} title="绑定设备位置" description="系统会自动检查设备唯一位置、机柜容量和 U 位冲突。" onClose={() => setPlacementOpen(false)} footer={<><Button variant="secondary" onClick={() => setPlacementOpen(false)}>取消</Button><Button onClick={() => void savePlacement()} disabled={submitting || !placementDraft.deviceId || !placementDraft.nodeId}>{submitting ? '保存中' : '保存位置'}</Button></>}>
        <SubmitForm onSubmit={savePlacement}>
          <FormField label="设备" wide><select value={placementDraft.deviceId} onChange={(event) => setPlacementDraft({ ...placementDraft, deviceId: event.target.value })}><option value="">选择设备</option>{(devices.data ?? []).map((device) => <option key={String(device.id)} value={String(device.id)}>{String(device.name)} · {String(device.externalId)}{placedDeviceIds.has(String(device.id)) ? '（已定位，将调整）' : ''}</option>)}</select></FormField>
          <FormField label="物理位置" wide><select value={placementDraft.nodeId} onChange={(event) => setPlacementDraft({ ...placementDraft, nodeId: event.target.value })}><option value="">选择园区、机房或机柜</option>{(catalogue.data?.nodes ?? []).map((node) => <option key={node.id} value={node.id}>{assetPath(node, catalogue.data?.nodes ?? [])}</option>)}</select></FormField>
          {selectedPlacementNode?.kind === 'Rack' ? <><FormField label="起始 U 位"><input type="number" min="1" max={selectedPlacementNode.rackUnits ?? 60} value={placementDraft.startUnit} onChange={(event) => setPlacementDraft({ ...placementDraft, startUnit: event.target.value })} /></FormField><FormField label="设备高度"><input type="number" min="1" max={selectedPlacementNode.rackUnits ?? 60} value={placementDraft.unitHeight} onChange={(event) => setPlacementDraft({ ...placementDraft, unitHeight: event.target.value })} /></FormField></> : <Notice tone="info">绑定园区或机房用于不占机柜 U 位的空调、配电、消防和环境设备。</Notice>}
        </SubmitForm>
        {error ? <Notice tone="danger">{error}</Notice> : null}
      </Modal>

      <Modal open={importOpen} title="批量导入 IDC 资产" description="先完整预检，再以一个目录修订原子提交；预检结果 30 分钟内有效。" onClose={() => setImportOpen(false)} wide footer={importPlan ? <><Button variant="secondary" onClick={() => setImportPlan(null)}>返回修改</Button><Button onClick={() => void commitImport()} disabled={submitting}>{submitting ? '提交中' : '确认导入'}</Button></> : <><Button variant="secondary" onClick={downloadTemplate}><Download />下载模板</Button><Button onClick={() => void previewImport()} disabled={submitting || !importPayload.trim()}>{submitting ? '预检中' : '开始预检'}</Button></>}>
        {importPlan ? <ImportPreview plan={importPlan} /> : <div className="asset-import-editor"><div className="asset-import-toolbar"><label className="ui-button ui-button--secondary ui-button--small"><Upload />选择 JSON 文件<input type="file" accept="application/json,.json" onChange={(event) => void readImportFile(event)} /></label><span>节点可任意排序，父子关系按业务编码解析。</span></div><textarea className="json-editor" value={importPayload} onChange={(event) => { setImportPayload(event.target.value); setImportIssues([]); }} spellCheck={false} aria-label="资产导入 JSON" />{importIssues.length ? <ImportIssues issues={importIssues} /> : null}</div>}
        {error ? <Notice tone="danger">{error}</Notice> : null}
      </Modal>

      <Modal open={Boolean(deleteTarget)} title="删除资产节点" description="只有没有子节点和设备绑定的空节点才允许删除。" onClose={() => setDeleteTarget(null)} footer={<><Button variant="secondary" onClick={() => setDeleteTarget(null)}>取消</Button><Button variant="danger" onClick={() => void deleteNode()} disabled={submitting}>{submitting ? '删除中' : '确认删除'}</Button></>}><Notice tone="warning">即将删除“{deleteTarget?.name}”。该操作会写入审计日志。</Notice>{error ? <Notice tone="danger">{error}</Notice> : null}</Modal>
      <Modal open={Boolean(detachTarget)} title="解绑设备位置" description="只移除物理位置，不会删除设备或历史数据。" onClose={() => setDetachTarget(null)} footer={<><Button variant="secondary" onClick={() => setDetachTarget(null)}>取消</Button><Button variant="danger" onClick={() => void detachPlacement()} disabled={submitting}>{submitting ? '处理中' : '确认解绑'}</Button></>}><Notice tone="warning">设备“{detachTarget?.deviceName ?? detachTarget?.deviceExternalId}”将回到待定位列表。</Notice>{error ? <Notice tone="danger">{error}</Notice> : null}</Modal>
    </>
  );
}

function AssetTreeItem({ item, depth, selectedId, onSelect }: {
  item: AssetTreeNode<AssetNode>; depth: number; selectedId: string; onSelect: (id: string) => void;
}) {
  return <div role="none"><button type="button" role="treeitem" aria-selected={selectedId === item.node.id} className="asset-tree-item" data-active={selectedId === item.node.id} style={{ paddingInlineStart: `${0.7 + depth * 1.05}rem` }} onClick={() => onSelect(item.node.id)}>{kindIcon(item.node.kind)}<span><strong>{item.node.name}</strong><small>{item.node.code}{item.node.kind === 'Rack' ? ` · ${item.node.rackUnits}U` : ''}</small></span></button>{item.children.map((child) => <AssetTreeItem key={child.node.id} item={child} depth={depth + 1} selectedId={selectedId} onSelect={onSelect} />)}</div>;
}

function AssetOverview({ devices, placements, imports, importColumns, onImport, onSelectNode, nodes }: {
  devices: DataRow[];
  placements: AssetPlacement[];
  imports: AssetImportPlan[];
  importColumns: readonly TableColumn<AssetImportPlan>[];
  onImport: () => void;
  onSelectNode: (id: string) => void;
  nodes: AssetNode[];
}) {
  const placed = new Set(placements.map((item) => item.deviceId));
  const unplaced = devices.filter((device) => !placed.has(String(device.id)));
  return <div className="asset-overview"><header className="asset-detail-header"><div><span className="asset-kind-label">目录总览</span><h2>IDC 物理资产</h2><p>设备分组用于运营范围；这里维护真实空间、容量和唯一位置。</p></div><Button onClick={onImport}><Upload />批量导入</Button></header><section className="asset-overview-section"><div className="asset-section-heading"><div><h3>待定位设备</h3><small>注册完成但尚未绑定园区、机房或机柜的设备。</small></div></div>{unplaced.length ? <div className="asset-unplaced-list">{unplaced.slice(0, 12).map((device) => <div key={String(device.id)}><HardDrive /><span><strong>{String(device.name)}</strong><small>{String(device.externalId)}</small></span></div>)}</div> : <EmptyState label="全部设备已定位" detail="当前没有遗漏物理位置的设备。" />}</section><section className="asset-overview-section"><div className="asset-section-heading"><div><h3>最近导入</h3><small>预检不写入目录；只有完成状态代表已原子提交。</small></div></div><DataTable rows={imports.slice(0, 8)} columns={importColumns} empty="暂无资产导入记录" /></section>{nodes.length ? <section className="asset-overview-section"><div className="asset-section-heading"><div><h3>园区入口</h3><small>从园区进入机房和机柜层级。</small></div></div><div className="asset-child-grid">{nodes.filter((node) => node.kind === 'Site').map((node) => <button type="button" key={node.id} onClick={() => onSelectNode(node.id)}><Building2 /><span><strong>{node.name}</strong><small>{node.code}</small></span></button>)}</div></section> : null}</div>;
}

function RackElevation({ node, placements }: { node: AssetNode; placements: AssetPlacement[] }) {
  const units = Array.from({ length: node.rackUnits ?? 0 }, (_, index) => (node.rackUnits ?? 0) - index);
  return <section className="rack-section"><div className="asset-section-heading"><div><h3>机柜正视图</h3><small>U 位从下向上编号，连续占用由服务端校验。</small></div><span className="rack-usage">{rackOccupiedUnits(node.id, placements)} / {node.rackUnits}U</span></div><div className="rack-elevation">{units.map((unit) => { const placement = placements.find((item) => item.startUnit !== null && item.unitHeight !== null && unit >= item.startUnit && unit < item.startUnit + item.unitHeight); const labelUnit = placement && unit === (placement.startUnit ?? 0) + (placement.unitHeight ?? 1) - 1; return <div key={unit} className="rack-unit" data-occupied={Boolean(placement)}><span>U{unit}</span><div>{labelUnit ? <><strong>{placement.deviceName ?? placement.deviceExternalId}</strong><small>{placement.unitHeight}U · {placement.deviceExternalId}</small></> : null}</div></div>; })}</div></section>;
}

function ImportPreview({ plan }: { plan: AssetImportPlan }) {
  return <div className="asset-import-preview"><div className="asset-import-summary"><div><span>新增节点</span><strong>{plan.createNodeCount}</strong></div><div><span>保留节点</span><strong>{plan.preserveNodeCount}</strong></div><div><span>新增位置</span><strong>{plan.createPlacementCount}</strong></div><div><span>保留位置</span><strong>{plan.preservePlacementCount}</strong></div></div><Notice tone="success"><FileCheck2 />预检通过。提交时会再次校验目录修订、设备状态和全部 U 位。</Notice><div className="asset-import-changes"><section><h3>资产节点</h3>{plan.nodes.map((item) => <div key={item.node.id}><StatusText status={item.action} /><span><strong>{item.node.name}</strong><small>{kindLabel(item.node.kind)} · {item.node.code}</small></span></div>)}</section><section><h3>设备位置</h3>{plan.placements.length ? plan.placements.map((item) => <div key={item.placement.deviceId}><StatusText status={item.action} /><span><strong>{item.deviceExternalId}</strong><small>{item.placement.startUnit === null ? '空间级绑定' : `U${item.placement.startUnit} · ${item.placement.unitHeight}U`}</small></span></div>) : <EmptyState label="本次不调整设备位置" />}</section></div></div>;
}

function ImportIssues({ issues }: { issues: AssetImportIssue[] }) {
  return <section className="asset-import-issues"><header><strong>需要修正 {issues.length} 个问题</strong><span>未写入任何资产数据</span></header>{issues.map((issue, index) => <div key={`${issue.section}-${issue.row}-${issue.field}-${index}`}><span>{issue.section === 'nodes' ? '节点' : '设备位置'}第 {issue.row} 行 · {issue.field}</span><strong>{issue.message}</strong><code>{issue.errorCode}</code></div>)}</section>;
}

function kindIcon(kind: AssetKind) {
  return kind === 'Site' ? <Building2 /> : kind === 'Room' ? <Warehouse /> : <Server />;
}

function kindLabel(kind: AssetKind) {
  return kind === 'Site' ? '园区' : kind === 'Room' ? '机房' : '机柜';
}

function createImportTemplate() {
  return JSON.stringify({
    schemaVersion: '1.0',
    nodes: [
      { kind: 'Site', code: 'SITE-A', name: 'A 园区', parentCode: null, description: null, rackUnits: null },
      { kind: 'Room', code: 'ROOM-101', name: '101 机房', parentCode: 'SITE-A', description: null, rackUnits: null },
      { kind: 'Rack', code: 'RACK-A01', name: 'A01 机柜', parentCode: 'ROOM-101', description: null, rackUnits: 42 },
    ],
    placements: [],
  }, null, 2);
}
