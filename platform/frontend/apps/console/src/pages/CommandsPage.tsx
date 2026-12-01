import { useEffect, useMemo, useState } from 'react';
import { Ban, Play, RefreshCw, Send } from 'lucide-react';
import { Button, Card } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { DeviceScopePicker } from '../components/DeviceScopePicker';
import { SchemaForm, createSchemaDefaults, validateSchemaValue, type JsonObject } from '../components/SchemaForm';
import {
  commandRiskLabel,
  isHighRiskFunction,
  profileFunctions,
  type ProfileFunctionDefinition,
} from '../components/ProfileCapabilities';
import {
  ConfirmAction,
  DataTable,
  FormField,
  LoadingTable,
  MetricCard,
  Modal,
  Notice,
  PageHeader,
  StatusText,
  SubmitForm,
  TableToolbar,
  formatDate,
  formatValue,
  type TableColumn,
} from '../components/ProductUI';
import { resolveTimeRange, type TimeRangePreset } from './data-control-filters';
import { SearchableSelect } from '../components/SearchableSelect';

interface HistoryPage {
  items: DataRow[];
  total: number;
  running: number;
  succeeded: number;
  failed: number;
}
const commandStates = { Accepted: '已受理', Dispatching: '发送中', Sent: '已发送', DeviceAcknowledged: '设备已确认', Verifying: '核验中', Succeeded: '成功', Failed: '失败', Rejected: '拒绝', TimedOut: '超时', Expired: '已过期', Cancelled: '已取消' };
const batchStates = { Running: '执行中', Cancelling: '取消中', Completed: '已完成', CompletedWithFailures: '部分失败' };

type CommandTab = 'commands' | 'batches';
const terminalStatuses = new Set(['Succeeded', 'Rejected', 'Failed', 'TimedOut', 'Expired', 'Cancelled', 'Completed', 'CompletedWithFailures']);

export function CommandsPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const devices = useApiQuery<DataRow[]>(async (signal) => {
    return platform.api.requestAll<DataRow>(`/api/v1/devices/?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal });
  }, [platform.api, tenantId], Boolean(tenantId));
  const profiles = useApiQuery<DataRow[]>(async (signal) => {
    return platform.api.requestAll<DataRow>(`/api/v1/products/?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal });
  }, [platform.api, tenantId], Boolean(tenantId));
  const groups = useApiQuery<DataRow[]>(
    (signal) => platform.api.request(`/api/v1/fleet/groups?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));
  const [tab, setTab] = useState<CommandTab>('commands');
  const [search, setSearch] = useState('');
  const [statusFilter, setStatusFilter] = useState(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('status') ?? '');
  const [recordProfileId, setRecordProfileId] = useState('');
  const [recordTimeWindow, setRecordTimeWindow] = useState<TimeRangePreset | ''>(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').has('deviceId') ? '' : '24h');
  const [filterAnchor, setFilterAnchor] = useState(() => Date.now());
  const [recordDeviceId, setRecordDeviceId] = useState(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('deviceId') ?? '');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  const [customFrom, setCustomFrom] = useState('');
  const [customTo, setCustomTo] = useState('');
  const range = recordTimeWindow ? resolveTimeRange(recordTimeWindow, filterAnchor, customFrom, customTo) : null;
  const query = new URLSearchParams({ tenantId, page: String(page), pageSize: String(pageSize), batches: String(tab === 'batches') });
  if (range?.from) query.set('from', range.from);
  if (range?.to) query.set('to', range.to);
  if (recordDeviceId) query.set('deviceId', recordDeviceId);
  if (recordProfileId) query.set('profileId', recordProfileId);
  if (statusFilter) query.set('status', statusFilter);
  if (search.trim()) query.set('search', search.trim());
  const historyUrl = `/api/v1/commands/history?${query}`;
  const history = useApiQuery<HistoryPage>(signal => platform.api.request(historyUrl, { signal }),
    [platform.api, historyUrl], Boolean(tenantId) && range?.valid !== false);
  const [submitOpen, setSubmitOpen] = useState(false);
  const [detailPath, setDetailPath] = useState('');
  const detail = useApiQuery<DataRow>(signal => platform.api.request(`/api/v1/${detailPath}?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId, detailPath], Boolean(tenantId && detailPath));
  const selected = detail.data;
  useEffect(() => {
    const sync = () => {
      const id = new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('commandId');
      setDetailPath(id ? `commands/${encodeURIComponent(id)}` : '');
    };
    sync();
    window.addEventListener('hashchange', sync);
    return () => window.removeEventListener('hashchange', sync);
  }, [tenantId]);
  const [selectedDeviceIds, setSelectedDeviceIds] = useState<string[]>([]);
  const [productProfileId, setProductProfileId] = useState('');
  const [commandType, setCommandType] = useState('');
  const [parameters, setParameters] = useState<JsonObject>({});
  const [confirmed, setConfirmed] = useState(false);
  const [maxConcurrency, setMaxConcurrency] = useState('8');
  const [expiresInMinutes, setExpiresInMinutes] = useState('5');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const { running = 0, succeeded = 0, failed = 0 } = history.data ?? {};
  const profilesById = useMemo(() => new Map((profiles.data ?? []).map((profile) => [String(profile.id), profile])), [profiles.data]);
  const devicesById = useMemo(() => new Map((devices.data ?? []).map((device) => [String(device.id), device])), [devices.data]);
  const deviceNames = useMemo(() => new Map((devices.data ?? []).map((device) => [String(device.id), String(device.name)])), [devices.data]);
  const activeDevices = useMemo(() => (devices.data ?? []).filter((device) => device.lifecycleStatus === 'Active'), [devices.data]);
  const eligibleProfiles = useMemo(() => (profiles.data ?? []).filter((profile) =>
    profile.status === 'Published' && profileFunctions(profile).length > 0
    && activeDevices.some((device) => String(device.productProfileId) === String(profile.id))), [activeDevices, profiles.data]);
  const selectedProfile = profilesById.get(productProfileId) ?? null;
  const availableCommands = useMemo(() => profileFunctions(selectedProfile), [selectedProfile]);
  const selectedFunction = availableCommands.find((item) => item.functionId === commandType) ?? null;
  const eligibleDevices = useMemo(() => activeDevices.filter((device) => String(device.productProfileId) === productProfileId), [activeDevices, productProfileId]);
  const selectedOfflineCount = selectedDeviceIds.filter((id) => devicesById.get(id)?.connectivity !== 'Online').length;
  const highRisk = isHighRiskFunction(selectedFunction);
  useEffect(() => {
    if (history.data && page > 1) {
      const lastPage = Math.max(1, Math.ceil(history.data.total / pageSize));
      if (page > lastPage) setPage(lastPage);
    }
  }, [history.data, page, pageSize]);

  const detailRunning = Boolean(selected && !terminalStatuses.has(String(selected.status)));
  useEffect(() => {
    if (!running && !detailRunning) return;
    const timer = window.setInterval(() => {
      if (running) history.reload();
      if (detailRunning) detail.reload();
    }, 2_000);
    return () => window.clearInterval(timer);
  }, [running, detailRunning, history.reload, detail.reload]);

  const commandColumns: readonly TableColumn[] = [
    { key: 'commandType', label: '功能', width: '16%' }, { key: 'deviceId', label: '设备', width: '21%', render: (row) => deviceNames.get(String(row.deviceId)) ?? formatValue(row.deviceId) },
    { key: 'status', label: '状态', width: '11%', render: (row) => <StatusText status={row.status} /> },
    { key: 'resultCode', label: '结果码', width: '16%' }, { key: 'attemptCount', label: '尝试', width: '7%', render: (row) => `${formatValue(row.attemptCount)}/${formatValue(row.maxAttempts)}` },
    { key: 'createdAt', label: '创建时间', width: '16%', render: (row) => formatDate(row.createdAt) }, { key: 'correlationId', label: '关联 ID', width: '13%' },
  ];
  const batchColumns: readonly TableColumn[] = [
    { key: 'commandType', label: '功能', width: '18%' }, { key: 'status', label: '状态', width: '13%', render: (row) => <StatusText status={row.status} /> },
    { key: 'total', label: '总数', width: '8%' }, { key: 'succeeded', label: '成功', width: '8%' }, { key: 'failed', label: '失败', width: '8%' },
    { key: 'running', label: '执行中', width: '9%' }, { key: 'maxConcurrency', label: '并发', width: '8%' },
    { key: 'createdAt', label: '创建时间', width: '18%', render: (row) => formatDate(row.createdAt) }, { key: 'id', label: '任务 ID', width: '20%' },
  ];

  async function submit() {
    if (selectedDeviceIds.length === 0 || !selectedFunction || (highRisk && !confirmed)) return;
    const validationErrors = validateSchemaValue(selectedFunction.inputSchema, parameters);
    if (validationErrors.length) {
      setError(validationErrors.join(' '));
      return;
    }
    setSubmitting(true); setError(null);
    try {
      const batch = selectedDeviceIds.length > 1;
      const expiresAt = new Date(Date.now() + Number(expiresInMinutes) * 60 * 1_000).toISOString();
      const result = await platform.api.request<DataRow>(batch ? '/api/v1/command-batches/' : '/api/v1/commands/', {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          'Idempotency-Key': `console-${crypto.randomUUID()}`,
          ...(highRisk ? { 'X-Control-Confirmation': selectedFunction.functionId } : {}),
        },
        body: JSON.stringify(batch
          ? { tenantId, deviceIds: selectedDeviceIds, commandType: selectedFunction.functionId, parameters, maxConcurrency: Number(maxConcurrency), expiresAt }
          : { tenantId, deviceId: selectedDeviceIds[0], commandType: selectedFunction.functionId, parameters, expiresAt }),
      });
      setSubmitOpen(false);
      setFilterAnchor(Date.now());
      setDetailPath(`${batch ? 'command-batches' : 'commands'}/${result.id}`);
      setPage(1);
      setStatusFilter('');
      setTab(batch ? 'batches' : 'commands');
      history.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '功能调用提交失败'); }
    finally { setSubmitting(false); }
  }

  async function cancel() {
    if (!selected) return;
    setSubmitting(true); setError(null);
    try {
      const batch = detailPath.startsWith('command-batches/');
      const path = batch ? 'command-batches' : 'commands';
      await platform.api.request<DataRow>(`/api/v1/${path}/${encodeURIComponent(String(selected.id))}/cancel?tenantId=${encodeURIComponent(tenantId)}`, { method: 'POST' });
      detail.reload(); history.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '取消失败'); }
    finally { setSubmitting(false); }
  }

  function selectProfile(id: string) {
    const profile = profilesById.get(id) ?? null;
    const first = profileFunctions(profile)[0] ?? null;
    setProductProfileId(id);
    setCommandType(first?.functionId ?? '');
    setParameters(createSchemaDefaults(first?.inputSchema));
    setSelectedDeviceIds([]);
    setConfirmed(false);
    setError(null);
  }

  function selectCommand(item: ProfileFunctionDefinition | null) {
    setCommandType(item?.functionId ?? '');
    setParameters(createSchemaDefaults(item?.inputSchema));
    setConfirmed(false);
    setError(null);
  }

  function openSubmit() {
    const firstProfile = eligibleProfiles[0] ?? null;
    setSubmitOpen(true);
    selectProfile(String(firstProfile?.id ?? ''));
  }

  function changeRecordProfile(id: string) {
    setRecordProfileId(id);
    setRecordDeviceId('');
    setPage(1);
  }

  function refreshRecords() {
    setFilterAnchor(Date.now());
    history.reload();
  }

  return (
    <>
      <PageHeader title="设备控制" description="单台或批量调用物模型功能，并跟踪设备执行回执" actions={<><Button variant="secondary" onClick={refreshRecords}><RefreshCw />刷新</Button><Button onClick={openSubmit} disabled={!eligibleProfiles.length || !platform.can('commands.execute', 'command')}><Send />新建控制任务</Button></>} />
      <section className="summary-grid summary-grid--four">
        <MetricCard label={tab === 'commands' ? '调用总数' : '批次总数'} value={history.data?.total ?? '—'} note="当前筛选范围" />
        <MetricCard label="执行中" value={running} tone={running > 0 ? 'info' : 'neutral'} />
        <MetricCard label="成功" value={succeeded} tone="healthy" />
        <MetricCard label="失败" value={failed} tone={failed > 0 ? 'danger' : 'neutral'} />
      </section>
      <div className="section-tabs"><button data-active={tab === 'commands'} onClick={() => { setTab('commands'); setPage(1); setStatusFilter(''); }}>调用记录</button><button data-active={tab === 'batches'} onClick={() => { setTab('batches'); setPage(1); setStatusFilter(''); }}>批量任务</button></div>
      <TableToolbar search={search} onSearch={value => { setSearch(value); setPage(1); }} placeholder="搜索功能、设备、结果或关联 ID" actions={<>
        <select className="table-filter" aria-label="按执行状态筛选" value={statusFilter} onChange={event => { setStatusFilter(event.target.value); setPage(1); }}><option value="">全部执行状态</option>{Object.entries(tab === 'commands' ? commandStates : batchStates).map(([code, label]) => <option key={code} value={code}>{label}</option>)}</select>
        <select className="table-filter" aria-label="按产品模型筛选" value={recordProfileId} onChange={(event) => changeRecordProfile(event.target.value)}><option value="">全部产品模型</option>{profiles.data?.map((profile) => <option key={String(profile.id)} value={String(profile.id)}>{String(profile.name)} · V{String(profile.version)}</option>)}</select>
        <SearchableSelect label="按设备筛选" value={recordDeviceId} onChange={value => { setRecordDeviceId(value); setPage(1); }} options={[{ value: '', label: '全部设备' }, ...(devices.data ?? []).filter(device => !recordProfileId || device.productProfileId === recordProfileId).map(device => ({ value: String(device.id), label: `${device.name} · ${device.externalId}` }))]} placeholder="全部设备" />
        <select className="table-filter" aria-label="按创建时间筛选" value={recordTimeWindow} onChange={(event) => { setRecordTimeWindow(event.target.value as TimeRangePreset | ''); setPage(1); setFilterAnchor(Date.now()); }}><option value="24h">最近 24 小时</option><option value="7d">最近 7 天</option><option value="30d">最近 30 天</option><option value="">全部时间</option><option value="custom">自定义时间</option></select>
        {recordTimeWindow === 'custom' ? <><FormField label="开始时间"><input type="datetime-local" value={customFrom} onChange={e => { setCustomFrom(e.target.value); setPage(1); }} /></FormField><FormField label="结束时间"><input type="datetime-local" value={customTo} onChange={e => { setCustomTo(e.target.value); setPage(1); }} /></FormField></> : null}
      </>} />
      {range?.valid === false ? <Notice>请选择开始和结束时间，结束时间须晚于开始时间。</Notice> :
        <LoadingTable loading={history.loading && !history.data} error={history.error} onRetry={history.reload}>
          <DataTable rows={history.data?.items ?? []} columns={tab === 'commands' ? commandColumns : batchColumns}
            pagination={{ page, pageSize, total: history.data?.total ?? 0, onChange: (next, size) => { setPage(next); setPageSize(size); } }}
            onRowClick={row => { setError(null); setDetailPath(`${tab === 'commands' ? 'commands' : 'command-batches'}/${row.id}`); }}
            empty={tab === 'commands' ? '当前条件下没有调用记录' : '当前条件下没有批量任务'} />
        </LoadingTable>}

      {!profiles.loading && !eligibleProfiles.length ? <Notice tone="warning">当前没有同时具备活动设备和控制功能的已发布产品。</Notice> : null}
      <Modal open={submitOpen} title="下发设备控制" description="先选择产品模型和功能，再按分组、状态或设备标识圈定目标。" onClose={() => setSubmitOpen(false)} wide footer={<><Button variant="secondary" onClick={() => setSubmitOpen(false)}>取消</Button><Button onClick={() => void submit()} disabled={submitting || selectedDeviceIds.length === 0 || !selectedFunction || (highRisk && !confirmed)}><Play />{submitting ? '提交中' : `提交控制（${selectedDeviceIds.length}）`}</Button></>}>
        <SubmitForm onSubmit={submit}>
          <FormField label="产品模型"><select value={productProfileId} onChange={(event) => selectProfile(event.target.value)}><option value="">请选择</option>{eligibleProfiles.map((profile) => <option key={String(profile.id)} value={String(profile.id)}>{String(profile.name)} · V{String(profile.version)}</option>)}</select></FormField>
          <FormField label="控制功能"><select value={commandType} onChange={(event) => selectCommand(availableCommands.find((item) => item.functionId === event.target.value) ?? null)}><option value="">请选择</option>{availableCommands.map((item) => <option key={item.functionId} value={item.functionId}>{item.name}</option>)}</select></FormField>
          <FormField label="最大并发"><input type="number" min="1" max="128" value={maxConcurrency} onChange={(event) => setMaxConcurrency(event.target.value)} disabled={selectedDeviceIds.length < 2} /></FormField>
          <FormField label="任务有效期"><select value={expiresInMinutes} onChange={(event) => setExpiresInMinutes(event.target.value)}><option value="1">1 分钟</option><option value="5">5 分钟</option><option value="15">15 分钟</option><option value="30">30 分钟</option><option value="60">1 小时</option></select></FormField>
          {selectedFunction ? <FormField label="执行策略" wide><div className="control-policy"><span data-risk={String(selectedFunction.riskLevel).toLocaleLowerCase()}>{commandRiskLabel(selectedFunction.riskLevel)}</span><small>{offlinePolicyLabel(selectedFunction.offlinePolicy)} · {successCriterionLabel(selectedFunction.successCriterion)} · 单次超时 {durationLabel(selectedFunction.timeoutMilliseconds)}</small></div></FormField> : null}
          {selectedFunction ? <div className="form-field--wide"><SchemaForm key={selectedFunction.functionId} schemaText={selectedFunction.inputSchema} value={parameters} onChange={setParameters} emptyText="该控制功能无需参数。" /></div> : null}
          <div className="form-field form-field--wide"><span>设备范围</span><DeviceScopePicker key={productProfileId} devices={eligibleDevices} profiles={profiles.data ?? []} groups={groups.data ?? []} selectedIds={selectedDeviceIds} mode="multiple" lockedProductProfileId={productProfileId} initialConnectivity="Online" onChange={setSelectedDeviceIds} /></div>
          {selectedOfflineCount > 0 && String(selectedFunction?.offlinePolicy) === 'Reject' ? <div className="form-field--wide"><Notice tone="warning">已选择 {selectedOfflineCount} 台非在线设备；该功能采用“离线拒绝”，提交后这些目标会返回拒绝结果。</Notice></div> : null}
          {highRisk ? <label className="confirmation-row form-field--wide control-confirmation"><input type="checkbox" checked={confirmed} onChange={(event) => setConfirmed(event.target.checked)} /><span>我确认对 {selectedDeviceIds.length} 台设备执行“{selectedFunction?.name}”</span></label> : null}
        </SubmitForm>
        {error ? <Notice tone="danger">{error}</Notice> : null}
      </Modal>

      <Modal open={Boolean(detailPath)} title={detailPath.startsWith('command-batches/') ? '批量任务详情' : '功能调用详情'} description={selected ? String(selected.id) : ''} onClose={() => setDetailPath('')} wide footer={selected && !terminalStatuses.has(String(selected.status)) ? <ConfirmAction title="取消控制任务" description="平台会停止尚未发送的调用；已经到达设备的操作可能仍会执行。" confirmation={`确认取消任务 ${String(selected.id)}？`} confirmLabel="确认取消" pendingLabel="取消中…" disabled={submitting} onConfirm={cancel}><Ban />取消任务</ConfirmAction> : undefined}>
        {detail.error ? <Notice tone="danger">{detail.error}</Notice> : null}
        {detail.loading && !selected ? <p>正在加载执行记录…</p> : null}
        {selected ? <CommandDetails row={selected} deviceNames={deviceNames} /> : null}
        {error ? <Notice tone="danger">{error}</Notice> : null}
      </Modal>
    </>
  );
}

function CommandDetails({ row, deviceNames }: { row: DataRow; deviceNames: ReadonlyMap<string, string> }) {
  const batch = Array.isArray(row.items);
  return <div className="detail-stack">
    <dl className="definition-grid">
      <div><dt>状态</dt><dd><StatusText status={row.status} /></dd></div>
      <div><dt>功能标识</dt><dd>{formatValue(row.commandType)}</dd></div>
      <div><dt>创建时间</dt><dd>{formatDate(row.createdAt)}</dd></div>
      <div><dt>任务截止</dt><dd>{formatDate(row.deadline)}</dd></div>
      {batch ? <><div><dt>进度</dt><dd>{formatValue(row.succeeded)} / {formatValue(row.total)}</dd></div><div><dt>失败</dt><dd>{formatValue(row.failed)}</dd></div><div><dt>取消</dt><dd>{formatValue(row.cancelled)}</dd></div></> : <><div><dt>确认标准</dt><dd>{successCriterionLabel(row.successCriterion)}</dd></div><div><dt>发送时间</dt><dd>{formatDate(row.dispatchedAt)}</dd></div><div><dt>完成时间</dt><dd>{formatDate(row.completedAt)}</dd></div><div><dt>结果码</dt><dd>{formatValue(row.resultCode)}</dd></div><div><dt>结果信息</dt><dd>{formatValue(row.resultMessage)}</dd></div><div><dt>关联 ID</dt><dd className="mono-value">{formatValue(row.correlationId)}</dd></div></>}
    </dl>
    {!batch ? <div className="json-pair"><Card title="输入参数"><pre className="json-viewer json-viewer--small">{JSON.stringify(row.parameters ?? {}, null, 2)}</pre></Card><Card title="设备输出"><pre className="json-viewer json-viewer--small">{JSON.stringify(row.output ?? {}, null, 2)}</pre></Card></div> : null}
    {batch ? <Card title="逐设备结果" actions={<span className="count-pill">{(row.items as DataRow[]).length}</span>}><DataTable rows={row.items as DataRow[]} columns={[{ key: 'deviceId', label: '设备', render: (item) => deviceNames.get(String(item.deviceId)) ?? formatValue(item.deviceId) }, { key: 'status', label: '状态', render: (item) => <StatusText status={item.status} /> }, { key: 'resultCode', label: '结果码' }, { key: 'resultMessage', label: '结果信息' }, { key: 'completedAt', label: '完成时间', render: (item) => formatDate(item.completedAt) }]} /></Card> : null}
  </div>;
}

function offlinePolicyLabel(value: unknown): string {
  return ({ Reject: '离线拒绝', QueueUntilOnline: '离线排队', PersistUntilExpiry: '保留至过期' } as Record<string, string>)[String(value)] ?? formatValue(value);
}

function successCriterionLabel(value: unknown): string {
  return ({ Accepted: '平台受理即成功', DeviceAcknowledged: '设备确认即成功', StateConfirmed: '状态回读确认' } as Record<string, string>)[String(value)] ?? formatValue(value);
}

function durationLabel(value: unknown): string {
  const milliseconds = Number(value);
  return Number.isFinite(milliseconds) ? milliseconds >= 1_000 ? `${milliseconds / 1_000} 秒` : `${milliseconds} 毫秒` : formatValue(value);
}
