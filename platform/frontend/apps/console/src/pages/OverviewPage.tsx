import { useEffect, useState } from 'react';
import { BellRing, Boxes, ChevronDown, ChevronRight, ChevronUp, ListChecks, RadioTower, Settings2, TerminalSquare, Wifi } from 'lucide-react';
import { Button, Card } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { RecentTelemetryCard } from '../components/RecentTelemetryCard';
import { BoundTelemetryWidget } from '../components/BoundTelemetryWidget';
import { DashboardBindingEditor } from '../components/DashboardBindingEditor';
import { AlarmStatus, EmptyState, FormField, LoadingTable, MetricCard, Modal, Notice, PageHeader, StatusText, deviceKindLabel, formatDate } from '../components/ProductUI';

interface OverviewData { summary: DataRow; devices: DataRow[]; alarms: DataRow[]; }
interface DashboardWidget { widgetId: string; type: string; title: string; x: number; y: number; width: number; height: number; configuration: Record<string, unknown>; }
interface DashboardData { id: string; tenantId: string; name: string; widgets: DashboardWidget[]; revision: number; updatedAt: string; }

const widgetCatalog = [
  ['device-metric', '设备总数', 3], ['online-metric', '当前在线', 3], ['command-metric', '命令执行', 3], ['alarm-metric', '活动告警', 3],
  ['access-flow', '操作指引', 4], ['latest-telemetry', '最新数据上报', 8], ['realtime-feed', '设备实时消息', 8], ['device-list', '设备接入状态', 6], ['alarm-list', '近期告警', 6],
  ['product-metric', '产品版本', 3], ['offline-metric', '离线设备', 3], ['failed-command-metric', '近期控制失败', 3],
] as const;

const defaultWidgetTypes = new Set(['device-metric', 'online-metric', 'command-metric', 'alarm-metric', 'alarm-list', 'device-list', 'access-flow', 'latest-telemetry']);
const defaultWidgets: DashboardWidget[] = widgetCatalog
  .filter(([type]) => defaultWidgetTypes.has(type))
  .map(([type, title, width], index) => ({
    widgetId: type, type, title, x: 0, y: index, width,
    height: type.endsWith('metric') ? 2 : type === 'access-flow' ? 3 : 5,
    configuration: {},
  }));

export function OverviewPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const query = useApiQuery<OverviewData>(async (signal) => {
    const queryString = `tenantId=${encodeURIComponent(tenantId)}&limit=20`;
    const [summary, devicePage, alarms] = await Promise.all([
      platform.api.request<DataRow>(`/api/v1/operations/summary?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
      platform.api.request<{ items: DataRow[] }>(`/api/v1/devices/?${queryString}`, { signal }),
      platform.api.request<DataRow[]>(`/api/v1/alarms/?${queryString}`, { signal }),
    ]);
    return { summary, devices: devicePage.items, alarms };
  }, [platform.api, tenantId], Boolean(tenantId));
  const dashboardQuery = useApiQuery<{ dashboard: DashboardData | null }>(
    (signal) => platform.api.request(`/api/v1/dashboard/?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));
  const [editorOpen, setEditorOpen] = useState(false);
  const [draftName, setDraftName] = useState('设备看板');
  const [draftWidgets, setDraftWidgets] = useState<DashboardWidget[]>(defaultWidgets);
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const bindingDevices = useApiQuery<DataRow[]>((signal) => platform.api.requestAll(`/api/v1/devices/?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], editorOpen);
  const bindingProfiles = useApiQuery<DataRow[]>((signal) => platform.api.requestAll(`/api/v1/products/?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], editorOpen);
  const storedDashboard = dashboardQuery.data?.dashboard;
  const legacyName = ['运行概览', '设备接入概览', '设备概览'].includes(storedDashboard?.name ?? '');
  const widgets = storedDashboard?.widgets ?? defaultWidgets;
  const dashboardName = legacyName ? '设备看板' : (storedDashboard?.name ?? '设备看板');
  const data = query.data;
  const resources = data?.summary.resources as DataRow | undefined;
  useEffect(() => { const timer = window.setInterval(query.reload, 30_000); return () => window.clearInterval(timer); }, [query.reload]);
  useEffect(() => { if (platform.events.length) query.reload(); }, [platform.events[0]?.occurredAt, query.reload]);

  function openEditor() {
    setDraftName(dashboardName);
    setDraftWidgets(widgets.map((item) => ({ ...item, configuration: { ...item.configuration } })));
    setSaveError(null); setEditorOpen(true);
  }

  function toggleWidget(type: string, title: string, width: number) {
    setDraftWidgets((current) => current.some((item) => item.type === type)
      ? current.filter((item) => item.type !== type)
      : [...current, { widgetId: type, type, title, x: 0, y: current.length, width, height: width <= 3 ? 2 : 5, configuration: {} }]);
  }

  function addBoundWidget(type: 'telemetry-value' | 'telemetry-trend') {
    setDraftWidgets((current) => [...current, { widgetId: `${type}-${crypto.randomUUID()}`, type, title: type === 'telemetry-value' ? '设备数值' : '设备趋势', x: 0, y: current.length, width: type === 'telemetry-value' ? 3 : 12, height: type === 'telemetry-value' ? 2 : 5, configuration: {} }]);
  }

  function moveWidget(index: number, direction: -1 | 1) {
    setDraftWidgets((current) => {
      const target = index + direction;
      if (target < 0 || target >= current.length) return current;
      const next = [...current]; [next[index], next[target]] = [next[target]!, next[index]!]; return next;
    });
  }

  async function saveDashboard() {
    setSaving(true); setSaveError(null);
    try {
      await platform.api.request('/api/v1/dashboard/', {
        method: 'PUT', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          tenantId, name: draftName.trim(), expectedRevision: dashboardQuery.data?.dashboard?.revision ?? 0,
          widgets: draftWidgets.map((item, index) => ({ ...item, x: 0, y: index })),
        }),
      });
      setEditorOpen(false); dashboardQuery.reload();
    } catch (reason) { setSaveError(reason instanceof Error ? reason.message : '仪表盘保存失败'); }
    finally { setSaving(false); }
  }

  return <>
    <PageHeader title={dashboardName} description="在线状态、数据上报、控制回执和异常" actions={<><a className="ui-button ui-button--secondary" href="#/guide">帮助</a><Button variant="secondary" onClick={openEditor} disabled={!platform.can('dashboard.write', 'dashboard')}><Settings2 />配置</Button></>} />
    {dashboardQuery.error ? <Notice tone="warning">仪表盘配置读取失败，当前使用系统默认布局：{dashboardQuery.error}</Notice> : null}
    <LoadingTable loading={query.loading} error={query.error} onRetry={query.reload}>
      {data && Number(resources?.devices ?? 0) === 0 && !widgets.some((widget) => widget.type === 'access-flow') ? <div className="overview-onboarding"><DashboardWidgetView widget={{ ...defaultWidgets[0]!, type: 'access-flow', title: '操作指引' }} data={data} resources={resources} platform={platform} /></div> : null}

      <div className="configurable-dashboard">
        {widgets.map((widget) => <div className="configurable-dashboard__item" style={{ gridColumn: `span ${Math.min(12, Math.max(1, widget.width))}` }} key={widget.widgetId}>
          <DashboardWidgetView widget={widget} data={data} resources={resources} platform={platform} />
        </div>)}
      </div>
    </LoadingTable>

    <Modal open={editorOpen} title="配置设备看板" onClose={() => setEditorOpen(false)} wide footer={<><Button variant="secondary" onClick={() => setEditorOpen(false)}>取消</Button><Button disabled={saving || !draftName.trim() || draftWidgets.length === 0 || draftWidgets.some((item) => !item.title.trim() || item.type.startsWith('telemetry-') && (!item.configuration.deviceId || !item.configuration.pointId))} onClick={() => void saveDashboard()}>{saving ? '保存中' : '保存布局'}</Button></>}>
      <div className="detail-stack">
        <FormField label="仪表盘名称"><input value={draftName} onChange={(event) => setDraftName(event.target.value)} /></FormField>
        <div><strong className="section-label">可用组件</strong><div className="dashboard-widget-catalog">{widgetCatalog.map(([type, title, width]) => <label key={type}><input type="checkbox" checked={draftWidgets.some((item) => item.type === type)} onChange={() => toggleWidget(type, title, width)} /><span>{title}</span></label>)}</div></div>
        <div className="inline-actions"><Button variant="secondary" onClick={() => addBoundWidget('telemetry-value')}>添加设备数值</Button><Button variant="secondary" onClick={() => addBoundWidget('telemetry-trend')}>添加设备趋势</Button></div><div><strong className="section-label">显示顺序与宽度</strong><div className="dashboard-widget-editor">{draftWidgets.map((item, index) => <div key={item.widgetId}><span><strong>{item.title}</strong><button className="text-action" type="button" onClick={() => setDraftWidgets((current) => current.filter((value) => value.widgetId !== item.widgetId))}>移除</button></span><select aria-label={`${item.title}宽度`} value={item.width} onChange={(event) => setDraftWidgets((current) => current.map((value) => value.widgetId === item.widgetId ? { ...value, width: Number(event.target.value) } : value))}><option value={2}>窄</option><option value={3}>小</option><option value={4}>中</option><option value={6}>半宽</option><option value={12}>整行</option></select><Button variant="secondary" size="small" aria-label="上移" disabled={index === 0} onClick={() => moveWidget(index, -1)}><ChevronUp /></Button><Button variant="secondary" size="small" aria-label="下移" disabled={index === draftWidgets.length - 1} onClick={() => moveWidget(index, 1)}><ChevronDown /></Button>{item.type.startsWith('telemetry-') ? <DashboardBindingEditor title={item.title} type={item.type} configuration={item.configuration} devices={bindingDevices.data ?? []} profiles={bindingProfiles.data ?? []} onTitle={(title) => setDraftWidgets((current) => current.map((value) => value.widgetId === item.widgetId ? { ...value, title } : value))} onChange={(configuration) => setDraftWidgets((current) => current.map((value) => value.widgetId === item.widgetId ? { ...value, configuration } : value))} /> : null}</div>)}</div></div>
      </div>
      {saveError ? <Notice tone="danger">{saveError}</Notice> : null}
    </Modal>
  </>;
}

function DashboardWidgetView({ widget, data, resources, platform }: { widget: DashboardWidget; data: OverviewData | null; resources: DataRow | undefined; platform: ReturnType<typeof usePlatform> }) {
  const activeAlarms = Number(resources?.activeAlarms ?? 0);
  const queues = data?.summary.queues as DataRow | undefined;
  const onlineDevices = Number(resources?.onlineDevices ?? 0);
  const runningCommands = Number(queues?.acceptedCommands ?? 0) + Number(queues?.runningCommands ?? 0);
  const failedCommands = Number(queues?.failedCommands ?? 0);
  switch (widget.type) {
    case 'api-health': return <Card title={widget.title}><StatusText status={platform.health?.status ?? 'Unknown'} />{platform.healthError ? <Notice tone="danger">{platform.healthError}</Notice> : null}</Card>;
    case 'client-metric': return <MetricCard label={widget.title} value={resources?.apiClients == null ? '暂无数据' : Number(resources.apiClients)} />;
    case 'realtime-status': return <Card title={widget.title}><StatusText status={platform.realtimeState === 'connected' ? 'Connected' : platform.realtimeState === 'disconnected' ? 'Disconnected' : 'Unknown'} /></Card>;
    case 'capability-list': return <Card title={widget.title}><dl className="compact-list">{platform.permissions.map((permission) => <div key={`${permission.action}:${permission.resourceType}`}><dt>{permission.action}</dt><dd>{permission.resourceType}</dd></div>)}</dl></Card>;
    case 'telemetry-value':
    case 'telemetry-trend': return <BoundTelemetryWidget widget={widget} />;
    case 'device-metric': return <MetricCard label={widget.title} value={String(resources?.devices ?? '加载中')} note={`启用 ${String(resources?.activeDevices ?? '加载中')} · 当前组织`} tone="info" accent="blue" unit="台" icon={<RadioTower />} />;
    case 'online-metric': return <MetricCard label={widget.title} value={data ? onlineDevices : '加载中'} note={<><a href="#/devices?connectivity=Offline">离线 {String(resources?.offlineDevices ?? 0)}</a> · 未知 {Math.max(0, Number(resources?.devices ?? 0) - onlineDevices - Number(resources?.offlineDevices ?? 0))}</>} tone={onlineDevices > 0 ? 'healthy' : 'neutral'} accent="teal" unit="台" icon={<Wifi />} />;
    case 'command-metric': return <MetricCard label={widget.title} value={data ? runningCommands : '加载中'} note={<>待执行与执行中 · <a href="#/commands?status=Failed">失败 {failedCommands}</a></>} tone={failedCommands > 0 ? 'warning' : runningCommands > 0 ? 'info' : 'healthy'} accent="violet" icon={<TerminalSquare />} />;
    case 'product-metric': return <MetricCard label={widget.title} value={String(resources?.products ?? '加载中')} note={`已发布 ${String(resources?.publishedProducts ?? '加载中')}`} tone="neutral" icon={<Boxes />} />;
    case 'alarm-metric': return <MetricCard label={widget.title} value={data ? activeAlarms : '加载中'} note={<a href="#/alarms">待确认、已确认及处理中</a>} tone={activeAlarms > 0 ? 'warning' : 'healthy'} accent="amber" unit="条" icon={<BellRing />} />;
    case 'offline-metric': return <a className="metric-link" href="#/devices?connectivity=Offline"><MetricCard label={widget.title} value={Number(resources?.offlineDevices ?? 0)} icon={<RadioTower />} tone={Number(resources?.offlineDevices ?? 0) ? 'warning' : 'neutral'} /></a>;
    case 'failed-command-metric': return <a className="metric-link" href="#/commands?status=Failed"><MetricCard label={widget.title} value={failedCommands} note="最近 1000 条命令" icon={<TerminalSquare />} tone={failedCommands ? 'warning' : 'neutral'} /></a>;
    case 'access-flow': return <Card title={widget.title} icon={<ListChecks />} accent="violet" className="access-guide"><ol className="access-guide__steps">
      <AccessFlowStep href="#/product-templates" label="准备产品模型" value={`已发布 ${String(resources?.publishedProducts ?? 0)}`} note="选择模板，配置属性与功能" ready={Number(resources?.publishedProducts ?? 0) > 0} />
      <AccessFlowStep href="#/devices" label="接入现场设备" value={`已激活 ${String(resources?.activeDevices ?? 0)}`} note="注册设备，验证连接与采集" ready={Number(resources?.activeDevices ?? 0) > 0} />
      <AccessFlowStep href="#/visualizations" label="创建业务看板" note="选择设备，组合图表与控制" />
    </ol></Card>;
    case 'latest-telemetry': return <RecentTelemetryCard title={widget.title} />;
    case 'realtime-feed': return <Card title={widget.title}>{platform.events.length === 0 ? <EmptyState label="等待设备消息" detail="设备完成接入后，实时上下行事件会显示在这里。" /> : <div className="event-list">{platform.events.map((event) => <div className="event-row" key={`${event.correlationId}-${event.occurredAt}`}><span className="event-dot" /><div><strong>{realtimeEventLabel(event.type)}</strong><small>{data?.devices.find((device) => device.id === event.resourceId)?.name as string ?? realtimeEventLabel(event.type)}</small></div><time>{formatDate(event.occurredAt)}</time></div>)}</div>}</Card>;
    case 'alarm-list': return <Card title={widget.title} icon={<BellRing />} accent="amber" actions={<a href="#/alarms">查看全部</a>}>{!data?.alarms.length ? <EmptyState label="暂无告警" /> : <div className="compact-list">{data.alarms.slice(0, 6).map((alarm) => <div key={String(alarm.id)}><span><strong>{String(alarm.alarmType)}</strong><small>{String(alarm.message)}</small></span><AlarmStatus status={alarm.status} /></div>)}</div>}</Card>;
    case 'device-list': return <Card title={widget.title} icon={<RadioTower />} accent="blue" actions={<a href="#/devices">查看全部</a>}>{!data?.devices.length ? <EmptyState label="暂无设备" /> : <div className="compact-list">{data.devices.slice(0, 6).map((device) => <div key={String(device.id)}><span><strong><a href={`#/devices?deviceId=${encodeURIComponent(String(device.id))}`}>{String(device.name)}</a></strong><small>{String(device.externalId)} · {deviceKindLabel(device.kind)} · {formatDate(device.lastSeenAt)}</small></span><StatusText status={device.connectivity} /></div>)}</div>}</Card>;
    default: return <Card title={widget.title}><EmptyState label="组件不可用" /></Card>;
  }
}

function AccessFlowStep({ href, label, value, note, ready }: { href: string; label: string; value?: unknown; note: string; ready?: boolean }) {
  return <li><a className="access-guide__step" href={href} data-ready={ready}>
    <span className="access-guide__number" aria-hidden="true" /><span className="access-guide__copy"><strong>{label}</strong><small>{note}</small></span>
    <span className="access-guide__action">{value == null ? '去创建' : String(value)}<ChevronRight /></span>
  </a></li>;
}

function realtimeEventLabel(value: string): string {
  return ({
    'telemetry.updated': '设备数据已更新',
    'device.event.received': '收到设备事件',
    'command.updated': '控制命令状态变化',
    'alarm.updated': '告警状态变化',
  } as Record<string, string>)[value] ?? value;
}
