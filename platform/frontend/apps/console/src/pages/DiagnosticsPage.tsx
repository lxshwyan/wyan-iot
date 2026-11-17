import { DiscoveryCandidatesPanel } from '../components/DiscoveryCandidatesPanel';
import { DataPipelinePanel } from '../components/DataPipelinePanel';
import { useEffect, useMemo, useState } from 'react';
import { Activity, Ban, Download, Plus, RefreshCw, Square, Wrench } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { SchemaForm, createSchemaDefaults, validateSchemaValue, type JsonObject } from '../components/SchemaForm';
import { commandRiskLabel, isHighRiskFunction, profileFunctions, type ProfileFunctionDefinition } from '../components/ProfileCapabilities';
import { DataTable, EmptyState, FormField, LoadingTable, MetricCard, Modal, Notice, PageHeader, StatusText, SubmitForm, formatDate, formatValue, type TableColumn } from '../components/ProductUI';

type DiagnosticTab = 'pipeline' | 'device' | 'commissioning' | 'system';

export function DiagnosticsPage() {
  const [tab, setTab] = useState<DiagnosticTab>('pipeline');
  return <>
    <PageHeader title="诊断工具" description="限时设备 Trace、现场调试与平台运行状态" />
    <div className="section-tabs section-tabs--spaced" role="tablist">
      <button role="tab" aria-selected={tab === 'pipeline'} data-active={tab === 'pipeline'} onClick={() => setTab('pipeline')}>数据链路</button>
      <button role="tab" aria-selected={tab === 'device'} data-active={tab === 'device'} onClick={() => setTab('device')}>协议抓包</button>
      <button role="tab" aria-selected={tab === 'commissioning'} data-active={tab === 'commissioning'} onClick={() => setTab('commissioning')}>现场调试</button>
      <button role="tab" aria-selected={tab === 'system'} data-active={tab === 'system'} onClick={() => setTab('system')}>系统状态</button>
    </div>
    {tab === 'pipeline' ? <DataPipelinePanel /> : tab === 'device' ? <DeviceDiagnostics /> : tab === 'commissioning' ? <DeviceCommissioning /> : <SystemDiagnostics />}
  </>;
}

function DeviceDiagnostics() {
  const platform = usePlatform(); const tenantId = platform.tenantId;
  const [createOpen, setCreateOpen] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [selectedSessionId, setSelectedSessionId] = useState('');
  const [selectedTrace, setSelectedTrace] = useState<DataRow | null>(null);
  const [draft, setDraft] = useState({ deviceId: '', durationSeconds: '300', maxEntries: '200' });
  const devices = useApiQuery<DataRow[]>((signal) => platform.api.requestAll(`/api/v1/devices?tenantId=${encodeURIComponent(tenantId)}&limit=200`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const sessions = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/device-diagnostics/sessions?tenantId=${encodeURIComponent(tenantId)}&limit=100`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const detail = useApiQuery<DataRow>((signal) => platform.api.request(`/api/v1/device-diagnostics/sessions/${encodeURIComponent(selectedSessionId)}?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId, selectedSessionId], Boolean(tenantId && selectedSessionId));
  const deviceNames = useMemo(() => new Map((devices.data ?? []).map((device) => [String(device.id), `${String(device.name)} · ${String(device.externalId)}`])), [devices.data]);
  const sessionRows: DataRow[] = (sessions.data ?? []).map((session) => ({ ...session, deviceName: deviceNames.get(String(session.deviceId)) ?? String(session.deviceId) }));
  const current = detail.data?.session as DataRow | undefined;
  const traces = (detail.data?.traces as DataRow[] | undefined) ?? [];
  const policy = (detail.data?.policy as DataRow | undefined) ?? {};
  const diagnosableDevices = (devices.data ?? []).filter((device) => device.connectionMode === 'DriverManaged' && device.lifecycleStatus === 'Active' && !device.parentDeviceId);

  useEffect(() => {
    if (current?.status !== 'Running') return undefined;
    const timer = window.setInterval(() => { detail.reload(); sessions.reload(); }, 2_000);
    return () => window.clearInterval(timer);
  }, [current?.status, detail.reload, sessions.reload]);

  async function startSession() {
    setSubmitting(true); setError(null);
    try {
      const session = await platform.api.request<DataRow>('/api/v1/device-diagnostics/sessions', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ tenantId, deviceId: draft.deviceId, durationSeconds: Number(draft.durationSeconds), maxEntries: Number(draft.maxEntries) }),
      });
      setCreateOpen(false); setSelectedSessionId(String(session.id)); sessions.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '无法创建诊断会话'); }
    finally { setSubmitting(false); }
  }

  async function stopSession() {
    if (!selectedSessionId) return;
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/device-diagnostics/sessions/${selectedSessionId}/stop?tenantId=${encodeURIComponent(tenantId)}`, { method: 'POST' });
      detail.reload(); sessions.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '无法停止诊断会话'); }
    finally { setSubmitting(false); }
  }

  async function exportSession() {
    if (!selectedSessionId) return;
    setSubmitting(true); setError(null);
    try {
      const value = await platform.api.request<DataRow>(`/api/v1/device-diagnostics/sessions/${selectedSessionId}/export?tenantId=${encodeURIComponent(tenantId)}`);
      const url = URL.createObjectURL(new Blob([JSON.stringify(value, null, 2)], { type: 'application/json' }));
      const anchor = document.createElement('a'); anchor.href = url; anchor.download = `device-diagnostic-${selectedSessionId}.json`; anchor.click(); URL.revokeObjectURL(url);
    } catch (reason) { setError(reason instanceof Error ? reason.message : '无法导出诊断证据'); }
    finally { setSubmitting(false); }
  }

  function openCreate() {
    const first = diagnosableDevices[0];
    setDraft({ deviceId: String(first?.id ?? ''), durationSeconds: '300', maxEntries: '200' });
    setError(null); setCreateOpen(true);
  }

  const sessionColumns: readonly TableColumn[] = [
    { key: 'deviceName', label: '设备' },
    { key: 'status', label: '状态', render: (row) => <StatusText status={row.status} /> },
    { key: 'entryCount', label: 'Trace', render: (row) => `${formatValue(row.entryCount)} / ${formatValue(row.maxEntries)}` },
    { key: 'createdAt', label: '开始时间', render: (row) => formatDate(row.createdAt) },
    { key: 'expiresAt', label: '采集截止', render: (row) => formatDate(row.expiresAt) },
    { key: 'createdBy', label: '发起人' },
  ];
  const traceColumns: readonly TableColumn[] = [
    { key: 'sequence', label: '#' },
    { key: 'operationKind', label: '阶段', render: (row) => operationLabel(row.operationKind) },
    { key: 'capturedAt', label: '时间', render: (row) => formatDate(row.capturedAt) },
    { key: 'pointIds', label: '点位', render: (row) => formatPointIds(row.pointIds) },
    { key: 'durationMilliseconds', label: '耗时', render: (row) => `${Number(row.durationMilliseconds ?? 0).toFixed(1)} ms` },
    { key: 'succeeded', label: '结果', render: (row) => <StatusText status={row.succeeded ? 'Succeeded' : 'Failed'} /> },
    { key: 'correlationId', label: '关联 ID' },
  ];
  const activeCount = sessionRows.filter((item) => item.status === 'Running').length;
  const failedTraceCount = traces.filter((item) => item.succeeded === false).length;

  return <div className="diagnostic-workspace">
    <div className="section-heading-row"><div><h2 className="panel-title">限时诊断会话</h2><p className="section-description">仅显示已启用的驱动托管直连设备；没有运行中的 Gateway 实例时系统会拒绝创建空会话。</p></div><div className="inline-actions"><Button variant="secondary" onClick={() => { sessions.reload(); detail.reload(); }}><RefreshCw />刷新</Button><Button onClick={openCreate} disabled={!diagnosableDevices.length}><Plus />开始诊断</Button></div></div>
    {error ? <Notice tone="danger">{error}</Notice> : null}
    <section className="summary-grid diagnostic-summary"><MetricCard label="进行中" value={activeCount} tone={activeCount ? 'warning' : 'healthy'} /><MetricCard label="会话总数" value={sessionRows.length} /><MetricCard label="当前 Trace" value={traces.length} /><MetricCard label="当前错误" value={failedTraceCount} tone={failedTraceCount ? 'danger' : 'healthy'} /></section>
    <LoadingTable loading={sessions.loading || devices.loading} error={sessions.error ?? devices.error}><DataTable rows={sessionRows} columns={sessionColumns} onRowClick={(row) => setSelectedSessionId(String(row.id))} empty="暂无设备诊断会话" /></LoadingTable>

    {selectedSessionId ? <section className="diagnostic-trace-section">
      <div className="section-heading-row"><div><h2 className="panel-title">Trace 证据</h2><p className="section-description">{deviceNames.get(String(current?.deviceId)) ?? '正在加载设备'} · 每 2 秒刷新进行中的会话</p></div><div className="inline-actions">{current?.status === 'Running' ? <Button variant="secondary" disabled={submitting} onClick={() => void stopSession()}><Square />停止采集</Button> : null}<Button variant="secondary" disabled={submitting || !current} onClick={() => void exportSession()}><Download />导出 JSON</Button></div></div>
      {detail.error ? <Notice tone="danger">{detail.error}</Notice> : null}
      {current ? <div className="diagnostic-session-strip"><StatusText status={current.status} /><span>Trace {formatValue(current.entryCount)} / {formatValue(current.maxEntries)}</span><span>采集截止 {formatDate(current.expiresAt)}</span><span>24 小时后自动清理 {formatDate(current.purgeAt)}</span></div> : null}
      <LoadingTable loading={detail.loading} error={null}><DataTable rows={traces} columns={traceColumns} onRowClick={setSelectedTrace} empty={current?.status === 'Running' ? '等待设备下一次轮询、上报或命令' : '该会话没有采集到 Trace'} /></LoadingTable>
      {current ? <aside className="diagnostic-footnote"><strong>边界</strong><span>报文最多 {formatValue(policy.frameBytes)} 字节，载荷最多 {formatValue(policy.payloadCharacters)} 字符；超限内容截断并保留 SHA-256。凭据字段统一脱敏，过期会话不再采集。</span></aside> : null}
    </section> : <EmptyState label="选择一条会话查看 Trace" detail="Trace 会把轮询、主动上报、命令和回读证据放在同一条时间线上。" />}

    <Modal open={createOpen} title="开始设备诊断" description="诊断只在所选时间窗口内采集，不会修改设备配置或主动下发命令。" onClose={() => setCreateOpen(false)} footer={<><Button variant="secondary" onClick={() => setCreateOpen(false)}>取消</Button><Button disabled={submitting || !draft.deviceId} onClick={() => void startSession()}><Activity />{submitting ? '创建中' : '开始采集'}</Button></>}>
      <SubmitForm onSubmit={startSession}><FormField label="设备" wide><select value={draft.deviceId} onChange={(event) => setDraft({ ...draft, deviceId: event.target.value })}><option value="">请选择设备</option>{diagnosableDevices.map((device) => <option key={String(device.id)} value={String(device.id)}>{String(device.name)} · {String(device.externalId)}</option>)}</select></FormField><FormField label="采集时长"><select value={draft.durationSeconds} onChange={(event) => setDraft({ ...draft, durationSeconds: event.target.value })}><option value="60">1 分钟</option><option value="300">5 分钟（推荐）</option><option value="600">10 分钟</option><option value="900">15 分钟</option></select></FormField><FormField label="Trace 上限"><select value={draft.maxEntries} onChange={(event) => setDraft({ ...draft, maxEntries: event.target.value })}><option value="50">50 条</option><option value="200">200 条（推荐）</option><option value="500">500 条</option></select></FormField></SubmitForm>{error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>

    <Modal open={Boolean(selectedTrace)} title={`Trace #${formatValue(selectedTrace?.sequence)}`} description={`${operationLabel(selectedTrace?.operationKind)} · ${formatDate(selectedTrace?.capturedAt)}`} onClose={() => setSelectedTrace(null)} wide>
      {selectedTrace ? <div className="trace-detail">
        <dl className="definition-grid"><div><dt>结果</dt><dd><StatusText status={selectedTrace.succeeded ? 'Succeeded' : 'Failed'} /></dd></div><div><dt>耗时</dt><dd>{Number(selectedTrace.durationMilliseconds ?? 0).toFixed(3)} ms</dd></div><div><dt>点位</dt><dd>{formatPointIds(selectedTrace.pointIds)}</dd></div><div><dt>关联 ID</dt><dd className="mono-value">{formatValue(selectedTrace.correlationId)}</dd></div><div><dt>错误码</dt><dd>{formatValue(selectedTrace.errorCode)}</dd></div><div><dt>错误原因</dt><dd>{formatValue(selectedTrace.errorMessage)}</dd></div></dl>
        <TracePayload title="下行请求" value={selectedTrace.requestFrame} />
        <TracePayload title="上行响应" value={selectedTrace.responseFrame} />
        <TracePayload title="驱动解码值" value={selectedTrace.decodedPayload} />
        <TracePayload title="Profile 转换值" value={selectedTrace.transformedPayload} />
      </div> : null}
    </Modal>
  </div>;
}

function TracePayload({ title, value }: { title: string; value: unknown }) {
  if (value === null || value === undefined || value === '') return <section className="trace-payload trace-payload--empty"><h3>{title}</h3><span>本阶段没有该项数据</span></section>;
  return <section className="trace-payload"><h3>{title}</h3><pre>{prettyPayload(value)}</pre></section>;
}

function DeviceCommissioning() {
  const platform = usePlatform(); const tenantId = platform.tenantId;
  const [createOpen, setCreateOpen] = useState(false);
  const [selectedRunId, setSelectedRunId] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [draft, setDraft] = useState({ deviceId: '', timeoutSeconds: '180', commandType: '' });
  const [pointIds, setPointIds] = useState<string[]>([]);
  const [parameters, setParameters] = useState<JsonObject>({});
  const [confirmed, setConfirmed] = useState(false);
  const devices = useApiQuery<DataRow[]>(async (signal) => {
    return platform.api.requestAll<DataRow>(`/api/v1/devices?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal });
  }, [platform.api, tenantId], Boolean(tenantId));
  const profiles = useApiQuery<DataRow[]>(async (signal) => {
    return platform.api.requestAll<DataRow>(`/api/v1/products/?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal });
  }, [platform.api, tenantId], Boolean(tenantId));
  const runs = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/device-commissioning/runs?tenantId=${encodeURIComponent(tenantId)}&limit=100`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const detail = useApiQuery<DataRow>((signal) => platform.api.request(`/api/v1/device-commissioning/runs/${encodeURIComponent(selectedRunId)}?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId, selectedRunId], Boolean(tenantId && selectedRunId));
  const profilesById = useMemo(() => new Map((profiles.data ?? []).map((profile) => [String(profile.id), profile])), [profiles.data]);
  const deviceNames = useMemo(() => new Map((devices.data ?? []).map((device) => [String(device.id), `${String(device.name)} · ${String(device.externalId)}`])), [devices.data]);
  const eligibleDevices = useMemo(() => (devices.data ?? []).filter((device) => {
    const profile = profilesById.get(String(device.productProfileId));
    return device.connectionMode === 'DriverManaged' && !device.parentDeviceId
      && ['Provisioning', 'Active'].includes(String(device.lifecycleStatus))
      && profile && ['Published', 'Deprecated'].includes(String(profile.status))
      && readableProfilePoints(profile).length > 0;
  }), [devices.data, profilesById]);
  const selectedDevice = eligibleDevices.find((device) => String(device.id) === draft.deviceId) ?? null;
  const selectedProfile = selectedDevice ? profilesById.get(String(selectedDevice.productProfileId)) ?? null : null;
  const readablePoints = readableProfilePoints(selectedProfile);
  const availableCommands = selectedDevice?.lifecycleStatus === 'Active' ? profileFunctions(selectedProfile) : [];
  const selectedCommand = availableCommands.find((item) => item.functionId === draft.commandType) ?? null;
  const highRisk = isHighRiskFunction(selectedCommand);
  const current = detail.data?.run as DataRow | undefined;
  const currentStages = (current?.stages as DataRow[] | undefined) ?? [];
  const runRows: DataRow[] = (runs.data ?? []).map((run): DataRow => ({
    ...run,
    deviceName: deviceNames.get(String(run.deviceId)) ?? String(run.deviceId),
    currentStage: commissioningCurrentStage(run.stages),
  }));
  const activeCount = runRows.filter((run) => ['Queued', 'Running'].includes(String(run.status))).length;
  const succeededCount = runRows.filter((run) => run.status === 'Succeeded').length;
  const failedCount = runRows.filter((run) => ['Failed', 'Expired'].includes(String(run.status))).length;

  useEffect(() => {
    if (!runRows.some((run) => ['Queued', 'Running'].includes(String(run.status)))) return undefined;
    const timer = window.setInterval(() => { runs.reload(); detail.reload(); }, 1_000);
    return () => window.clearInterval(timer);
  }, [runRows.some((run) => ['Queued', 'Running'].includes(String(run.status))), runs.reload, detail.reload]);

  const columns: readonly TableColumn[] = [
    { key: 'deviceName', label: '设备' },
    { key: 'status', label: '结果', render: (row) => <StatusText status={row.status} /> },
    { key: 'currentStage', label: '当前阶段' },
    { key: 'pointIds', label: '读取点位', render: (row) => formatPointIds(row.pointIds) },
    { key: 'createdAt', label: '发起时间', render: (row) => formatDate(row.createdAt) },
    { key: 'createdBy', label: '发起人' },
  ];

  function selectDevice(deviceId: string) {
    const device = eligibleDevices.find((item) => String(item.id) === deviceId) ?? null;
    const profile = device ? profilesById.get(String(device.productProfileId)) ?? null : null;
    setDraft({ ...draft, deviceId, commandType: '' });
    setPointIds(readableProfilePoints(profile).slice(0, 5).map((point) => String(point.pointId)));
    setParameters({}); setConfirmed(false); setError(null);
  }

  function selectCommand(item: ProfileFunctionDefinition | null) {
    setDraft({ ...draft, commandType: item?.functionId ?? '' });
    setParameters(createSchemaDefaults(item?.inputSchema));
    setConfirmed(false); setError(null);
  }

  function togglePoint(pointId: string) {
    setPointIds((currentIds) => currentIds.includes(pointId)
      ? currentIds.filter((item) => item !== pointId)
      : currentIds.length >= 20 ? currentIds : [...currentIds, pointId]);
  }

  function openCreate() {
    const first = eligibleDevices[0];
    setCreateOpen(true);
    setDraft({ deviceId: String(first?.id ?? ''), timeoutSeconds: '180', commandType: '' });
    const profile = first ? profilesById.get(String(first.productProfileId)) ?? null : null;
    setPointIds(readableProfilePoints(profile).slice(0, 5).map((point) => String(point.pointId)));
    setParameters({}); setConfirmed(false); setError(null);
  }

  async function startRun() {
    if (!draft.deviceId || pointIds.length === 0 || (highRisk && !confirmed)) return;
    if (selectedCommand) {
      const validation = validateSchemaValue(selectedCommand.inputSchema, parameters);
      if (validation.length) { setError(validation.join(' ')); return; }
    }
    setSubmitting(true); setError(null);
    try {
      const run = await platform.api.request<DataRow>('/api/v1/device-commissioning/runs', {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          ...(highRisk && selectedCommand ? { 'X-Control-Confirmation': selectedCommand.functionId } : {}),
        },
        body: JSON.stringify({
          tenantId, deviceId: draft.deviceId, pointIds, timeoutSeconds: Number(draft.timeoutSeconds),
          commandType: selectedCommand?.functionId ?? null,
          commandParameters: selectedCommand ? parameters : null,
        }),
      });
      setCreateOpen(false); setSelectedRunId(String(run.id)); runs.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '无法开始现场调试'); }
    finally { setSubmitting(false); }
  }

  async function cancelRun() {
    if (!selectedRunId) return;
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/device-commissioning/runs/${encodeURIComponent(selectedRunId)}/cancel?tenantId=${encodeURIComponent(tenantId)}`, { method: 'POST' });
      detail.reload(); runs.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '无法取消现场调试'); }
    finally { setSubmitting(false); }
  }

  return <div className="diagnostic-workspace commissioning-workspace">
    <div className="section-heading-row"><div><h2 className="panel-title">连接测试与现场调试</h2><p className="section-description">从配置预检到真实点位读取逐步验证；待启用设备使用一次性连接，已启用设备复用正式驱动。</p></div><div className="inline-actions"><Button variant="secondary" onClick={() => { runs.reload(); detail.reload(); }}><RefreshCw />刷新</Button><Button onClick={openCreate} disabled={!eligibleDevices.length}><Wrench />开始调试</Button></div></div>
    {error ? <Notice tone="danger">{error}</Notice> : null}
    <section className="summary-grid diagnostic-summary"><MetricCard label="进行中" value={activeCount} tone={activeCount ? 'warning' : 'healthy'} /><MetricCard label="已通过" value={succeededCount} tone="healthy" /><MetricCard label="未通过" value={failedCount} tone={failedCount ? 'danger' : 'neutral'} /><MetricCard label="可调试设备" value={eligibleDevices.length} /></section>
    <LoadingTable loading={runs.loading || devices.loading || profiles.loading} error={runs.error ?? devices.error ?? profiles.error}><DataTable rows={runRows} columns={columns} onRowClick={(row) => setSelectedRunId(String(row.id))} empty="暂无现场调试记录" /></LoadingTable>

    <DiscoveryCandidatesPanel />
    {selectedRunId ? <section className="commissioning-detail">
      <div className="section-heading-row"><div><h2 className="panel-title">调试过程</h2><p className="section-description">{deviceNames.get(String(current?.deviceId)) ?? '正在加载设备'} · 每一步保留耗时、证据和失败处理建议</p></div>{current && ['Queued', 'Running'].includes(String(current.status)) ? <Button variant="secondary" onClick={() => void cancelRun()} disabled={submitting}><Ban />取消调试</Button> : null}</div>
      {detail.error ? <Notice tone="danger">{detail.error}</Notice> : null}
      {current ? <div className="diagnostic-session-strip"><StatusText status={current.status} /><span>{formatPointIds(current.pointIds)}</span><span>最晚结束 {formatDate(current.expiresAt)}</span><span>证据清理 {formatDate(current.purgeAt)}</span></div> : null}
      <div className="commissioning-timeline">{currentStages.map((stage, index) => <article className="commissioning-stage" data-status={String(stage.status).toLocaleLowerCase()} key={`${String(stage.kind)}-${index}`}>
        <div className="commissioning-stage__rail"><span>{index + 1}</span></div>
        <div className="commissioning-stage__body"><header><div><strong>{commissioningStageLabel(stage.kind)}</strong><small>{formatValue(stage.summary)}</small></div><StatusText status={stage.status} /></header>
          <div className="commissioning-stage__meta"><span>耗时 {stage.durationMilliseconds === null || stage.durationMilliseconds === undefined ? '—' : `${Number(stage.durationMilliseconds).toFixed(1)} ms`}</span><span>结束 {formatDate(stage.endedAt)}</span></div>
          {stage.errorMessage ? <Notice tone="danger">{formatValue(stage.errorMessage)}</Notice> : null}
          {stage.remediation ? <div className="commissioning-remediation"><strong>建议处理</strong><span>{formatValue(stage.remediation)}</span></div> : null}
          {stage.evidence ? <TracePayload title="阶段证据" value={stage.evidence} /> : null}
        </div>
      </article>)}</div>
      {current?.errorMessage ? <Notice tone="danger">{formatValue(current.errorMessage)}</Notice> : null}
    </section> : <EmptyState label="选择一条调试记录查看过程" detail="调试过程会明确停在哪一步，以及下一步应检查什么。" />}

    <Modal open={createOpen} title="现场调试向导" description="系统已根据设备 Profile 选择默认步骤；通常只需确认设备和读取点位。" onClose={() => setCreateOpen(false)} wide footer={<><Button variant="secondary" onClick={() => setCreateOpen(false)}>取消</Button><Button onClick={() => void startRun()} disabled={submitting || !draft.deviceId || pointIds.length === 0 || (highRisk && !confirmed)}><Activity />{submitting ? '正在创建' : '开始调试'}</Button></>}>
      <SubmitForm onSubmit={startRun}>
        <FormField label="设备" wide><select value={draft.deviceId} onChange={(event) => selectDevice(event.target.value)}><option value="">请选择设备</option>{eligibleDevices.map((device) => <option key={String(device.id)} value={String(device.id)}>{String(device.name)} · {String(device.externalId)} · {device.lifecycleStatus === 'Active' ? '已启用' : '待启用'}</option>)}</select></FormField>
        <FormField label="调试时限"><select value={draft.timeoutSeconds} onChange={(event) => setDraft({ ...draft, timeoutSeconds: event.target.value })}><option value="60">1 分钟</option><option value="180">3 分钟（推荐）</option><option value="300">5 分钟</option><option value="600">10 分钟</option></select></FormField>
        <FormField label="命令回路"><select value={draft.commandType} onChange={(event) => selectCommand(availableCommands.find((item) => item.functionId === event.target.value) ?? null)} disabled={selectedDevice?.lifecycleStatus !== 'Active'}><option value="">不执行命令（推荐）</option>{availableCommands.map((item) => <option key={item.functionId} value={item.functionId}>{item.name} · {commandRiskLabel(item.riskLevel)}</option>)}</select></FormField>
        <FormField label={`读取点位（${pointIds.length}/20）`} wide><div className="commissioning-point-picker">{readablePoints.map((point) => <label key={String(point.pointId)}><input type="checkbox" checked={pointIds.includes(String(point.pointId))} onChange={() => togglePoint(String(point.pointId))} /><span><strong>{String(point.name)}</strong><small>{String(point.pointId)}{point.unit ? ` · ${String(point.unit)}` : ''}</small></span></label>)}</div></FormField>
        {selectedCommand ? <FormField label="命令策略" wide><div className="control-policy"><span data-risk={String(selectedCommand.riskLevel).toLocaleLowerCase()}>{commandRiskLabel(selectedCommand.riskLevel)}</span><small>通过正式权限、幂等、调度和回读链路，不直接调用驱动。</small></div></FormField> : null}
        {selectedCommand ? <div className="form-field--wide"><SchemaForm key={selectedCommand.functionId} schemaText={selectedCommand.inputSchema} value={parameters} onChange={setParameters} emptyText="该测试命令无需参数。" /></div> : null}
        {highRisk ? <label className="confirmation-row form-field--wide control-confirmation"><input type="checkbox" checked={confirmed} onChange={(event) => setConfirmed(event.target.checked)} /><span>我确认在现场调试中执行“{selectedCommand?.name}”</span></label> : null}
      </SubmitForm>
      {selectedDevice?.lifecycleStatus !== 'Active' ? <Notice tone="info">待启用设备只执行配置、驱动、连接和点位读取，不允许测试控制命令。</Notice> : null}
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
  </div>;
}

function SystemDiagnostics() {
  const platform = usePlatform(); const tenantId = platform.tenantId; const [selected, setSelected] = useState<DataRow | null>(null);
  const query = useApiQuery<DataRow>((signal) => platform.api.request(`/api/v1/operations/summary?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const resources = (query.data?.resources as DataRow | undefined) ?? {}; const queues = (query.data?.queues as DataRow | undefined) ?? {}; const dependencies = (query.data?.dependencies as DataRow[] | undefined) ?? []; const gateways = (query.data?.gateways as DataRow[] | undefined) ?? []; const persistence = (query.data?.persistence as DataRow | undefined) ?? {}; const persistenceProviders = (persistence.providers as DataRow[] | undefined) ?? []; const activePersistence = (persistence.active as DataRow | undefined) ?? {};
  const queueRows: DataRow[] = Object.entries(queues).map(([name, value]) => ({ id: name, name: queueLabel(name), value, status: Number(value) > 0 && ['failedCommands', 'deadLetterWebhooks', 'deadLetterDataSinks'].includes(name) ? 'Failed' : Number(value) > 0 ? 'Warning' : 'Healthy' }));
  const dependencyColumns: readonly TableColumn[] = [{ key: 'name', label: '依赖' }, { key: 'status', label: '状态', render: (row) => <StatusText status={row.status} /> }, { key: 'durationMs', label: '耗时（ms）' }, { key: 'error', label: '错误' }];
  const gatewayColumns: readonly TableColumn[] = [
    { key: 'gatewayId', label: '网关' }, { key: 'host', label: '主机', render: (row) => formatValue((row.host as DataRow | undefined)?.hostName) },
    { key: 'cpu', label: 'CPU', render: (row) => `${formatValue((row.host as DataRow | undefined)?.cpuLoadPercent)}%` }, { key: 'memory', label: '工作集', render: (row) => formatBytes((row.host as DataRow | undefined)?.workingSetBytes) },
    { key: 'disk', label: '磁盘可用', render: (row) => formatBytes((row.host as DataRow | undefined)?.diskFreeBytes) }, { key: 'instances', label: '实例', render: (row) => `${formatValue(row.instanceCount)} / 故障 ${formatValue(row.faultedInstances)}` },
    { key: 'latency', label: '上报耗时', render: (row) => `${formatValue((row.host as DataRow | undefined)?.reportStoreLatencyMilliseconds)} ms` }, { key: 'heartbeatAt', label: '最后心跳', render: (row) => formatDate(row.heartbeatAt) },
  ];
  const persistenceColumns: readonly TableColumn[] = [{ key: 'displayName', label: '数据库' }, { key: 'engineFamily', label: '兼容族' }, { key: 'certification', label: '认证状态', render: (row) => <span className="inline-status"><StatusText status={persistenceStatus(row.certification)} />{persistenceLabel(row.certification)}</span> }, { key: 'testedVersion', label: '已测版本' }, { key: 'selectable', label: '可启动', render: (row) => row.selectable === true ? '是' : '否' }, { key: 'compatibilityContract', label: '边界说明' }];
  return <div className="diagnostic-workspace">
    <div className="section-heading-row"><div><h2 className="panel-title">平台运行状态</h2><p className="section-description">依赖就绪、积压、死信和网关资源，不替代长期指标平台。</p></div><div className="inline-actions"><span className="diagnostic-captured-at">采样于 {formatDate(query.data?.capturedAt)}</span><Button variant="secondary" onClick={query.reload}><RefreshCw />刷新</Button></div></div>
    {query.error ? <Notice tone="danger">{query.error}</Notice> : null}
    <section className="summary-grid"><MetricCard label="就绪状态" value={formatValue(query.data?.readiness ?? '加载中')} tone={query.data?.readiness === 'Healthy' ? 'healthy' : 'danger'} /><MetricCard label="设备网关" value={formatValue(query.data?.gatewayStatus ?? '加载中')} note={`${gateways.length} 个活动网关`} tone={query.data?.gatewayStatus === 'RequiredMissing' ? 'danger' : query.data?.gatewayStatus === 'Connected' ? 'healthy' : 'neutral'} /><MetricCard label="数据库" value={formatValue(activePersistence.displayName ?? '加载中')} note={persistenceLabel(activePersistence.certification)} tone={activePersistence.certification === 'ReferenceCertified' ? 'healthy' : 'neutral'} /><MetricCard label="设备" value={formatValue(resources.devices ?? 0)} /><MetricCard label="活动告警" value={formatValue(resources.activeAlarms ?? 0)} tone={Number(resources.activeAlarms) ? 'warning' : 'healthy'} /><MetricCard label="投递死信" value={Number(queues.deadLetterWebhooks ?? 0) + Number(queues.deadLetterDataSinks ?? 0)} tone={Number(queues.deadLetterWebhooks ?? 0) + Number(queues.deadLetterDataSinks ?? 0) ? 'danger' : 'healthy'} /></section>
    <div className="detail-two-column"><section><h2 className="panel-title">依赖健康</h2><LoadingTable loading={query.loading} error={null}><DataTable rows={dependencies} columns={dependencyColumns} onRowClick={setSelected} empty="当前运行模式没有外部就绪依赖" /></LoadingTable></section><section><h2 className="panel-title">队列与积压</h2><LoadingTable loading={query.loading} error={null}><DataTable rows={queueRows} columns={[{ key: 'name', label: '指标' }, { key: 'value', label: '数量' }, { key: 'status', label: '状态', render: (row) => <StatusText status={row.status} /> }]} empty="暂无积压指标" /></LoadingTable></section></div>
    <section><h2 className="panel-title">网关主机资源</h2><LoadingTable loading={query.loading} error={null}><DataTable rows={gateways} columns={gatewayColumns} empty="暂无活动网关心跳" /></LoadingTable></section>
    <section><h2 className="panel-title">数据库适配与认证</h2><LoadingTable loading={query.loading} error={null}><DataTable rows={persistenceProviders} columns={persistenceColumns} empty="暂无数据库适配信息" /></LoadingTable></section>
    <aside className="diagnostic-footnote"><strong>统计口径</strong><span>{formatValue(persistence.policy)} 诊断窗口上限：命令 1,000、批次 500、告警 1,000、每类投递 1,000。</span></aside>
    <Modal open={Boolean(selected)} title={String(selected?.name ?? '')} description="依赖健康检查详情" onClose={() => setSelected(null)}><dl className="definition-grid"><div><dt>状态</dt><dd><StatusText status={selected?.status} /></dd></div><div><dt>耗时</dt><dd>{formatValue(selected?.durationMs)} ms</dd></div><div><dt>错误</dt><dd>{formatValue(selected?.error)}</dd></div><div><dt>说明</dt><dd>{formatValue(selected?.description)}</dd></div><div><dt>标签</dt><dd>{formatValue(selected?.tags)}</dd></div></dl></Modal>
  </div>;
}

export function diagnosticOperationLabel(value: unknown) {
  return ({
    1: '轮询', 2: '主动上报', 3: '命令下发', 4: '状态回读',
    Poll: '轮询', Push: '主动上报', Command: '命令下发', Readback: '状态回读',
  } as Record<string, string>)[String(value)] ?? formatValue(value);
}
export function commissioningStageLabel(value: unknown) {
  return ({
    1: '配置预检',
    2: '驱动匹配',
    3: '建立连接',
    4: '真实点位读取',
    5: '命令与回读',
    6: '设备发现',
    ConfigurationPrecheck: '配置预检',
    DriverResolution: '驱动匹配',
    Connection: '建立连接',
    Discovery: '设备发现',
    PointRead: '真实点位读取',
    CommandRoundtrip: '命令与回读',
  } as Record<string, string>)[String(value)] ?? formatValue(value);
}
function commissioningCurrentStage(value: unknown) {
  if (!Array.isArray(value)) return '等待执行';
  const stages = value as DataRow[];
  const active = stages.find((stage) => stage.status === 'Running')
    ?? stages.find((stage) => stage.status === 'Failed')
    ?? [...stages].reverse().find((stage) => stage.status === 'Passed');
  return active ? commissioningStageLabel(active.kind) : '等待执行';
}
function readableProfilePoints(profile: DataRow | null | undefined): DataRow[] {
  if (!profile) return [];
  const values = (profile.properties as DataRow[] | undefined) ?? [];
  const unique = new Map<string, DataRow>();
  values.forEach((point) => {
    const access = String(point.accessMode ?? '');
    if (access.includes('Read') && !unique.has(String(point.pointId))) unique.set(String(point.pointId), point);
  });
  return [...unique.values()];
}
function operationLabel(value: unknown) { return diagnosticOperationLabel(value); }
function formatPointIds(value: unknown) { return Array.isArray(value) ? value.length > 3 ? `${value.slice(0, 3).join('、')} 等 ${value.length} 项` : value.join('、') || '无点位' : formatValue(value); }
function prettyPayload(value: unknown): string { if (typeof value !== 'string') return JSON.stringify(value, null, 2); try { return JSON.stringify(JSON.parse(value), null, 2); } catch { return value; } }
function queueLabel(name: string) { const labels: Record<string, string> = { acceptedCommands: '等待发送命令', runningCommands: '执行中命令', failedCommands: '失败命令', commandBatches: '批量任务', pendingWebhooks: '等待 Webhook', deadLetterWebhooks: 'Webhook 死信', pendingDataSinks: '等待数据目标', deadLetterDataSinks: '数据目标死信' }; return labels[name] ?? name; }
function formatBytes(value: unknown): string { const bytes = Number(value); if (!Number.isFinite(bytes) || bytes < 0) return '暂无'; if (bytes < 1024) return `${bytes} B`; const units = ['KiB', 'MiB', 'GiB', 'TiB']; let current = bytes / 1024; let unit = 0; while (current >= 1024 && unit < units.length - 1) { current /= 1024; unit++; } return `${current.toFixed(current >= 10 ? 1 : 2)} ${units[unit]}`; }
function persistenceLabel(value: unknown): string { const labels: Record<string, string> = { ReferenceCertified: '参考实现已认证', DevelopmentOnly: '仅开发测试', AdapterRequired: '待独立适配认证' }; return labels[String(value)] ?? formatValue(value); }
function persistenceStatus(value: unknown): string { return value === 'ReferenceCertified' ? 'Healthy' : value === 'DevelopmentOnly' ? 'Warning' : 'Unavailable'; }
