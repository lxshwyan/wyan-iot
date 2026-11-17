import { SearchableSelect } from '../components/SearchableSelect';
import { flattenDeviceGroups } from '../components/device-scope';
import { useEffect, useRef, useState, type CSSProperties } from 'react';
import { ArrowDown, ArrowLeft, ArrowUp, Copy, Download, Maximize2, Plus, Save, Settings2, Trash2, Upload } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { useEditorGuard } from '../app/useEditorGuard';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { SavedComparisonWidget } from '../components/SavedComparisonWidget';
import { allDocumentReferences } from '../app/document-data';
import { EditableVisualizationGrid } from '../components/EditableVisualizationGrid';
import { BoundTelemetryWidget } from '../components/BoundTelemetryWidget';
import { DashboardBindingEditor } from '../components/DashboardBindingEditor';
import { DeviceControlWidget } from '../components/DeviceControlWidget';
import { DeviceMapPanel } from '../components/DeviceMapPanel';
import { downloadJson } from '../components/export-data';
import { ConfirmAction, DataTable, EmptyState, FormField, LoadingTable, MetricCard, Notice, PageHeader, StatusText, formatDate } from '../components/ProductUI';
import { createVisualizationWidgets, packWidgets, placeWidget, parseVisualizationImport, visualizationStyles, visualizationWidgets, type Visualization, type VisualizationWidget } from '../components/visualization-layout';

interface BoardData { total: number; online: number; offline: number; unknown: number; activeAlarms: number | null; devices: DataRow[]; alarms: DataRow[] | null; capturedAt: string; alarmAccess: boolean; invalidWidgetIds: string[]; effectiveWidgets: VisualizationWidget[]; }
const boundTypes = new Set(['telemetry-value', 'telemetry-trend', 'device-control']);

export function VisualizationsPage() {
  const platform = usePlatform();
  const [id, setId] = useState(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('id') ?? '');
  const [aliasDeviceId, setAliasDeviceId] = useState(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('aliasDeviceId') ?? '');
  const [draft, setDraft] = useState<Visualization | null>(null);
  useEditorGuard(draft);
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [importOpen, setImportOpen] = useState(false);
  const [importText, setImportText] = useState('');
  const [newWidgetType, setNewWidgetType] = useState('telemetry-value');
  const canvas = useRef<HTMLDivElement>(null);
  const list = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/visualizations/?tenantId=${platform.tenantId}`, { signal }), [platform.api, platform.tenantId]);
  const detail = useApiQuery<Visualization>((signal) => platform.api.request(`/api/v1/visualizations/${encodeURIComponent(id)}?tenantId=${platform.tenantId}`, { signal }), [platform.api, platform.tenantId, id], Boolean(id));
  const defaultBoard = useApiQuery<DataRow>((signal) => platform.api.request(`/api/v1/visualizations/default?tenantId=${platform.tenantId}`, { signal }), [platform.api, platform.tenantId]);
  const groups = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/fleet/groups?tenantId=${platform.tenantId}`, { signal }), [platform.api, platform.tenantId]);
  const references = useApiQuery(async (signal) => {
    const [devices, profiles, queries] = await Promise.all([
      platform.api.requestAll<DataRow>(`/api/v1/devices/?tenantId=${platform.tenantId}`, { signal }),
      platform.api.requestAll<DataRow>(`/api/v1/products/?tenantId=${platform.tenantId}`, { signal }),
      platform.can('dashboard.read', 'telemetry-query') ? allDocumentReferences<DataRow>(platform.api, `/api/v1/telemetry-queries/?tenantId=${platform.tenantId}`, signal) : Promise.resolve([]),
    ]);
    return { devices, profiles, queries };
  }, [platform.api, platform.tenantId], Boolean(draft) || Boolean(detail.data?.widgets.some(w => w.configuration.deviceAlias === 'primary')));
  const scope = useApiQuery<{ deviceIds: string[] }>((signal) => platform.api.request(`/api/v1/fleet/groups/${draft?.groupId}/devices?tenantId=${platform.tenantId}`, { signal }), [platform.api, platform.tenantId, draft?.groupId], Boolean(draft?.groupId));
  const view = draft ?? detail.data;
  const canEdit = platform.can('dashboard.write', 'dashboard');
  const devices = references.data?.devices.filter((device) => !draft?.groupId || scope.data?.deviceIds.includes(String(device.id))) ?? [];
  useEffect(() => {
    const change = () => { const next = new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('id') ?? ''; setId(next); setAliasDeviceId(new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('aliasDeviceId') ?? ''); setDraft(null); setError(null); };
    window.addEventListener('hashchange', change); return () => window.removeEventListener('hashchange', change);
  }, []);

  function open(next: string) { window.location.hash = `/visualizations?${next ? `id=${encodeURIComponent(next)}` : 'list=true'}`; setId(next); setDraft(null); setError(null); }
  async function makeDefault() {
    setError(null);
    try {
      await platform.api.request('/api/v1/visualizations/default', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId: platform.tenantId, dashboardId: defaultBoard.data?.dashboardId === id ? null : id, expectedRevision: Number(defaultBoard.data?.revision ?? 0) }) });
      defaultBoard.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '默认看板保存失败'); }
  }
  useEffect(() => {
    if (!id && !draft && defaultBoard.data?.dashboardId && new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('list') !== 'true') open(String(defaultBoard.data.dashboardId));
  }, [defaultBoard.data, id, draft]);
  function create(style = 'Operations', industry = '通用') {
    setError(null); setImportOpen(false);
    setDraft({ id: '', tenantId: platform.tenantId, name: industry === '通用' ? '设备运维看板' : `${industry}看板`, style, groupId: null, widgets: createVisualizationWidgets(style), revision: 0 });
  }
  function changeWidget(widgetId: string, patch: Partial<VisualizationWidget>) {
    setDraft((current) => current ? { ...current, widgets: patch.width !== undefined || patch.height !== undefined ? placeWidget(current.widgets, widgetId, patch) : current.widgets.map((widget) => widget.widgetId === widgetId ? { ...widget, ...patch } : widget) } : current);
  }
  function move(widgetId: string, direction: number) {
    if (!draft) return;
    const widgets = [...draft.widgets]; const index = widgets.findIndex((widget) => widget.widgetId === widgetId); const target = index + direction;
    if (target < 0 || target >= widgets.length) return;
    [widgets[index], widgets[target]] = [widgets[target]!, widgets[index]!];
    setDraft({ ...draft, widgets: packWidgets(widgets) });
  }
  function addWidget() {
    if (!draft || draft.widgets.length >= 24) return;
    const definition = visualizationWidgets.find(([type]) => type === newWidgetType)!;
    setDraft({ ...draft, widgets: packWidgets([...draft.widgets, { widgetId: crypto.randomUUID(), type: definition[0], title: definition[1], width: definition[2], height: definition[3], x: 0, y: 0, configuration: {} }]) });
  }
  async function save() {
    if (!draft) return;
    setSaving(true); setError(null);
    try {
      const saved = await platform.api.request<Visualization>(`/api/v1/visualizations/${draft.id ? encodeURIComponent(draft.id) : ''}`, { method: draft.id ? 'PUT' : 'POST', body: JSON.stringify({ ...draft, expectedRevision: draft.revision }) });
      setDraft(null); list.reload(); open(saved.id); detail.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '看板保存失败'); }
    finally { setSaving(false); }
  }
  async function remove() {
    if (!detail.data) return;
    await platform.api.request(`/api/v1/visualizations/${id}?tenantId=${platform.tenantId}&expectedRevision=${detail.data.revision}`, { method: 'DELETE' });
    list.reload(); open('');
  }
  async function fullScreen() {
    try { if (document.fullscreenElement) await document.exitFullscreen(); else await canvas.current?.requestFullscreen(); }
    catch { setError('浏览器未允许全屏，可使用浏览器全屏功能。'); }
  }
  function importBoard() {
    try {
      if (new TextEncoder().encode(importText).length > 512 * 1024) throw new Error('看板文件不能超过 512 KiB。');
      const parsed = parseVisualizationImport(JSON.parse(importText));
      setDraft({ ...parsed, id: '', tenantId: platform.tenantId, revision: 0 }); setImportOpen(false); setError(null);
    } catch (reason) { setError(reason instanceof Error ? reason.message : '看板文件无法解析'); }
  }

  if (!view && !id && !draft) return <>
    <PageHeader title="可视化" description="" actions={<><Button variant="secondary" disabled={!canEdit} onClick={() => { setImportOpen(!importOpen); setError(null); }}><Upload />导入看板</Button><Button disabled={!canEdit} onClick={() => create()}><Plus />新建看板</Button></>} />
    {error || defaultBoard.error ? <Notice tone="danger">{error || defaultBoard.error}</Notice> : null}
    {importOpen ? <section className="visualization-import"><FormField label="看板 JSON" hint="导入后需核对当前组织的分组、设备和点位绑定。"><textarea rows={9} value={importText} onChange={(event) => setImportText(event.target.value)} /></FormField><Button disabled={!importText.trim()} onClick={importBoard}>导入并编辑</Button></section> : null}
    <LoadingTable loading={list.loading} error={list.error} onRetry={list.reload}>
      <DataTable rows={list.data ?? []} columns={[{ key: 'name', label: '看板名称' }, { key: 'style', label: '布局', render: (row) => visualizationStyles.find(([style]) => style === row.style)?.[1] ?? String(row.style) }, { key: 'groupId', label: '设备范围', render: (row) => row.groupId ? String(groups.data?.find((group) => group.id === row.groupId)?.name ?? '分组不可用') : '当前组织全部设备' }, { key: 'widgetCount', label: '组件数' }, { key: 'updatedAt', label: '更新时间', render: (row) => formatDate(row.updatedAt) }]} onRowClick={(row) => open(String(row.id))} rowActionLabel="打开看板" empty="尚未创建看板" />
      {canEdit ? <div className="visualization-starters"><span>从布局开始</span>{visualizationStyles.map(([style, label]) => <Button variant="secondary" key={style} onClick={() => create(style)}>{label}</Button>)}<Button variant="secondary" onClick={() => create('Field', '社区设施')}>社区设施</Button><Button variant="secondary" onClick={() => create('Monitoring', '农业监测')}>农业监测</Button></div> : null}
    </LoadingTable>
  </>;

  return <>
    <PageHeader title={view?.name ?? '可视化'} description="" actions={<><Button variant="secondary" disabled={saving} onClick={() => { if (draft) { setDraft(null); if (!id) open(''); } else open(''); }}><ArrowLeft />{draft ? '取消编辑' : '返回列表'}</Button>{draft ? <Button disabled={saving || !draft.name.trim() || !draft.widgets.length || references.loading || Boolean(references.error || scope.error)} onClick={() => void save()}><Save />{saving ? '保存中…' : '保存看板'}</Button> : <><Button variant="secondary" disabled={!id || defaultBoard.loading || Boolean(defaultBoard.error)} onClick={() => void makeDefault()}>{defaultBoard.data?.dashboardId === id ? '取消默认' : '设为我的默认看板'}</Button><Button variant="secondary" disabled={!view || !id} onClick={() => void navigator.clipboard.writeText(window.location.href).catch(() => setError("链接复制失败，请复制地址栏。"))}><Copy />复制访问链接</Button><Button variant="secondary" disabled={!view} onClick={() => { if (view) downloadJson(view.name, { schemaVersion: 'iot.visualization.v1', name: view.name, style: view.style, groupId: view.groupId, widgets: view.widgets }); }}><Download />导出</Button><Button variant="secondary" disabled={!canEdit || !view} onClick={() => { if (view) setDraft({ ...view, id: '', revision: 0, name: `${view.name.slice(0, 120)} 副本` }); }}><Copy />复制</Button><Button disabled={!canEdit || !view} onClick={() => { if (view) setDraft(structuredClone(view)); }}><Settings2 />编辑看板</Button></>}</>} />
    {error ? <Notice tone="danger">{error}</Notice> : null}
    <LoadingTable loading={detail.loading && !draft} error={!draft ? detail.error : null} onRetry={detail.reload}>
      {view ? <div className={`visualization-workspace ${draft ? 'visualization-workspace--editing' : ''}`}>
        {draft ? <aside className="visualization-editor">
          <FormField label="看板名称"><input maxLength={128} value={draft.name} onChange={(event) => setDraft({ ...draft, name: event.target.value })} /></FormField>
          <FormField label="展示风格"><select value={draft.style} onChange={(event) => setDraft({ ...draft, style: event.target.value })}>{visualizationStyles.map(([style, label]) => <option key={style} value={style}>{label}</option>)}</select></FormField>
          <SearchableSelect label="设备范围" value={draft.groupId ?? ''} onChange={(value) => setDraft({ ...draft, groupId: value || null })} options={[{ value: '', label: '当前组织全部设备' }, ...flattenDeviceGroups(groups.data ?? []).map((group) => ({ value: String(group.id), label: String(group.__path), description: '包含下级分组' }))]} />
          {references.error || scope.error ? <Notice tone="danger">{references.error ?? scope.error}</Notice> : null}
          <div className="visualization-editor__add"><select aria-label="添加组件类型" value={newWidgetType} onChange={(event) => setNewWidgetType(event.target.value)}>{visualizationWidgets.map(([type, label]) => <option key={type} value={type}>{label}</option>)}</select><Button size="small" disabled={draft.widgets.length >= 24} onClick={addWidget}><Plus />添加</Button></div>
          {draft.widgets.map((widget, index) => <details className="visualization-editor__widget" key={widget.widgetId} open={boundTypes.has(widget.type) && !widget.configuration.deviceId}>
            <summary>{widget.title}</summary>
            {widget.type === 'telemetry-comparison' ? <div className="detail-stack"><SearchableSelect label="保存的曲线查询" value={String(widget.configuration.queryId ?? '')} onChange={(queryId) => changeWidget(widget.widgetId, { configuration: { queryId } })} options={(references.data?.queries ?? []).map(query => ({ value: String(query.id), label: String(query.name) }))} /><a href="#/telemetry-queries">管理曲线查询</a></div> : null}{boundTypes.has(widget.type) ? <DashboardBindingEditor title={widget.title} type={widget.type} configuration={widget.configuration} devices={devices} profiles={references.data?.profiles ?? []} onTitle={(title) => changeWidget(widget.widgetId, { title })} onChange={(configuration) => changeWidget(widget.widgetId, { configuration })} /> : <FormField label="组件标题"><input maxLength={128} value={widget.title} onChange={(event) => changeWidget(widget.widgetId, { title: event.target.value })} /></FormField>}
            <div className="visualization-editor__size"><FormField label="宽度（栏）"><select value={widget.width} onChange={(event) => changeWidget(widget.widgetId, { width: Number(event.target.value) })}>{Array.from({ length: 12 }, (_, index) => index + 1).map((width) => <option key={width} value={width}>{width}</option>)}</select></FormField><FormField label="高度（行）"><input type="number" min={2} max={12} value={widget.height} onChange={(event) => changeWidget(widget.widgetId, { height: Number(event.target.value) || 2 })} /></FormField></div>
            <div className="visualization-editor__actions"><Button size="small" variant="secondary" disabled={index === 0} onClick={() => move(widget.widgetId, -1)} aria-label={`上移${widget.title}`}><ArrowUp /></Button><Button size="small" variant="secondary" disabled={index === draft.widgets.length - 1} onClick={() => move(widget.widgetId, 1)} aria-label={`下移${widget.title}`}><ArrowDown /></Button><Button size="small" variant="secondary" onClick={() => setDraft({ ...draft, widgets: packWidgets(draft.widgets.filter((item) => item.widgetId !== widget.widgetId)) })}><Trash2 />移除</Button></div>
          </details>)}
          {draft.id ? <ConfirmAction title="删除看板" description="设备、物模型与历史数据会保留。" confirmation={`确认删除“${draft.name}”？`} confirmLabel="删除看板" onConfirm={remove}>删除看板</ConfirmAction> : null}
        </aside> : null}
        <div ref={canvas} className="visualization-canvas" data-style={view.style}>
          <header className="visualization-canvas__header"><div><h2>{view.name}</h2><span>{view.groupId ? String(groups.data?.find((group) => group.id === view.groupId)?.name ?? '所选分组') : platform.tenant?.name}</span></div><Button size="small" variant="secondary" onClick={() => void fullScreen()}><Maximize2 />切换全屏</Button></header>
          {!draft && view.widgets.some(w => w.configuration.deviceAlias === 'primary') ? <SearchableSelect label="查看设备" value={aliasDeviceId} onChange={value => {
            const params = new URLSearchParams({ id }); if (value) params.set('aliasDeviceId', value); window.location.hash = `/visualizations?${params}`;
          }} options={[{ value: '', label: '看板默认设备' }, ...(references.data?.devices ?? []).map(device => ({ value: String(device.id), label: String(device.name), description: String(device.externalId) }))]} /> : null}
          {draft ? <VisualizationDraft widgets={draft.widgets} groupId={draft.groupId} onChange={(widgets) => setDraft({ ...draft, widgets })} /> : <SavedVisualization id={id} dashboard={view} aliasDeviceId={aliasDeviceId} />}
        </div>
      </div> : null}
    </LoadingTable>
  </>;
}

function VisualizationDraft({ widgets, groupId, onChange }: { widgets: VisualizationWidget[]; groupId: string | null; onChange: (widgets: VisualizationWidget[]) => void }) {
  return <EditableVisualizationGrid widgets={widgets} onChange={onChange}>{(widget) => <>
    {widget.type === 'telemetry-comparison' ? <SavedComparisonWidget queryId={String(widget.configuration.queryId ?? '')} /> : widget.type === 'device-map' ? <DeviceMapPanel groupId={groupId ?? ''} /> : boundTypes.has(widget.type) && widget.configuration.deviceId && (widget.type === 'device-control' || widget.configuration.pointId)
      ? widget.type === 'device-control' ? <DeviceControlWidget deviceId={String(widget.configuration.deviceId)} /> : <BoundTelemetryWidget widget={widget} />
      : <EmptyState label={boundTypes.has(widget.type) ? '选择设备与点位后展示真实数据' : '保存后按设备范围读取实际数据'} />}
  </>}</EditableVisualizationGrid>;
}

function SavedVisualization({ id, dashboard, aliasDeviceId }: { id: string; dashboard: Visualization; aliasDeviceId: string }) {
  const platform = usePlatform();
  const data = useApiQuery<BoardData>((signal) => platform.api.request(`/api/v1/visualizations/${id}/data?tenantId=${platform.tenantId}${aliasDeviceId ? `&aliasDeviceId=${encodeURIComponent(aliasDeviceId)}` : ''}`, { signal }), [platform.api, platform.tenantId, id, dashboard.revision, aliasDeviceId]);
  useEffect(() => { const timer = window.setInterval(data.reload, 30_000); return () => window.clearInterval(timer); }, [data.reload]);
  return <LoadingTable loading={data.loading && !data.data} error={data.error} onRetry={data.reload}>
    {data.data ? <><div className="visualization-captured">数据更新时间 {formatDate(data.data.capturedAt)}<Button size="small" variant="secondary" onClick={data.reload}>刷新数据</Button></div><div className="visualization-grid">{data.data.effectiveWidgets.map((widget) => <section className="visualization-tile" style={tileStyle(widget)} key={widget.widgetId}>
      <h3>{widget.title}</h3><VisualizationContent widget={widget} data={data.data!} groupId={dashboard.groupId} />
    </section>)}</div></> : null}
  </LoadingTable>;
}
function tileStyle(widget: VisualizationWidget): CSSProperties { return { gridColumn: `${widget.x + 1} / span ${widget.width}`, gridRow: `${widget.y + 1} / span ${widget.height}` }; }
function VisualizationContent({ widget, data, groupId }: { widget: VisualizationWidget; data: BoardData; groupId: string | null }) {
  if (data.invalidWidgetIds.includes(widget.widgetId)) return <Notice tone="warning">当前设备范围、点位或权限不满足组件绑定，请重新选择设备。</Notice>;
  if (widget.type.startsWith('alarm-') && !data.alarmAccess) return <Notice>没有告警读取权限。</Notice>;
  if (widget.type === 'telemetry-comparison') return <SavedComparisonWidget queryId={String(widget.configuration.queryId ?? '')} />;
  if (widget.type.startsWith('telemetry-')) return <BoundTelemetryWidget widget={widget} />;
  if (widget.type === 'device-map') return <DeviceMapPanel groupId={groupId ?? ''} />;
  if (widget.type === 'device-control') return <DeviceControlWidget deviceId={String(widget.configuration.deviceId ?? '')} />;
  const metric = ({ 'device-metric': data.total, 'online-metric': data.online, 'offline-metric': data.offline, 'alarm-metric': data.activeAlarms } as Record<string, number | null>)[widget.type];
  if (metric !== undefined) return <MetricCard label={widget.title} value={metric ?? '无访问权限'} note={widget.type === 'online-metric' ? `未知状态 ${data.unknown}` : ''} />;
  if (widget.type === 'device-list') return <><DataTable rows={data.devices} showPagination={false} columns={[{ key: 'name', label: '设备' }, { key: 'connectivity', label: '连接', render: (row) => <StatusText status={row.connectivity} /> }]} onRowClick={(row) => { window.location.hash = `/devices?deviceId=${String(row.id)}`; }} empty="所选范围暂无设备" /><small>显示所选范围前 20 台设备，共 {data.total} 台</small></>;
  if (widget.type === 'alarm-list') return <><DataTable rows={data.alarms ?? []} columns={[{ key: 'alarmType', label: '告警', render: row => String(row.alarmType).startsWith('scene.') ? '场景告警' : String(row.alarmType) }, { key: 'severity', label: '等级', render: (row) => <StatusText status={row.severity} /> }, { key: 'lastOccurredAt', label: '时间', render: (row) => formatDate(row.lastOccurredAt) }]} onRowClick={(row) => { window.location.hash = `/alarms?alarmId=${row.id}`; }} empty="所选范围暂无活动告警" /><small>最近 20 条活动告警，共 {data.activeAlarms ?? 0} 条</small></>;
  return <Notice tone="danger">组件类型无效，请编辑看板。</Notice>;
}
