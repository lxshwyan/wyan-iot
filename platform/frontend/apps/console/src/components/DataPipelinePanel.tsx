import { useEffect, useMemo, useState } from 'react';
import { ChevronRight, RefreshCw } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { DataTable, EmptyState, FormField, LoadingTable, Notice, StatusText, formatDate, formatValue, type TableColumn } from './ProductUI';
import { SearchableSelect } from './SearchableSelect';
import { EdgeBufferPanel } from './EdgeBufferPanel';
import './data-pipeline.css';

const stageNames: Record<string, string> = {
  Receive: '接收', Collect: '设备读取', Decode: '报文解析', Authenticate: '身份验证', Model: '模型校验',
  Map: '点位转换', Time: '时间校验', Queue: '采集队列', Persist: '数据保存',
  Encode: '命令编码', Send: '驱动执行', Acknowledge: '设备回执', Readback: '状态回读', Query: '查询', Connection: '连接状态保存', Recovery: '缓存取出', Route: '驱动路由', Publish: '发送至消息服务器', Configure: '驱动配置', Inputs: '读取计算输入', Calculate: '点位计算',
};
const stateNames: Record<string, string> = {
  Stored: '已保存', StoredLate: '迟到数据已保存', Late: '迟到数据', Duplicate: '重复消息', Buffered: '等待补传',
  Failed: '失败', Rejected: '已拒绝', Acknowledged: '回执已处理', Running: '处理中', Unknown: '结果待核对', Quarantined: '数据已隔离', CommandSucceeded: '命令执行成功', AwaitingDeviceReply: '等待设备回执',
};
export function pipelineStageName(stage: unknown) { return stageNames[String(stage)] ?? formatValue(stage); }
export function pipelineStateName(state: unknown) { return stateNames[String(state)] ?? formatValue(state); }

function pipelineTone(state: unknown) {
  return state === 'Stored' || state === 'Acknowledged' || state === 'CommandSucceeded' ? 'Succeeded'
    : state === 'StoredLate' || state === 'Duplicate' || state === 'Buffered' ? 'Pending'
      : state === 'Failed' || state === 'Rejected' || state === 'Quarantined' ? 'Failed' : 'Unknown';
}

export function DataPipelinePanel({ deviceId, showEdge = true }: { deviceId?: string; showEdge?: boolean }) {
  const platform = usePlatform(); const tenant = platform.tenantId;
  const [filterDevice, setFilterDevice] = useState(() => deviceId ?? (typeof window === 'undefined' ? '' : new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('deviceId') ?? ''));
  const [state, setState] = useState(''); const [search, setSearch] = useState('');
  const [page, setPage] = useState(1); const [size, setSize] = useState(10);
  const [selectedId, setSelectedId] = useState(''); const [stepIndex, setStepIndex] = useState(0);
  const scope = deviceId ?? filterDevice;
  const allowed = Boolean(tenant && platform.can('diagnostics.read', 'device') && platform.can('telemetry.read', 'device') && platform.can('devices.read', 'device'));
  const devices = useApiQuery<DataRow[]>((signal) => platform.api.requestAll(`/api/v1/devices?tenantId=${encodeURIComponent(tenant)}&limit=200`, { signal }), [platform.api, tenant], allowed && !deviceId);
  const params = new URLSearchParams({ tenantId: tenant, page: String(page), pageSize: String(size) });
  if (scope) params.set('deviceId', scope);
  if (state) params.set('state', state);
  if (search.trim()) params.set('search', search.trim());
  const queryString = params.toString();
  const query = useApiQuery<DataRow>((signal) => platform.api.request(`/api/v1/device-pipeline/?${queryString}`, { signal }), [platform.api, queryString], allowed);
  const detail = useApiQuery<DataRow>((signal) => platform.api.request(`/api/v1/device-pipeline/${encodeURIComponent(selectedId)}?tenantId=${encodeURIComponent(tenant)}`, { signal }), [platform.api, tenant, selectedId], allowed && Boolean(selectedId));
  const names = useMemo(() => new Map((devices.data ?? []).map(d => [String(d.id), String(d.name)])), [devices.data]);
  const rows = (query.data?.items as DataRow[] | undefined) ?? [];
  const current = detail.data;
  const steps = (current?.steps as DataRow[] | undefined) ?? [];
  const step = steps[stepIndex];
  const policy = query.data?.policy as DataRow | undefined;
  useEffect(() => { setSelectedId(''); setStepIndex(0); }, [scope, state, search, tenant]);
  useEffect(() => {
    if (!allowed) return undefined;
    const timer = window.setInterval(query.reload, 10_000);
    return () => window.clearInterval(timer);
  }, [allowed, query.reload]);
  const columns: readonly TableColumn[] = [
    { key: 'startedAt', label: '接收 / 采集时间', render: r => formatDate(r.startedAt) },
    ...(!deviceId ? [{ key: 'deviceId', label: '设备', render: (r: DataRow) => names.get(String(r.deviceId)) ?? '未找到设备' }] : []),
    { key: 'source', label: '来源', render: r => ({ Driver: '驱动轮询', DriverPush: '驱动推送', DriverReadback: '状态回读', HTTP: 'HTTP上报', MQTT: 'MQTT上报', DriverCommand: '驱动命令', MQTTCommand: 'MQTT命令', Calculation: '平台计算' }[String(r.source)] ?? formatValue(r.source)) },
    { key: 'direction', label: '方向', render: r => r.direction === 'Downlink' ? '下发' : '上报' },
    { key: 'messageId', label: '消息编号', render: r => <span className="mono-value">{formatValue(r.messageId ?? r.id)}</span> },
    { key: 'state', label: '处理结果', render: r => <StatusText status={pipelineTone(r.state)} label={pipelineStateName(r.state)} /> },
    { key: 'lastStage', label: '最后阶段', render: r => { const ss = (r.steps as DataRow[] | undefined) ?? []; return pipelineStageName(ss.at(-1)?.stage); } },
    { key: 'pointCount', label: '点位数' },
  ];
  if (!allowed) return <Notice tone="warning">需要诊断、设备和遥测读取权限。</Notice>;
  return <section className="pipeline-panel">
    {showEdge ? <EdgeBufferPanel {...(scope ? { deviceId: scope } : {})} deviceNames={names} /> : null}
    <div className="section-heading-row"><h3 className="panel-title">数据链路</h3><Button variant="secondary" onClick={query.reload}><RefreshCw />刷新</Button></div>
    <div className="pipeline-filters">
      {!deviceId ? <SearchableSelect label="设备" value={filterDevice} onChange={value => { setFilterDevice(value); setPage(1); }} options={[{ value: '', label: '全部设备' }, ...(devices.data ?? []).map(d => ({ value: String(d.id), label: String(d.name), description: String(d.externalId) }))]} /> : null}
      <FormField label="处理结果"><select value={state} onChange={e => { setState(e.target.value); setPage(1); }}><option value="">全部结果</option>{Object.entries(stateNames).map(([value, label]) => <option key={value} value={value}>{label}</option>)}</select></FormField>
      <FormField label="消息编号"><input type="search" value={search} placeholder="搜索消息编号" onChange={e => { setSearch(e.target.value); setPage(1); }} /></FormField>
    </div>
    {devices.error ? <Notice tone="danger">{devices.error}<Button variant="secondary" onClick={devices.reload}>重试设备列表</Button></Notice> : null}
    <LoadingTable loading={query.loading && !query.data} error={query.error} onRetry={query.reload}><DataTable rows={rows} columns={columns} empty="暂无链路采样记录" onRowClick={row => { setSelectedId(String(row.id)); setStepIndex(0); }} pagination={{ page, pageSize: size, total: Number(query.data?.total ?? 0), onChange: (next, count) => { setPage(next); setSize(count); } }} /></LoadingTable>
    {policy ? <p className="pipeline-policy">成功记录每{String(policy.successSampleSeconds)}秒采样 · 最多保留{String(policy.retentionHours)}小时 · 设备最多{String(policy.maximumRecordsPerDevice)}条</p> : null}
    {selectedId ? <LoadingTable loading={detail.loading} error={detail.error} onRetry={detail.reload}>
      {current ? <div className="pipeline-inspector" aria-label="消息链路详情">
        <div className="section-heading-row"><strong>{pipelineStateName(current.state)}</strong><span className="mono-value">{String(current.id)}</span></div>
        {!current.identityVerified ? <Notice tone="warning">身份未验证，载荷未保存。</Notice> : null}
        <dl className="definition-grid"><div><dt>设备采集时间</dt><dd>{formatDate(current.observedAt)}</dd></div><div><dt>平台追踪时间</dt><dd>{formatDate(current.startedAt)}</dd></div><div><dt>驱动</dt><dd>{formatValue(current.driverId)}</dd></div><div><dt>关联编号</dt><dd className="mono-value">{formatValue(current.correlationId)}</dd></div></dl>
        <ol className="pipeline-chain" aria-label="实际处理阶段">{steps.map((item, index) => <li key={`${String(item.stage)}-${index}`}><button type="button" aria-pressed={stepIndex === index} onClick={() => setStepIndex(index)}><span>{pipelineStageName(item.stage)}</span><StatusText status={item.outcome === 'Succeeded' ? 'Succeeded' : item.outcome === 'Failed' ? 'Failed' : 'Pending'} label={item.outcome === 'Succeeded' ? '通过' : item.outcome === 'Failed' ? '失败' : pipelineStateName(item.outcome)} /></button>{index < steps.length - 1 ? <ChevronRight aria-hidden="true" /> : null}</li>)}</ol>
        {step ? <div className="pipeline-step"><div className="section-heading-row"><h4>{pipelineStageName(step.stage)}</h4><span>{Number(step.durationMilliseconds).toFixed(2)} ms</span></div>{step.message ? <Notice tone={step.outcome === 'Failed' ? 'danger' : 'warning'}>{String(step.message)}{step.code ? <code>{String(step.code)}</code> : null}</Notice> : null}<div className="pipeline-values"><Payload title="输入" value={step.input} /><Payload title="输出" value={step.output} /></div></div> : null}
      </div> : null}
    </LoadingTable> : <EmptyState label="选择记录查看经过的阶段" />}
  </section>;
}

function Payload({ title, value }: { title: string; value: unknown }) {
  let text = value ? String(value) : '此阶段未记录载荷';
  if (value) { try { text = JSON.stringify(JSON.parse(String(value)), null, 2); } catch { /* Raw diagnostics stay text. */ } }
  return <section><h4>{title}</h4><pre>{text}</pre></section>;
}
