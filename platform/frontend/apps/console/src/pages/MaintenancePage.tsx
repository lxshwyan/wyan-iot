import { useEffect, useMemo, useState } from 'react';
import { Ban, PackagePlus, Play, Plus, RefreshCw } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import {
  commandRiskLabel,
  isHighRiskFunction,
  profileFunctions,
  remoteConfigurationFunctions,
  type ProfileFunctionDefinition,
} from '../components/ProfileCapabilities';
import { MaintenanceRolloutPanel } from '../components/MaintenanceRolloutPanel';
import { SchemaForm, createSchemaDefaults, validateSchemaValue, type JsonObject } from '../components/SchemaForm';
import {
  ConfirmAction, DataTable, EmptyState, FormField, LoadingTable, MetricCard, Modal, Notice, PageHeader, StatusText,
  SubmitForm, TableToolbar, formatDate, formatValue, useFilteredRows, type TableColumn,
} from '../components/ProductUI';

type Tab = 'tasks' | 'firmware';
type TaskKind = 'Ota' | 'RemoteConfiguration';

const emptyTaskDraft = {
  kind: 'Ota' as TaskKind,
  name: '',
  productProfileId: '',
  firmwarePackageId: '',
  commandType: '',
  maxConcurrency: '8',
};

export function MaintenancePage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const [tab, setTab] = useState<Tab>('tasks');
  const [search, setSearch] = useState('');
  const [createOpen, setCreateOpen] = useState(false);
  const [selected, setSelected] = useState<DataRow | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [firmwareDraft, setFirmwareDraft] = useState({ productProfileId: '', name: '', version: '', downloadUri: '', sha256: '', sizeBytes: '0' });
  const [taskDraft, setTaskDraft] = useState(emptyTaskDraft);
  const [taskParameters, setTaskParameters] = useState<JsonObject>({});
  const [deviceIds, setDeviceIds] = useState<string[]>([]);
  const [startConfirmed, setStartConfirmed] = useState(false);
  const firmware = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/maintenance/firmware?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const tasks = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/maintenance/tasks?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  useEffect(() => { if (selected && tab === 'tasks') { const updated = tasks.data?.find(row => row.id === selected.id); if (updated && (updated.status !== selected.status || updated.rolloutRevision !== selected.rolloutRevision)) setSelected(updated); } }, [tasks.data, selected, tab]);
  const devices = useApiQuery<DataRow[]>((signal) => platform.api.requestAll<DataRow>(`/api/v1/devices/?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const products = useApiQuery<DataRow[]>((signal) => platform.api.requestAll<DataRow>(`/api/v1/products/?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal }), [platform.api, tenantId], Boolean(tenantId));

  const publishedProducts = useMemo(() => (products.data ?? []).filter((product) => product.status === 'Published'), [products.data]);
  const runtimeProducts = useMemo(() => (products.data ?? []).filter((product) => product.status !== 'Draft'), [products.data]);
  const profilesById = useMemo(() => new Map((products.data ?? []).map((profile) => [String(profile.id), profile])), [products.data]);
  const deviceNames = useMemo(() => new Map((devices.data ?? []).map((device) => [String(device.id), String(device.name)])), [devices.data]);
  const activeDevices = useMemo(() => (devices.data ?? []).filter((device) => device.lifecycleStatus === 'Active'), [devices.data]);
  const eligibleRemoteProfiles = useMemo(() => runtimeProducts.filter((profile) =>
    remoteConfigurationFunctions(profile).length > 0 && activeDevices.some((device) => String(device.productProfileId) === String(profile.id))), [activeDevices, runtimeProducts]);
  const eligibleFirmware = useMemo(() => (firmware.data ?? []).filter((item) => {
    const profile = profilesById.get(String(item.productProfileId));
    return profileFunctions(profile).some((item) => item.functionId === 'firmware.update')
      && activeDevices.some((device) => String(device.productProfileId) === String(item.productProfileId));
  }), [activeDevices, firmware.data, profilesById]);
  const selectedTaskProfile = profilesById.get(taskDraft.productProfileId) ?? null;
  const availableCommands = useMemo(() => taskDraft.kind === 'Ota'
    ? profileFunctions(selectedTaskProfile).filter((item) => item.functionId === 'firmware.update')
    : remoteConfigurationFunctions(selectedTaskProfile), [selectedTaskProfile, taskDraft.kind]);
  const selectedTaskCommand = availableCommands.find((item) => item.functionId === taskDraft.commandType) ?? null;
  const eligibleDevices = useMemo(() => selectedTaskCommand
    ? activeDevices.filter((device) => String(device.productProfileId) === taskDraft.productProfileId)
    : [], [activeDevices, selectedTaskCommand, taskDraft.productProfileId]);
  const source = tab === 'tasks' ? tasks : firmware;
  const rows = useFilteredRows(source.data ?? [], search, tab === 'tasks' ? ['name', 'kind', 'status', 'commandType'] : ['name', 'version', 'sha256', 'productProfileId']);
  const columns: readonly TableColumn[] = tab === 'tasks' ? [
    { key: 'name', label: '任务名称', width: '24%' },
    { key: 'kind', label: '类型', width: '13%', render: (row) => row.kind === 'Ota' ? 'OTA 升级' : '远程配置' },
    { key: 'targetCount', label: '目标数', width: '10%' },
    { key: 'commandType', label: '设备命令', width: '18%' },
    { key: 'status', label: '状态', width: '14%', render: (row) => <StatusText status={(row.batch as DataRow | undefined)?.status ?? row.status} /> },
    { key: 'createdAt', label: '创建时间', width: '20%', render: (row) => formatDate(row.createdAt) },
  ] : [
    { key: 'name', label: '固件名称', width: '22%' },
    { key: 'version', label: '版本', width: '12%' },
    { key: 'productProfileId', label: '产品模型', width: '25%', render: (row) => products.data?.find((product) => product.id === row.productProfileId)?.name as string ?? String(row.productProfileId) },
    { key: 'sizeBytes', label: '大小', width: '12%', render: (row) => formatBytes(Number(row.sizeBytes)) },
    { key: 'createdAt', label: '登记时间', width: '20%', render: (row) => formatDate(row.createdAt) },
  ];
  const running = tasks.data?.filter((row) => ['Pending', 'Running', 'Stopping', 'Cancelling', 'Submitted'].includes(String((row.batch as DataRow | undefined)?.status ?? row.status))).length ?? 0;
  const failed = tasks.data?.filter((row) => ((row.batch as DataRow | undefined)?.status ?? row.status) === 'CompletedWithFailures').length ?? 0;
  const selectedBatch = selected?.batch as DataRow | undefined;
  const batchItems = Array.isArray(selectedBatch?.items) ? selectedBatch.items as DataRow[] : [];
  const selectedDeviceIds = Array.isArray(selected?.deviceIds) ? selected.deviceIds.map(String) : [];
  const selectedFirstDevice = (devices.data ?? []).find((device) => selectedDeviceIds.includes(String(device.id))) ?? null;
  const selectedProfile = profilesById.get(String(selectedFirstDevice?.productProfileId ?? '')) ?? null;
  const selectedCommand = profileFunctions(selectedProfile).find((item) => item.functionId === selected?.commandType) ?? null;
  const selectedHighRisk = isHighRiskFunction(selectedCommand);

  async function createFirmware() {
    setSubmitting(true); setError(null);
    try {
      await platform.api.request('/api/v1/maintenance/firmware', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, ...firmwareDraft, sizeBytes: Number(firmwareDraft.sizeBytes) }) });
      setCreateOpen(false); firmware.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '固件登记失败'); }
    finally { setSubmitting(false); }
  }

  async function createTask() {
    if (!selectedTaskCommand || deviceIds.length === 0) {
      setError('请选择产品支持的运维命令和目标设备。');
      return;
    }
    if (taskDraft.kind === 'RemoteConfiguration') {
      const validationErrors = validateSchemaValue(selectedTaskCommand.inputSchema, taskParameters);
      if (validationErrors.length) {
        setError(validationErrors.join(' '));
        return;
      }
    }
    setSubmitting(true); setError(null);
    try {
      const base = { tenantId, name: taskDraft.name.trim(), deviceIds, commandType: selectedTaskCommand.functionId, maxConcurrency: Number(taskDraft.maxConcurrency) };
      const path = taskDraft.kind === 'Ota' ? '/api/v1/maintenance/tasks/ota' : '/api/v1/maintenance/tasks/remote-configuration';
      const body = taskDraft.kind === 'Ota' ? { ...base, firmwarePackageId: taskDraft.firmwarePackageId } : { ...base, parameters: taskParameters };
      const created = await platform.api.request<DataRow>(path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
      setCreateOpen(false); setSelected(created); setStartConfirmed(false); tasks.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '运维任务创建失败'); }
    finally { setSubmitting(false); }
  }

  async function taskAction(action: 'start' | 'cancel') {
    if (!selected || (action === 'start' && selectedHighRisk && !startConfirmed)) return;
    setSubmitting(true); setError(null);
    try {
      const updated = await platform.api.request<DataRow>(`/api/v1/maintenance/tasks/${encodeURIComponent(String(selected.id))}/${action}?tenantId=${encodeURIComponent(tenantId)}`, {
        method: 'POST',
        ...(action === 'start' && selectedHighRisk ? { headers: { 'X-Control-Confirmation': String(selected.commandType) } } : {}),
      });
      setSelected(updated); setStartConfirmed(false); tasks.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '运维任务操作失败'); }
    finally { setSubmitting(false); }
  }

  function setTaskKind(kind: TaskKind) {
    if (kind === 'Ota') {
      const item = eligibleFirmware[0] ?? null;
      const profile = profilesById.get(String(item?.productProfileId ?? '')) ?? null;
      const command = profileFunctions(profile).find((candidate) => candidate.functionId === 'firmware.update') ?? null;
      setTaskDraft((current) => ({ ...current, kind, productProfileId: String(profile?.id ?? ''), firmwarePackageId: String(item?.id ?? ''), commandType: command?.functionId ?? '' }));
      setTaskParameters({});
    } else {
      const profile = eligibleRemoteProfiles[0] ?? null;
      const command = remoteConfigurationFunctions(profile)[0] ?? null;
      setTaskDraft((current) => ({ ...current, kind, productProfileId: String(profile?.id ?? ''), firmwarePackageId: '', commandType: command?.functionId ?? '' }));
      setTaskParameters(createSchemaDefaults(command?.inputSchema));
    }
    setDeviceIds([]);
    setError(null);
  }

  function selectFirmware(packageId: string) {
    const item = eligibleFirmware.find((candidate) => String(candidate.id) === packageId) ?? null;
    const profile = profilesById.get(String(item?.productProfileId ?? '')) ?? null;
    const command = profileFunctions(profile).find((candidate) => candidate.functionId === 'firmware.update') ?? null;
    setTaskDraft((current) => ({ ...current, firmwarePackageId: packageId, productProfileId: String(profile?.id ?? ''), commandType: command?.functionId ?? '' }));
    setDeviceIds([]);
    setError(null);
  }

  function selectTaskProfile(profileId: string) {
    const profile = profilesById.get(profileId) ?? null;
    const command = remoteConfigurationFunctions(profile)[0] ?? null;
    setTaskDraft((current) => ({ ...current, productProfileId: profileId, commandType: command?.functionId ?? '' }));
    setTaskParameters(createSchemaDefaults(command?.inputSchema));
    setDeviceIds([]);
    setError(null);
  }

  function selectTaskCommand(item: ProfileFunctionDefinition | null) {
    setTaskDraft((current) => ({ ...current, commandType: item?.functionId ?? '' }));
    setTaskParameters(createSchemaDefaults(item?.inputSchema));
    setError(null);
  }

  function openCreate() {
    setError(null);
    if (tab === 'firmware') {
      setFirmwareDraft({ productProfileId: publishedProducts[0]?.id as string ?? '', name: '', version: '', downloadUri: '', sha256: '', sizeBytes: '0' });
      setCreateOpen(true);
      return;
    }
    const item = eligibleFirmware[0] ?? null;
    const profile = profilesById.get(String(item?.productProfileId ?? '')) ?? null;
    const command = profileFunctions(profile).find((candidate) => candidate.functionId === 'firmware.update') ?? null;
    setTaskDraft({ ...emptyTaskDraft, productProfileId: String(profile?.id ?? ''), firmwarePackageId: String(item?.id ?? ''), commandType: command?.functionId ?? '' });
    setTaskParameters({});
    setDeviceIds([]);
    setCreateOpen(true);
  }

  function selectRow(row: DataRow) {
    setSelected(row);
    setStartConfirmed(false);
    setError(null);
  }

  return <>
    <PageHeader title="升级与配置" description="固件、OTA 与远程配置任务" actions={<><Button variant="secondary" onClick={() => { tasks.reload(); firmware.reload(); }}><RefreshCw />刷新</Button><Button disabled={tab === 'firmware' ? !platform.can('devices.write', 'firmware-package') : !platform.can('commands.execute', 'maintenance-task')} onClick={openCreate}>{tab === 'firmware' ? <PackagePlus /> : <Plus />}{tab === 'firmware' ? '登记固件' : '新建任务'}</Button></>} />
    <section className="summary-grid summary-grid--four"><MetricCard label="固件包" value={firmware.data?.length ?? 0} /><MetricCard label="运维任务" value={tasks.data?.length ?? 0} /><MetricCard label="执行中" value={running} tone={running ? 'info' : 'neutral'} /><MetricCard label="部分失败" value={failed} tone={failed ? 'danger' : 'healthy'} /></section>
    <div className="section-tabs"><button data-active={tab === 'tasks'} onClick={() => { setTab('tasks'); setSelected(null); }}>运维任务</button><button data-active={tab === 'firmware'} onClick={() => { setTab('firmware'); setSelected(null); }}>固件仓库</button></div>
    <TableToolbar search={search} onSearch={setSearch} placeholder="搜索任务、命令、固件或版本" />
    <LoadingTable loading={source.loading || devices.loading || products.loading} error={source.error ?? devices.error ?? products.error}><DataTable rows={rows} columns={columns} onRowClick={selectRow} empty={tab === 'tasks' ? '暂无运维任务' : '暂无固件包'} /></LoadingTable>

    <Modal open={createOpen && tab === 'firmware'} title="登记固件包" description="固件文件存放在 HTTPS 对象存储，平台保存版本和校验信息。" onClose={() => setCreateOpen(false)} wide footer={<><Button variant="secondary" onClick={() => setCreateOpen(false)}>取消</Button><Button disabled={submitting || !firmwareDraft.productProfileId} onClick={() => void createFirmware()}>登记固件</Button></>}>
      <SubmitForm onSubmit={createFirmware}>
        <FormField label="产品模型"><select value={firmwareDraft.productProfileId} onChange={(event) => setFirmwareDraft({ ...firmwareDraft, productProfileId: event.target.value })}><option value="">请选择</option>{publishedProducts.map((product) => <option key={String(product.id)} value={String(product.id)}>{String(product.name)} · V{String(product.version)}</option>)}</select></FormField>
        <FormField label="固件名称"><input required value={firmwareDraft.name} onChange={(event) => setFirmwareDraft({ ...firmwareDraft, name: event.target.value })} /></FormField>
        <FormField label="版本"><input required value={firmwareDraft.version} onChange={(event) => setFirmwareDraft({ ...firmwareDraft, version: event.target.value })} /></FormField>
        <FormField label="文件大小（字节）"><input type="number" min="1" value={firmwareDraft.sizeBytes} onChange={(event) => setFirmwareDraft({ ...firmwareDraft, sizeBytes: event.target.value })} /></FormField>
        <FormField label="HTTPS 下载地址" wide><input required type="url" value={firmwareDraft.downloadUri} onChange={(event) => setFirmwareDraft({ ...firmwareDraft, downloadUri: event.target.value })} /></FormField>
        <FormField label="从本地固件读取校验信息" wide><input type="file" onChange={async (event) => { const file = event.target.files?.[0]; if (!file) return; if (file.size > 128 * 1024 * 1024) { setError('自动校验支持128MB以内的固件；更大文件请填写构建工具生成的SHA-256。'); return; } setSubmitting(true); setError(null); try { const digest = await crypto.subtle.digest('SHA-256', await file.arrayBuffer()); const sha256 = Array.from(new Uint8Array(digest), byte => byte.toString(16).padStart(2, '0')).join(''); setFirmwareDraft(current => ({ ...current, sizeBytes: String(file.size), sha256, name: current.name || file.name })); } catch { setError('固件读取失败，请重选文件。'); } finally { setSubmitting(false); } }} /></FormField>
        <FormField label="SHA-256" wide><input required className="mono-value" value={firmwareDraft.sha256} onChange={(event) => setFirmwareDraft({ ...firmwareDraft, sha256: event.target.value })} /></FormField>
      </SubmitForm>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>

    <Modal open={createOpen && tab === 'tasks'} title="新建设备运维任务" description="产品模型决定可用命令、参数表单和设备范围。" onClose={() => setCreateOpen(false)} wide footer={<><Button variant="secondary" onClick={() => setCreateOpen(false)}>取消</Button><Button disabled={submitting || !taskDraft.name.trim() || !selectedTaskCommand || deviceIds.length === 0} onClick={() => void createTask()}>创建草稿</Button></>}>
      <SubmitForm onSubmit={createTask}>
        <FormField label="任务类型"><select value={taskDraft.kind} onChange={(event) => setTaskKind(event.target.value as TaskKind)}><option value="Ota">OTA 升级</option><option value="RemoteConfiguration">远程配置</option></select></FormField>
        <FormField label="任务名称"><input required value={taskDraft.name} onChange={(event) => setTaskDraft({ ...taskDraft, name: event.target.value })} placeholder={taskDraft.kind === 'Ota' ? '例如：UPS 控制器 2.4.1 升级' : '例如：机房温控参数调整'} /></FormField>
        {taskDraft.kind === 'Ota' ? <FormField label="固件包" wide><select value={taskDraft.firmwarePackageId} onChange={(event) => selectFirmware(event.target.value)}><option value="">请选择</option>{eligibleFirmware.map((item) => <option key={String(item.id)} value={String(item.id)}>{String(profilesById.get(String(item.productProfileId))?.name ?? '')} · {String(item.name)} {String(item.version)}</option>)}</select></FormField> : <FormField label="产品模型"><select value={taskDraft.productProfileId} onChange={(event) => selectTaskProfile(event.target.value)}><option value="">请选择</option>{eligibleRemoteProfiles.map((profile) => <option key={String(profile.id)} value={String(profile.id)}>{String(profile.name)} · V{String(profile.version)}</option>)}</select></FormField>}
        <FormField label="运维功能"><select value={taskDraft.commandType} disabled={taskDraft.kind === 'Ota'} onChange={(event) => selectTaskCommand(availableCommands.find((item) => item.functionId === event.target.value) ?? null)}><option value="">请选择</option>{availableCommands.map((item) => <option key={item.functionId} value={item.functionId}>{item.name}</option>)}</select></FormField>
        <FormField label="最大并发"><input type="number" min="1" max="128" value={taskDraft.maxConcurrency} onChange={(event) => setTaskDraft({ ...taskDraft, maxConcurrency: event.target.value })} /></FormField>
        {selectedTaskCommand ? <FormField label="执行策略" wide><div className="control-policy"><span data-risk={String(selectedTaskCommand.riskLevel).toLocaleLowerCase()}>{commandRiskLabel(selectedTaskCommand.riskLevel)}</span><small>{String(selectedTaskProfile?.name)} V{String(selectedTaskProfile?.version)} · {selectedTaskCommand.functionId}</small></div></FormField> : null}
        {taskDraft.kind === 'RemoteConfiguration' && selectedTaskCommand ? <div className="form-field--wide"><SchemaForm key={selectedTaskCommand.functionId} schemaText={selectedTaskCommand.inputSchema} value={taskParameters} onChange={setTaskParameters} emptyText="该运维功能无需参数。" /></div> : null}
        <FormField label={`目标设备（${deviceIds.length}）`} wide><div className="device-picker">{eligibleDevices.length ? eligibleDevices.map((device) => { const id = String(device.id); return <label key={id}><input type="checkbox" checked={deviceIds.includes(id)} onChange={(event) => setDeviceIds(event.target.checked ? [...deviceIds, id] : deviceIds.filter((value) => value !== id))} /><span><strong>{String(device.name)}</strong><small>{String(device.externalId)}</small></span></label>; }) : <EmptyState label="该产品暂无活动设备" />}</div></FormField>
      </SubmitForm>
      {taskDraft.kind === 'Ota' && !eligibleFirmware.length ? <Notice tone="warning">没有同时具备固件升级能力和活动设备的固件包。</Notice> : null}
      {taskDraft.kind === 'RemoteConfiguration' && !eligibleRemoteProfiles.length ? <Notice tone="warning">没有同时具备远程配置能力和活动设备的产品模型。</Notice> : null}
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>

    <Modal open={Boolean(selected) && tab === 'tasks'} title={String(selected?.name ?? '')} description={`${selected?.kind === 'Ota' ? 'OTA 升级' : '远程配置'} · ${formatValue(selected?.targetCount)} 台设备`} onClose={() => setSelected(null)} wide footer={<>{selected?.kind !== 'Ota' && selected?.status === 'Draft' ? <Button disabled={submitting || (selectedHighRisk && !startConfirmed)} onClick={() => void taskAction('start')}><Play />提交执行</Button> : null}{selected?.kind !== 'Ota' && selected?.status === 'Submitted' ? <ConfirmAction title="取消运维任务" description="平台会取消尚未执行的设备项；已经下发的升级或配置不能保证撤回。" confirmation={`确认取消“${String(selected.name)}”？`} confirmLabel="确认取消" pendingLabel="取消中…" disabled={submitting} onConfirm={() => taskAction('cancel')}><Ban />请求取消</ConfirmAction> : null}</>}>
      <div className="detail-stack">
        <dl className="definition-grid"><div><dt>状态</dt><dd><StatusText status={selectedBatch?.status ?? selected?.status} /></dd></div><div><dt>设备命令</dt><dd>{selectedCommand?.name ?? formatValue(selected?.commandType)}</dd></div><div><dt>最大并发</dt><dd>{formatValue(selected?.maxConcurrency)}</dd></div><div><dt>成功</dt><dd>{formatValue(selectedBatch?.succeeded)}</dd></div><div><dt>失败</dt><dd>{formatValue(selectedBatch?.failed)}</dd></div><div><dt>取消</dt><dd>{formatValue(selectedBatch?.cancelled)}</dd></div></dl>
        {selected?.status === 'Draft' && selectedHighRisk ? <label className="confirmation-row control-confirmation"><input type="checkbox" checked={startConfirmed} onChange={(event) => setStartConfirmed(event.target.checked)} /><span>我确认对 {formatValue(selected.targetCount)} 台设备执行“{selectedCommand?.name}”</span></label> : null}
        {selected?.kind === 'Ota' && !selected?.commandBatchId ? <MaintenanceRolloutPanel key={String(selected.id)} task={selected} profile={selectedProfile} deviceNames={deviceNames} startAllowed={!submitting && platform.can('commands.execute', 'maintenance-task') && (!selectedHighRisk || startConfirmed)} onChanged={tasks.reload} /> : null}
        {batchItems.length ? <DataTable rows={batchItems} columns={[{ key: 'deviceId', label: '设备', render: (row) => deviceNames.get(String(row.deviceId)) ?? formatValue(row.deviceId) }, { key: 'status', label: '状态', render: (row) => <StatusText status={row.status} /> }, { key: 'resultCode', label: '结果码' }, { key: 'resultMessage', label: '结果说明' }]} /> : selected?.kind !== 'Ota' ? <Notice>任务尚未提交到命令队列。</Notice> : null}
      </div>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
    <Modal open={Boolean(selected) && tab === 'firmware'} title={`${formatValue(selected?.name)} ${formatValue(selected?.version)}`} description={formatBytes(Number(selected?.sizeBytes))} onClose={() => setSelected(null)} wide><dl className="definition-grid"><div><dt>产品模型</dt><dd>{formatValue(products.data?.find((product) => product.id === selected?.productProfileId)?.name ?? selected?.productProfileId)}</dd></div><div><dt>SHA-256</dt><dd className="mono-value">{formatValue(selected?.sha256)}</dd></div><div><dt>登记时间</dt><dd>{formatDate(selected?.createdAt)}</dd></div><div><dt>下载地址</dt><dd>{formatValue(selected?.downloadUri)}</dd></div></dl></Modal>
  </>;
}

function formatBytes(value: number) {
  if (!Number.isFinite(value) || value <= 0) return '暂无';
  if (value < 1024) return `${value} B`;
  if (value < 1024 ** 2) return `${(value / 1024).toFixed(1)} KiB`;
  if (value < 1024 ** 3) return `${(value / 1024 ** 2).toFixed(1)} MiB`;
  return `${(value / 1024 ** 3).toFixed(1)} GiB`;
}
