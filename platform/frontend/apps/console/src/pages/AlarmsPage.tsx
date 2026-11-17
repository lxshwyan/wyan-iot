import { useEffect, useMemo, useState } from 'react';
import { CheckCheck, ClipboardPlus, Play, RefreshCw, RotateCcw, Send, XCircle } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import {
  AlarmStatus, ConfirmAction, DataTable, FormField, LoadingTable, MetricCard, Modal, Notice, PageHeader,
  StatusText, SubmitForm, TableToolbar, formatDate, formatValue, useFilteredRows, type TableColumn,
} from '../components/ProductUI';
import { defaultWorkOrderDraft, workOrderActionHint } from './operations-ui';

type Tab = 'alarms' | 'workOrders';

interface IncidentRow extends DataRow {
  alarmId: string;
  status: string;
  currentStage: number;
  nextEscalationAt?: string | null;
  workOrderId?: string | null;
}

interface WorkOrderRow extends DataRow {
  id: string;
  alarmId: string;
  number: string;
  title: string;
  description: string;
  priority: string;
  status: string;
  assignedTo?: string | null;
  resolution?: string | null;
  updatedAt: string;
}

interface IdentityEntry extends DataRow {
  subjectId: string;
  displayName: string;
}

interface MemberRow extends DataRow {
  subjectId: string;
  active: boolean;
}

const alarmSearchKeys = ['alarmType', 'severity', 'status', 'message', 'deviceId', 'correlationId', 'incidentStatus'];
const workOrderSearchKeys = ['number', 'title', 'description', 'priority', 'status', 'assignedTo'];

export function AlarmsPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const [tab, setTab] = useState<Tab>('alarms');
  const [status, setStatus] = useState('');
  const [search, setSearch] = useState('');
  const [selectedAlarm, setSelectedAlarm] = useState<DataRow | null>(null);
  useEffect(() => {
    const controller = new AbortController(); const load = () => { const id = new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('alarmId');
      if (id) void platform.api.request<DataRow>(`/api/v1/alarms/${encodeURIComponent(id)}?tenantId=${tenantId}`, { signal: controller.signal }).then(value => { if (!controller.signal.aborted) setSelectedAlarm(value); }).catch(reason => { if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : '告警加载失败'); }); };
    load(); window.addEventListener('hashchange', load); return () => { controller.abort(); window.removeEventListener('hashchange', load); };
  }, [platform.api, tenantId]);
  const [selectedWorkOrder, setSelectedWorkOrder] = useState<WorkOrderRow | null>(null);
  const [workOrderSource, setWorkOrderSource] = useState<DataRow | null>(null);
  const [workOrderDraft, setWorkOrderDraft] = useState(defaultWorkOrderDraft());
  const [comment, setComment] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const alarms = useApiQuery<DataRow[]>(
    (signal) => platform.api.requestAll(`/api/v1/alarms/query?tenantId=${encodeURIComponent(tenantId)}${status && tab === 'alarms' ? `&status=${encodeURIComponent(status)}` : ''}`, { signal }),
    [platform.api, tenantId, status, tab], Boolean(tenantId));
  const incidents = useApiQuery<IncidentRow[]>(
    (signal) => platform.api.request(`/api/v1/incident-operations/incidents?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));
  const workOrders = useApiQuery<WorkOrderRow[]>(
    (signal) => platform.api.request(`/api/v1/incident-operations/work-orders?tenantId=${encodeURIComponent(tenantId)}&limit=500${status && tab === 'workOrders' ? `&status=${encodeURIComponent(status)}` : ''}`, { signal }),
    [platform.api, tenantId, status, tab], Boolean(tenantId));
  const identities = useApiQuery<IdentityEntry[]>(
    (signal) => platform.api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/identity-directory?limit=200`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));
  const members = useApiQuery<MemberRow[]>(
    (signal) => platform.api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/members`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));
  const activities = useApiQuery<DataRow[]>(
    (signal) => platform.api.request(`/api/v1/incident-operations/work-orders/${encodeURIComponent(selectedWorkOrder?.id ?? '')}/activities?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId, selectedWorkOrder?.id], Boolean(tenantId && selectedWorkOrder?.id));

  const incidentByAlarm = useMemo(() => new Map((incidents.data ?? []).map((item) => [item.alarmId, item])), [incidents.data]);
  const workOrderByAlarm = useMemo(() => new Map((workOrders.data ?? []).map((item) => [item.alarmId, item])), [workOrders.data]);
  const identityBySubject = useMemo(() => new Map((identities.data ?? []).map((item) => [item.subjectId, item.displayName])), [identities.data]);
  const activeMembers = useMemo(() => (members.data ?? []).filter((item) => item.active), [members.data]);
  const alarmRows = useMemo(() => (alarms.data ?? []).map((alarm) => {
    const incident = incidentByAlarm.get(String(alarm.id));
    const workOrder = workOrderByAlarm.get(String(alarm.id));
    return {
      ...alarm,
      incidentStatus: incident?.status ?? '未匹配策略',
      currentStage: incident?.currentStage ?? null,
      nextEscalationAt: incident?.nextEscalationAt ?? null,
      workOrderId: workOrder?.id ?? incident?.workOrderId ?? null,
      workOrderNumber: workOrder?.number ?? null,
    };
  }), [alarms.data, incidentByAlarm, workOrderByAlarm]);
  const source: DataRow[] = tab === 'alarms' ? alarmRows : workOrders.data ?? [];
  const rows = useFilteredRows<DataRow>(source, search, tab === 'alarms' ? alarmSearchKeys : workOrderSearchKeys);
  const allAlarms = alarms.data ?? [];
  const allWorkOrders = workOrders.data ?? [];
  const active = allAlarms.filter((row) => row.status === 'Active').length;
  const critical = allAlarms.filter((row) => row.severity === 'Critical' && !['Closed', 'Recovered'].includes(String(row.status))).length;
  const openOrders = allWorkOrders.filter((row) => !['Closed', 'Cancelled'].includes(row.status)).length;
  const pendingVerification = allWorkOrders.filter((row) => row.status === 'PendingVerification').length;

  const alarmColumns: readonly TableColumn[] = [
    { key: 'alarmType', label: '告警类型', width: '16%', render: row => row.sceneId ? '场景告警' : String(row.alarmType) },
    { key: 'severity', label: '级别', width: '8%', render: (row) => <StatusText status={row.severity} /> },
    { key: 'status', label: '告警状态', width: '10%', render: (row) => <AlarmStatus status={row.status} /> },
    { key: 'incidentStatus', label: '响应状态', width: '11%', render: (row) => <StatusText status={row.incidentStatus} /> },
    { key: 'message', label: '内容', width: '25%' },
    { key: 'workOrderNumber', label: '关联工单', width: '12%' },
    { key: 'lastOccurredAt', label: '最近发生', width: '16%', render: (row) => formatDate(row.lastOccurredAt) },
  ];
  const workOrderColumns: readonly TableColumn[] = [
    { key: 'number', label: '工单编号', width: '17%' },
    { key: 'title', label: '工单标题', width: '26%' },
    { key: 'priority', label: '优先级', width: '10%', render: (row) => <StatusText status={row.priority} /> },
    { key: 'status', label: '状态', width: '13%', render: (row) => <StatusText status={row.status} /> },
    { key: 'assignedTo', label: '负责人', width: '15%', render: (row) => identityBySubject.get(String(row.assignedTo)) ?? formatValue(row.assignedTo) },
    { key: 'updatedAt', label: '最近更新', width: '18%', render: (row) => formatDate(row.updatedAt) },
  ];

  function reloadAll() {
    alarms.reload(); incidents.reload(); workOrders.reload();
  }

  async function resolveSceneAlarm() {
    if (!selectedAlarm) return; setSubmitting(true); setError(null);
    try { const updated = await platform.api.request<DataRow>(`/api/v1/alarms/${selectedAlarm.id}/resolve-scene?tenantId=${tenantId}`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ comment }) }); setSelectedAlarm(updated); setComment(''); alarms.reload(); incidents.reload(); }
    catch (reason) { setError(reason instanceof Error ? reason.message : '恢复核验失败'); throw reason; } finally { setSubmitting(false); }
  }

  async function acknowledge() {
    if (!selectedAlarm) return;
    setSubmitting(true); setError(null);
    try {
      const updated = await platform.api.request<DataRow>(`/api/v1/alarms/${encodeURIComponent(String(selectedAlarm.id))}/acknowledge?tenantId=${encodeURIComponent(tenantId)}`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ comment: comment.trim() || null }),
      });
      setSelectedAlarm(updated); setComment(''); reloadAll();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '告警确认失败'); }
    finally { setSubmitting(false); }
  }

  function openCreateWorkOrder(alarm: DataRow) {
    setSelectedAlarm(null);
    setWorkOrderSource(alarm);
    setWorkOrderDraft(defaultWorkOrderDraft(alarm));
    setError(null);
  }

  async function createWorkOrder() {
    if (!workOrderSource) return;
    setSubmitting(true); setError(null);
    try {
      const created = await platform.api.request<WorkOrderRow>('/api/v1/incident-operations/work-orders', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ tenantId, alarmId: workOrderSource.id, ...workOrderDraft, assignedTo: workOrderDraft.assignedTo || null }),
      });
      setWorkOrderSource(null); setSelectedWorkOrder(created); reloadAll();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '工单创建失败'); }
    finally { setSubmitting(false); }
  }

  async function transitionWorkOrder(action: string) {
    if (!selectedWorkOrder) return;
    setSubmitting(true); setError(null);
    try {
      const updated = await platform.api.request<WorkOrderRow>(`/api/v1/incident-operations/work-orders/${encodeURIComponent(selectedWorkOrder.id)}/transition`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, action, comment: comment.trim() || null }),
      });
      setSelectedWorkOrder(updated); setComment(''); workOrders.reload(); alarms.reload(); incidents.reload(); activities.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '工单操作失败'); }
    finally { setSubmitting(false); }
  }

  async function addNote() {
    if (!selectedWorkOrder || !comment.trim()) return;
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/incident-operations/work-orders/${encodeURIComponent(selectedWorkOrder.id)}/notes`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, comment: comment.trim() }),
      });
      setComment(''); activities.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '处理记录添加失败'); }
    finally { setSubmitting(false); }
  }

  const selectedIncident = selectedAlarm ? incidentByAlarm.get(String(selectedAlarm.id)) : undefined;
  const selectedAlarmWorkOrder = selectedAlarm ? workOrderByAlarm.get(String(selectedAlarm.id)) : undefined;
  const workOrderHint = selectedWorkOrder ? workOrderActionHint(selectedWorkOrder.status) : '';

  return <>
    <PageHeader title="告警工单" description="告警发现、升级、处置和恢复验证" actions={<Button variant="secondary" onClick={reloadAll}><RefreshCw />刷新</Button>} />
    <section className="summary-grid summary-grid--four"><MetricCard label="活动告警" value={active} tone={active ? 'warning' : 'healthy'} /><MetricCard label="严重未恢复" value={critical} tone={critical ? 'danger' : 'healthy'} /><MetricCard label="处理中工单" value={openOrders} tone={openOrders ? 'info' : 'healthy'} /><MetricCard label="等待复核" value={pendingVerification} tone={pendingVerification ? 'warning' : 'healthy'} /></section>
    <div className="section-tabs section-tabs--spaced"><button data-active={tab === 'alarms'} onClick={() => { setTab('alarms'); setStatus(''); setSearch(''); }}>告警事件</button><button data-active={tab === 'workOrders'} onClick={() => { setTab('workOrders'); setStatus(''); setSearch(''); }}>处置工单</button></div>
    <TableToolbar search={search} onSearch={setSearch} placeholder={tab === 'alarms' ? '搜索告警、设备、内容或关联 ID' : '搜索工单、负责人或处理状态'} actions={<select className="table-filter" aria-label={tab === 'alarms' ? '筛选告警状态' : '筛选工单状态'} value={status} onChange={(event) => setStatus(event.target.value)}>{tab === 'alarms' ? <><option value="">全部告警状态</option><option value="Active">活动</option><option value="Acknowledged">已确认</option><option value="Recovered">已恢复</option><option value="Closed">已关闭</option></> : <><option value="">全部工单状态</option><option value="Open">待受理</option><option value="Accepted">已受理</option><option value="InProgress">处理中</option><option value="PendingVerification">待复核</option><option value="Closed">已关闭</option><option value="Cancelled">已取消</option></>}</select>} />
    <LoadingTable loading={tab === 'alarms' ? alarms.loading || incidents.loading : workOrders.loading} error={tab === 'alarms' ? alarms.error ?? incidents.error : workOrders.error}><DataTable rows={rows} columns={tab === 'alarms' ? alarmColumns : workOrderColumns} onRowClick={(row) => { setError(null); setComment(''); if (tab === 'alarms') setSelectedAlarm(row); else setSelectedWorkOrder(row as WorkOrderRow); }} empty={tab === 'alarms' ? '暂无告警' : '暂无处置工单'} /></LoadingTable>

    <Modal open={Boolean(selectedAlarm)} title={selectedAlarm?.sceneId ? '场景告警' : String(selectedAlarm?.alarmType ?? '')} description={String(selectedAlarm?.message ?? '')} onClose={() => setSelectedAlarm(null)} wide footer={<>{selectedAlarm?.status === 'Active' ? <Button onClick={() => void acknowledge()} disabled={submitting || !platform.can('alarms.manage', 'alarm')}><CheckCheck />确认告警</Button> : null}{selectedAlarm?.sceneId && ['Active', 'Acknowledged'].includes(String(selectedAlarm.status)) ? <ConfirmAction title="核验场景告警恢复" description="平台会检查当前触发条件；手动或已停用场景依据填写的核验说明记录恢复。" confirmLabel="核验并恢复" onConfirm={resolveSceneAlarm}><Button variant="secondary" disabled={submitting || comment.trim().length < 3 || !platform.can('alarms.manage', 'alarm')}>核验恢复</Button></ConfirmAction> : null}{selectedAlarm?.status === 'Recovered' && !selectedAlarmWorkOrder ? <ConfirmAction title="关闭已恢复告警" description="设备、历史与告警记录会保留。" confirmLabel="关闭告警" onConfirm={async () => { const updated = await platform.api.request<DataRow>(`/api/v1/alarms/${selectedAlarm.id}/close?tenantId=${tenantId}`, { method: 'POST' }); setSelectedAlarm(updated); alarms.reload(); incidents.reload(); }}><Button variant="secondary" disabled={!platform.can('alarms.manage', 'alarm')}>关闭告警</Button></ConfirmAction> : null}{selectedAlarm && !selectedAlarmWorkOrder && selectedAlarm.status !== 'Closed' ? <Button variant="secondary" disabled={!platform.can('operations.handle', 'work-order')} onClick={() => openCreateWorkOrder(selectedAlarm)}><ClipboardPlus />创建工单</Button> : null}</>}>
      {selectedAlarm ? <div className="detail-stack"><dl className="definition-grid"><div><dt>告警状态</dt><dd><AlarmStatus status={selectedAlarm.status} /></dd></div><div><dt>响应状态</dt><dd><StatusText status={selectedIncident?.status ?? '未匹配策略'} /></dd></div><div><dt>告警级别</dt><dd><StatusText status={selectedAlarm.severity} /></dd></div><div><dt>当前升级阶段</dt><dd>{selectedIncident ? `第 ${selectedIncident.currentStage} 级` : '未启用升级策略'}</dd></div><div><dt>下次升级</dt><dd>{formatDate(selectedIncident?.nextEscalationAt)}</dd></div><div><dt>关联工单</dt><dd>{formatValue(selectedAlarmWorkOrder?.number)}</dd></div><div><dt>首次发生</dt><dd>{formatDate(selectedAlarm.firstOccurredAt)}</dd></div><div><dt>最近发生</dt><dd>{formatDate(selectedAlarm.lastOccurredAt)}</dd></div><div><dt>设备 ID</dt><dd className="mono-value">{formatValue(selectedAlarm.deviceId)}</dd></div><div><dt>关联 ID</dt><dd className="mono-value">{formatValue(selectedAlarm.correlationId)}</dd></div></dl>{(selectedAlarm.status === 'Active' || selectedAlarm.sceneId && selectedAlarm.status === 'Acknowledged') ? <FormField label={selectedAlarm.sceneId ? '处置或恢复核验说明' : '确认说明'} wide hint="记录当前判断或下一步处置，确认后停止继续升级。"><textarea rows={3} value={comment} onChange={(event) => setComment(event.target.value)} /></FormField> : null}<Notice>{selectedAlarm.status === 'Recovered' ? '设备指标已经恢复。关联工单提交处理结果并复核后，系统会同时关闭工单和告警。' : '关闭动作不用于掩盖活动告警；平台会等待设备恢复，再通过工单复核完成闭环。'}</Notice></div> : null}
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>

    <Modal open={Boolean(workOrderSource)} title="创建告警工单" description={String(workOrderSource?.message ?? '')} onClose={() => setWorkOrderSource(null)} footer={<><Button variant="secondary" onClick={() => setWorkOrderSource(null)}>取消</Button><Button disabled={submitting || !workOrderDraft.title.trim() || !workOrderDraft.description.trim()} onClick={() => void createWorkOrder()}><ClipboardPlus />创建工单</Button></>}>
      <SubmitForm onSubmit={createWorkOrder}><FormField label="工单标题" wide><input value={workOrderDraft.title} onChange={(event) => setWorkOrderDraft({ ...workOrderDraft, title: event.target.value })} /></FormField><FormField label="优先级"><select value={workOrderDraft.priority} onChange={(event) => setWorkOrderDraft({ ...workOrderDraft, priority: event.target.value })}><option value="Urgent">紧急</option><option value="High">高</option><option value="Normal">普通</option><option value="Low">低</option></select></FormField><FormField label="负责人"><select value={workOrderDraft.assignedTo} onChange={(event) => setWorkOrderDraft({ ...workOrderDraft, assignedTo: event.target.value })}><option value="">受理时认领</option>{activeMembers.map((member) => <option key={member.subjectId} value={member.subjectId}>{identityBySubject.get(member.subjectId) ?? member.subjectId}</option>)}</select></FormField><FormField label="处置要求" wide><textarea rows={5} value={workOrderDraft.description} onChange={(event) => setWorkOrderDraft({ ...workOrderDraft, description: event.target.value })} /></FormField></SubmitForm>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>

    <Modal open={Boolean(selectedWorkOrder)} title={selectedWorkOrder ? `${selectedWorkOrder.number} · ${selectedWorkOrder.title}` : ''} description={workOrderHint} onClose={() => setSelectedWorkOrder(null)} wide footer={selectedWorkOrder ? <WorkOrderFooter status={selectedWorkOrder.status} submitting={submitting} hasComment={Boolean(comment.trim())} onAction={(action) => void transitionWorkOrder(action)} /> : null}>
      {selectedWorkOrder ? <div className="detail-stack"><dl className="definition-grid"><div><dt>状态</dt><dd><StatusText status={selectedWorkOrder.status} /></dd></div><div><dt>优先级</dt><dd><StatusText status={selectedWorkOrder.priority} /></dd></div><div><dt>负责人</dt><dd>{identityBySubject.get(String(selectedWorkOrder.assignedTo)) ?? formatValue(selectedWorkOrder.assignedTo)}</dd></div><div><dt>最近更新</dt><dd>{formatDate(selectedWorkOrder.updatedAt)}</dd></div><div><dt>处置要求</dt><dd>{selectedWorkOrder.description}</dd></div><div><dt>处理结果</dt><dd>{formatValue(selectedWorkOrder.resolution)}</dd></div></dl><FormField label={selectedWorkOrder.status === 'InProgress' ? '处理结果' : selectedWorkOrder.status === 'PendingVerification' || selectedWorkOrder.status === 'Closed' ? '复核或重开说明' : '处理记录'} wide hint={selectedWorkOrder.status === 'InProgress' ? '提交复核前必须写清处理动作和验证依据。' : '这里的内容会进入不可覆盖的工单时间线。'}><textarea rows={3} value={comment} onChange={(event) => setComment(event.target.value)} /></FormField>{!['InProgress', 'PendingVerification', 'Closed'].includes(selectedWorkOrder.status) ? <div className="inline-actions"><Button variant="secondary" disabled={submitting || !comment.trim()} onClick={() => void addNote()}><Send />添加处理记录</Button></div> : null}<section className="work-order-timeline"><h3>处理时间线</h3>{activities.loading ? <span className="muted-copy">正在加载…</span> : (activities.data ?? []).map((activity) => <article key={String(activity.id)}><span className="work-order-timeline__dot" /><div><strong>{activityActionLabel(String(activity.action))}</strong><p>{formatValue(activity.comment)}</p><small>{formatValue(activity.actor)} · {formatDate(activity.createdAt)}</small></div><StatusText status={activity.status} /></article>)}</section></div> : null}
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
  </>;
}

function WorkOrderFooter({ status, submitting, hasComment, onAction }: { status: string; submitting: boolean; hasComment: boolean; onAction: (action: string) => void }) {
  if (status === 'Open') return <><ConfirmAction title="取消处置工单" description="取消后该工单不再进入后续处置流程，原始告警不会被删除。" confirmLabel="确认取消" pendingLabel="取消中…" disabled={submitting} onConfirm={() => onAction('cancel')}><XCircle />取消工单</ConfirmAction><Button disabled={submitting} onClick={() => onAction('accept')}><CheckCheck />受理工单</Button></>;
  if (status === 'Accepted') return <Button disabled={submitting} onClick={() => onAction('start')}><Play />开始处理</Button>;
  if (status === 'InProgress') return <Button disabled={submitting || !hasComment} onClick={() => onAction('request-verification')}><Send />提交复核</Button>;
  if (status === 'PendingVerification') return <><Button variant="secondary" disabled={submitting || !hasComment} onClick={() => onAction('reopen')}><RotateCcw />退回重办</Button><Button disabled={submitting} onClick={() => onAction('verify')}><CheckCheck />验证并关闭</Button></>;
  if (status === 'Closed') return <Button variant="secondary" disabled={submitting || !hasComment} onClick={() => onAction('reopen')}><RotateCcw />重开工单</Button>;
  return null;
}

function activityActionLabel(action: string) {
  return ({ created: '创建工单', accept: '受理工单', start: '开始处理', 'request-verification': '提交复核', verify: '验证关闭', reopen: '重开工单', cancel: '取消工单', note: '处理记录' } as Record<string, string>)[action] ?? action;
}
