import { GatewayOwnershipPanel } from '../components/GatewayOwnershipPanel';
import { CompactText } from '../components/CompactText';
import { CalculatedPointsPanel } from '../components/CalculatedPointsPanel';
import { DeviceParameterForm } from '../components/DeviceParameterForm';
import { DataPipelinePanel } from '../components/DataPipelinePanel';
import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { ArrowLeft, Boxes, Gauge, KeyRound, Play, Plus, Power, PowerOff, RadioTower, RefreshCw } from 'lucide-react';
import type { PlatformRealtimeEvent } from '@iot-platform/realtime';
import { Button, Card } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { downloadData } from '../components/export-data';
import { GroupTree } from '../components/GroupTree';
import { SearchableSelect } from '../components/SearchableSelect';
import { TelemetryTrend } from '../components/TelemetryTrend';
import { resolveTimeRange, type TimeRangePreset } from './data-control-filters';
import { DeviceControlModal } from '../components/DeviceControlModal';
import { DeviceConfigurationEditor } from '../components/DeviceConfigurationEditor';
import { profileFunctions, profilePoints, type ProfilePointDefinition } from '../components/ProfileCapabilities';
import { SchemaForm, createSchemaDefaults, validateSchemaValue, type JsonObject } from '../components/SchemaForm';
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
  deviceKindLabel,
  formatDate,
  formatValue,
  type TableColumn,
} from '../components/ProductUI';

interface DevicePage { items: DataRow[]; total: number; page: number; pageSize: number; }
const hashParameters = () => new URLSearchParams(window.location.hash.split('?')[1] ?? '');

function createEmptyDraft() {
  return {
    name: '', externalId: `device-${crypto.randomUUID().replaceAll('-', '').slice(0, 16)}`, kind: 'Device', connectionMode: 'PlatformAuthenticated',
    productProfileId: '', parentDeviceId: '', transportConfig: {} as JsonObject, deviceConfig: {} as JsonObject,
  };
}

export function DevicesPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const [search, setSearch] = useState('');
  const [querySearch, setQuerySearch] = useState('');
  const [connectivity, setConnectivity] = useState(() => hashParameters().get('connectivity') ?? '');
  const [productFilter, setProductFilter] = useState('');
  const [groupFilter, setGroupFilter] = useState(() => hashParameters().get('groupId') ?? '');
  const [lifecycleFilter, setLifecycleFilter] = useState('');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  useEffect(() => {
    const keyword = search.trim();
    if (keyword === querySearch) return;
    const timer = window.setTimeout(() => { setQuerySearch(keyword); setPage(1); }, 250);
    return () => window.clearTimeout(timer);
  }, [search, querySearch]);
  const devicePage = useApiQuery<DevicePage>((signal) => {
    const query = new URLSearchParams({ tenantId, search: querySearch, page: String(page), pageSize: String(pageSize) });
    if (connectivity) query.set('connectivity', connectivity);
    if (productFilter) query.set('productProfileId', productFilter);
    if (groupFilter) query.set('groupId', groupFilter);
    if (lifecycleFilter) query.set('lifecycleStatus', lifecycleFilter);
    return platform.api.request(`/api/v1/devices/search?${query}`, { signal });
  }, [platform.api, tenantId, querySearch, page, pageSize, connectivity, productFilter, groupFilter, lifecycleFilter], Boolean(tenantId));
  const devices = { ...devicePage, data: devicePage.data?.items ?? null };
  const profiles = useApiQuery<DataRow[]>((signal) => platform.api.requestAll(`/api/v1/products/?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const groups = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/fleet/groups?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const [selected, setSelected] = useState<DataRow | null>(null);
  const [controlTarget, setControlTarget] = useState<{ device: DataRow; profile: DataRow } | null>(null);
  const [discoveryId, setDiscoveryId] = useState(() => hashParameters().get('discoveryId') ?? '');
  const appliedDiscovery = useRef('');
  const [createOpen, setCreateOpen] = useState(() => hashParameters().get('create') === 'true');
  const [createStep, setCreateStep] = useState<1 | 2 | 3>(1);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [draft, setDraft] = useState(createEmptyDraft);
  const rows = devices.data ?? [];
  const parentOptions = useApiQuery<DataRow[]>((signal) => platform.api.requestAll(`/api/v1/devices/?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], createOpen && draft.kind === 'Child');
  const parent = useApiQuery<DataRow>((signal) => platform.api.request(`/api/v1/devices/${String(selected?.parentDeviceId)}?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId, selected?.parentDeviceId], Boolean(selected?.parentDeviceId));
  const publishedProfiles = useMemo(() => (profiles.data ?? []).filter((profile) => profile.status === 'Published'), [profiles.data]);
  const profilesById = useMemo(() => new Map((profiles.data ?? []).map((profile) => [String(profile.id), profile])), [profiles.data]);
  const selectedProfile = profilesById.get(draft.productProfileId);
  const selectedParent = parentOptions.data?.find((device) => String(device.id) === draft.parentDeviceId);
  useEffect(() => {
    const pending = hashParameters().get('productProfileId');
    const profile = pending ? profilesById.get(pending) : undefined;
    if (profile?.status === 'Published') setDraft((current) => ({ ...current, productProfileId: pending!, connectionMode: profile.driverId === 'mqtt.normalized' ? 'PlatformAuthenticated' : 'DriverManaged', transportConfig: createSchemaDefaults(profile.transportConfigSchema), deviceConfig: createSchemaDefaults(profile.deviceConfigSchema) }));
  }, [profilesById]);
  useEffect(() => {
    const sync = () => { setDiscoveryId(hashParameters().get('discoveryId') ?? ''); const value = hashParameters().get('connectivity'); if (value !== null) { setConnectivity(value); setPage(1); } };
    window.addEventListener('hashchange', sync); return () => window.removeEventListener('hashchange', sync);
  }, []);
  const discovery = useApiQuery<DataRow>((signal) => platform.api.request(`/api/v1/device-discoveries/${encodeURIComponent(discoveryId)}?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId, discoveryId], Boolean(discoveryId));
  useEffect(() => {
    const key = `${tenantId}/${discoveryId}`;
    if (!discovery.data || !profiles.data || appliedDiscovery.current === key) return;
    const candidate = discovery.data; const profile = profilesById.get(String(candidate.sourceProfileId));
    appliedDiscovery.current = key;
    setDraft({ ...createEmptyDraft(), name: String(candidate.name), externalId: String(candidate.externalId),
      productProfileId: profile?.status === 'Published' ? String(profile.id) : '', connectionMode: 'DriverManaged',
      transportConfig: JSON.parse(String(candidate.transportConfig ?? '{}')) as JsonObject, deviceConfig: JSON.parse(String(candidate.deviceConfig ?? '{}')) as JsonObject });
    setCreateStep(1); setCreateOpen(true);
  }, [discovery.data, discoveryId, tenantId, profiles.data, profilesById]);
  const effectiveConnectionMode = draft.kind === 'Child'
    ? String(selectedParent?.connectionMode ?? 'PlatformAuthenticated')
    : draft.connectionMode;

  useEffect(() => {
    const controller = new AbortController();
    const syncSelection = () => {
      const deviceId = deviceIdFromHash();
      if (!deviceId) {
        setSelected(null);
        return;
      }
      const match = devices.data?.find((device) => String(device.id) === deviceId);
      if (match) setSelected(match);
      else void platform.api.request<DataRow>(`/api/v1/devices/${encodeURIComponent(deviceId)}?tenantId=${encodeURIComponent(tenantId)}`, { signal: controller.signal })
        .then((value) => { if (!controller.signal.aborted && deviceIdFromHash() === deviceId) setSelected(value); })
        .catch((reason: unknown) => { if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : '设备加载失败'); });
    };
    syncSelection();
    window.addEventListener('hashchange', syncSelection);
    return () => { controller.abort(); window.removeEventListener('hashchange', syncSelection); };
  }, [devices.data, platform.api, tenantId]);

  const columns: readonly TableColumn[] = [
    { key: 'name', label: '设备', width: '26%', render: (row) => <div className="resource-cell"><CompactText value={String(row.name)} /><CompactText value={String(row.externalId)} secondary /></div> },
    { key: 'productProfileId', label: '产品', width: '22%', render: (row) => { const profile = profilesById.get(String(row.productProfileId)); return <div className="resource-cell"><CompactText value={profile ? String(profile.name) : '产品不可用'} />{profile ? <CompactText value={`V${String(profile.version)} · ${String(profile.model)}`} secondary /> : null}</div>; } },
    { key: 'kind', label: '接入', width: '15%', render: (row) => <span className="resource-cell"><strong>{deviceKindLabel(row.kind)}</strong><small>{connectionModeLabel(row.connectionMode)}</small>{row.parentDeviceId ? <a href={`#/devices?deviceId=${encodeURIComponent(String(row.parentDeviceId))}`}>查看父网关</a> : null}</span> },
    { key: 'connectivity', label: '连接 / 上报', width: '15%', render: (row) => <span className="resource-cell"><StatusText status={row.connectivity} /><small>{formatDate(row.lastSeenAt)}</small></span> },
    { key: 'lifecycleStatus', label: '生命周期', width: '11%', render: (row) => <StatusText status={row.lifecycleStatus} /> },
    { key: 'actions', label: '控制', width: '11%', render: (row) => {
      const profile = profilesById.get(String(row.productProfileId));
      const controllable = row.lifecycleStatus === 'Active' && profileFunctions(profile).length > 0;
      return controllable ? <Button variant="secondary" size="small" disabled={!platform.can('commands.execute', 'device')} onClick={(event) => { event.stopPropagation(); setControlTarget({ device: row, profile: profile! }); }}><Play />控制</Button> : '不可用';
    } },
  ];

  async function createDevice() {
    if (!canAdvanceCreate()) return;
    const configurationErrors = selectedProfile ? [
      ...validateSchemaValue(selectedProfile.transportConfigSchema, draft.transportConfig),
      ...validateSchemaValue(selectedProfile.deviceConfigSchema, draft.deviceConfig),
    ] : ['请选择已发布的产品版本。'];
    if (configurationErrors.length) {
      setError(configurationErrors.join(' '));
      return;
    }
    setSubmitting(true); setError(null);
    try {
      const created = await platform.api.request<DataRow>('/api/v1/devices/', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          tenantId, discoveryId: discoveryId || null, productProfileId: draft.productProfileId,
          parentDeviceId: draft.parentDeviceId || null, name: draft.name.trim(), externalId: draft.externalId.trim(),
          kind: draft.kind,
          connectionMode: effectiveConnectionMode,
          transportConfig: JSON.stringify(draft.transportConfig), deviceConfig: JSON.stringify(draft.deviceConfig),
        }),
      });
      setCreateOpen(false);
      setCreateStep(1);
      setDraft(createEmptyDraft());
      devices.reload();
      openDevice(created);
    } catch (reason) { setError(reason instanceof Error ? reason.message : '设备创建失败'); }
    finally { setSubmitting(false); }
  }

  function handleUpdated(device: DataRow) {
    setSelected(device);
    devices.reload();
  }

  function openDevice(device: DataRow) {
    setSelected(device);
    window.location.hash = `/devices?deviceId=${encodeURIComponent(String(device.id))}`;
  }

  function closeDevice() {
    setSelected(null);
    window.location.hash = '/devices';
  }

  function selectProfile(productProfileId: string) {
    const profile = profilesById.get(productProfileId);
    setDraft({
      ...draft,
      productProfileId,
      connectionMode: profile?.driverId === 'mqtt.normalized' ? 'PlatformAuthenticated' : 'DriverManaged',
      transportConfig: createSchemaDefaults(profile?.transportConfigSchema),
      deviceConfig: createSchemaDefaults(profile?.deviceConfigSchema),
    });
    setError(null);
  }

  function openCreate() {
    setError(null);
    setCreateStep(1);
    setCreateOpen(true);
  }

  function canAdvanceCreate(): boolean {
    if (!draft.name.trim() || !draft.externalId.trim() || !draft.productProfileId) {
      setError('请填写设备名称、唯一标识并选择产品版本。');
      return false;
    }
    if (draft.kind === 'Child' && !draft.parentDeviceId) {
      setError('子设备必须选择父网关。');
      return false;
    }
    return true;
  }

  function advanceCreate() {
    if (createStep === 1 && !canAdvanceCreate()) return;
    if (createStep === 2 && selectedProfile) {
      const configurationErrors = [
        ...validateSchemaValue(selectedProfile.transportConfigSchema, draft.transportConfig),
        ...validateSchemaValue(selectedProfile.deviceConfigSchema, draft.deviceConfig),
      ];
      if (configurationErrors.length) {
        setError(configurationErrors.join(' '));
        return;
      }
    }
    setError(null);
    setCreateStep((createStep + 1) as 2 | 3);
  }

  if (selected) {
    return <>
      <PageHeader
        title={String(selected.name)}
        description={`${String(selected.externalId)} · ${deviceKindLabel(selected.kind)} · ${connectionModeLabel(selected.connectionMode)}`}
        actions={<Button variant="secondary" onClick={closeDevice}><ArrowLeft />返回设备列表</Button>}
      />
      <DeviceDetails
        key={String(selected.id)}
        device={selected}
        parentName={parent.data?.name}
        onUpdated={handleUpdated}
        onControl={(profile) => setControlTarget({ device: selected, profile })}
      />
      <DeviceControlModal device={controlTarget?.device ?? null} profile={controlTarget?.profile ?? null} onClose={() => setControlTarget(null)} />
    </>;
  }

  return (
    <>
      <PageHeader title="设备管理" description="" actions={<><a className="ui-button ui-button--secondary" href="#/device-imports">批量注册</a><Button onClick={openCreate} disabled={!publishedProfiles.length || !platform.can('devices.write', 'device')}><Plus />注册设备</Button></>} />
      {!profiles.loading && publishedProfiles.length === 0 ? <div className="onboarding-next"><Boxes /><div><strong>先创建并发布一个产品</strong></div><a className="ui-button ui-button--primary" href="#/product-templates">从模板创建</a><a className="ui-button ui-button--secondary" href="#/products?create=true">新建产品</a></div> : null}
      {error && !createOpen ? <Notice tone="danger">{error}</Notice> : null}
      <TableToolbar search={search} onSearch={setSearch} placeholder="搜索设备名称或标识" actions={<>
        <SearchableSelect label="筛选产品" value={productFilter} onChange={(value) => { setProductFilter(value); setPage(1); }} options={[{ value: '', label: '全部产品版本' }, ...(profiles.data ?? []).map((item) => ({ value: String(item.id), label: `${String(item.name)} · V${String(item.version)}` }))]} />
        <select className="table-filter" aria-label="筛选连接状态" value={connectivity} onChange={(event) => { setConnectivity(event.target.value); setPage(1); }}><option value="">全部连接状态</option><option value="Online">在线</option><option value="Offline">离线</option><option value="Unknown">未知</option></select>
        <select className="table-filter" aria-label="筛选生命周期" value={lifecycleFilter} onChange={(event) => { setLifecycleFilter(event.target.value); setPage(1); }}><option value="">全部生命周期</option><option value="Provisioning">待激活</option><option value="Active">启用</option><option value="Disabled">停用</option><option value="Decommissioned">已退役</option></select>
        <Button variant="secondary" size="small" onClick={devices.reload}><RefreshCw />刷新</Button>
      </>} />
      <div className="resource-workspace"><GroupTree groups={groups.data ?? []} value={groupFilter} onChange={(value) => { setGroupFilter(value); setPage(1); }} /><div className="resource-workspace__content"><LoadingTable loading={devices.loading} error={devices.error} onRetry={devices.reload}><DataTable rows={rows} columns={columns} onRowClick={openDevice} rowActionLabel="详情" empty={querySearch || connectivity || productFilter || groupFilter || lifecycleFilter ? '没有符合筛选条件的设备' : '暂无设备'} pagination={{ page: devicePage.data?.page ?? page, pageSize, total: devicePage.data?.total ?? 0, onChange: (next, size) => { setPage(next); setPageSize(size); } }} /></LoadingTable></div></div>

      {discovery.error ? <Notice tone="danger">{discovery.error}</Notice> : null}
      <Modal open={createOpen && platform.can('devices.write', 'device')} title="注册设备" description="" onClose={() => setCreateOpen(false)} wide footer={<><Button variant="secondary" onClick={() => createStep === 1 ? setCreateOpen(false) : setCreateStep((createStep - 1) as 1 | 2)}>{createStep === 1 ? '取消' : '上一步'}</Button>{createStep < 3 ? <Button onClick={advanceCreate} disabled={createStep === 1 && (!draft.name.trim() || !draft.externalId.trim() || !draft.productProfileId || (draft.kind === 'Child' && !draft.parentDeviceId))}>{createStep === 1 ? '下一步：连接配置' : '下一步：确认'}</Button> : <Button onClick={() => void createDevice()} disabled={submitting}>{submitting ? '注册中' : '校验并注册'}</Button>}</>}>
        <div className="creation-steps" aria-label="设备注册进度"><span data-active={createStep === 1} data-complete={createStep > 1}><b>1</b>设备与产品</span><i /><span data-active={createStep === 2} data-complete={createStep > 2}><b>2</b>连接配置</span><i /><span data-active={createStep === 3}><b>3</b>确认注册</span></div>
        {createStep === 1 ? <SubmitForm onSubmit={advanceCreate}>
          <FormField label="设备名称"><input value={draft.name} onChange={(event) => setDraft({ ...draft, name: event.target.value })} /></FormField>
          <FormField label="设备类型"><select value={draft.kind} onChange={(event) => { const kind = event.target.value; setDraft({ ...draft, kind, parentDeviceId: kind === 'Child' ? draft.parentDeviceId : '' }); }}><option value="Device">直连设备</option><option value="Gateway">网关</option><option value="Child">子设备</option></select></FormField>
          <FormField label="连接方式"><select value={effectiveConnectionMode} disabled={draft.kind === 'Child'} onChange={(event) => setDraft({ ...draft, connectionMode: event.target.value })}><option value="PlatformAuthenticated">设备主动上报</option><option value="DriverManaged">网关主动采集</option></select></FormField>
          <SearchableSelect label="产品版本" className="form-field--wide" value={draft.productProfileId} onChange={selectProfile} options={publishedProfiles.map((profile) => ({ value: String(profile.id), label: `${String(profile.name)} · V${String(profile.version)}`, description: String(profile.driverId) }))} />
          {draft.kind === 'Child' ? <SearchableSelect label="父网关" className="form-field--wide" value={draft.parentDeviceId} onChange={(value) => setDraft({ ...draft, parentDeviceId: value })} options={(parentOptions.data ?? []).filter((device) => device.kind === 'Gateway' && device.lifecycleStatus !== 'Decommissioned').map((device) => ({ value: String(device.id), label: String(device.name), description: String(device.externalId) }))} /> : null}
          <details className="form-field--wide"><summary>设备标识</summary><FormField label="设备唯一标识"><input readOnly={Boolean(discoveryId)} value={draft.externalId} onChange={(event) => setDraft({ ...draft, externalId: event.target.value })} /></FormField></details>
        </SubmitForm> : createStep === 2 ? <div className="schema-config-stack">
          <div className="configuration-summary"><div><span>产品</span><strong>{String(selectedProfile?.name ?? '暂无')} · V{String(selectedProfile?.version ?? '暂无')}</strong></div><div><span>驱动</span><strong className="mono-value">{String(selectedProfile?.driverId ?? '暂无')}</strong></div><div><span>连接</span><strong>{connectionModeLabel(effectiveConnectionMode)}</strong></div></div>
          <section className="schema-config-section"><header><div><strong>传输连接</strong></div></header><SchemaForm key={`${draft.productProfileId}-transport`} schemaText={selectedProfile?.transportConfigSchema} value={draft.transportConfig} onChange={(transportConfig) => setDraft({ ...draft, transportConfig })} emptyText="该 Profile 不需要额外的传输参数。" /></section>
          <section className="schema-config-section"><header><div><strong>设备参数</strong></div></header><DeviceParameterForm key={`${draft.productProfileId}-device`} profile={selectedProfile} value={draft.deviceConfig} onChange={(deviceConfig) => setDraft({ ...draft, deviceConfig })} emptyText="该 Profile 不需要额外的设备参数。" /></section>
        </div> : <div className="device-create-review">
          <dl className="definition-grid"><div><dt>设备</dt><dd>{draft.name}</dd></div><div><dt>设备标识</dt><dd className="mono-value">{draft.externalId}</dd></div><div><dt>类型</dt><dd>{deviceKindLabel(draft.kind)}</dd></div><div><dt>产品模型</dt><dd>{String(selectedProfile?.name ?? '—')} · V{String(selectedProfile?.version ?? '—')}</dd></div><div><dt>连接方式</dt><dd>{connectionModeLabel(effectiveConnectionMode)}</dd></div><div><dt>接入驱动</dt><dd className="mono-value">{String(selectedProfile?.driverId ?? '—')}</dd></div></dl>
        </div>}
        {error ? <Notice tone="danger">{error}</Notice> : null}
      </Modal>

      <DeviceControlModal device={controlTarget?.device ?? null} profile={controlTarget?.profile ?? null} onClose={() => setControlTarget(null)} />
    </>
  );
}

type DeviceDetailTab = 'calculations' | 'pipeline' | 'overview' | 'state' | 'history' | 'events' | 'commands' | 'model' | 'access';

function DeviceDetails({ device, parentName, onUpdated, onControl }: { device: DataRow; parentName?: unknown; onUpdated: (device: DataRow) => void; onControl: (profile: DataRow) => void }) {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const id = String(device.id);
  const [tab, setTab] = useState<DeviceDetailTab>(deviceTabFromHash);
  const [timePreset, setTimePreset] = useState<TimeRangePreset>('24h');
  const [rangeAnchor, setRangeAnchor] = useState(() => Date.now());
  const [pointFilter, setPointFilter] = useState('');
  const [customFrom, setCustomFrom] = useState('');
  const [customTo, setCustomTo] = useState('');
  const range = useMemo(() => resolveTimeRange(timePreset, rangeAnchor, customFrom, customTo), [timePreset, rangeAnchor, customFrom, customTo]);
  const detail = useApiQuery<{ connection: DataRow; credentials: DataRow[]; children: DataRow[]; profile: DataRow; readiness: DataRow }>(async (signal) => {
    const [connection, credentials, children, profile, readiness] = await Promise.all([
      platform.api.request<DataRow>(`/api/v1/devices/${id}/connection?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
      platform.api.request<DataRow[]>(`/api/v1/devices/${id}/credentials?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
      platform.api.request<DataRow[]>(`/api/v1/devices/${id}/children?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
      platform.api.request<DataRow>(`/api/v1/products/${String(device.productProfileId)}?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
      platform.api.request<DataRow>(`/api/v1/devices/${id}/readiness?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    ]);
    return { connection, credentials, children, profile, readiness };
  }, [platform.api, tenantId, id, device.productProfileId], true);
  const state = useApiQuery<{ latest: DataRow[]; shadow: DataRow }>(async (signal) => {
    const [latest, shadow] = await Promise.all([
      platform.api.request<DataRow[]>(`/api/v1/devices/${id}/state?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
      platform.api.request<DataRow>(`/api/v1/devices/${id}/shadow?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    ]);
    return { latest, shadow };
  }, [platform.api, tenantId, id], tab === 'state');
  const history = useApiQuery<DataRow[]>(async (signal) => {
    const query = new URLSearchParams({ tenantId, from: range.from, to: range.to, limit: '200' });
    if (pointFilter) query.set('pointId', pointFilter);
    return platform.api.requestAll<DataRow>(`/api/v1/devices/${id}/telemetry?${query}`, { signal });
  }, [platform.api, tenantId, id, range.from, range.to, pointFilter], tab === 'history' && range.valid);
  const commands = useApiQuery<DataRow[]>(
    (signal) => platform.api.request(`/api/v1/commands/?tenantId=${encodeURIComponent(tenantId)}&deviceId=${encodeURIComponent(id)}&limit=200`, { signal }),
    [platform.api, tenantId, id], tab === 'commands');
  const events = useApiQuery<DataRow[]>(async (signal) => {
    const query = new URLSearchParams({ tenantId, from: range.from, to: range.to, limit: '200' });
    return platform.api.requestAll<DataRow>(`/api/v1/devices/${id}/events?${query}`, { signal });
  }, [platform.api, tenantId, id, range.from, range.to], tab === 'events');
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [credentialOpen, setCredentialOpen] = useState(false);
  const [configurationOpen, setConfigurationOpen] = useState(false);
  const [keyId, setKeyId] = useState(() => `key-${crypto.randomUUID().slice(0, 8)}`);
  const [credentialType, setCredentialType] = useState<'PreSharedKey' | 'ApiToken'>('PreSharedKey');
  const [credentialDays, setCredentialDays] = useState('90');
  const [secret, setSecret] = useState<string | null>(null);
  const latestEvent = platform.events[0];
  const points = profilePoints(detail.data?.profile);
  const pointsById = new Map(points.map((point) => [point.pointId, point]));
  const propertyRows = profileRows(detail.data?.profile?.properties, '属性');
  const eventRows = profileRows(detail.data?.profile?.events, '事件');
  const functionRows = profileRows(detail.data?.profile?.functions, '功能');

  useEffect(() => {
    const syncTab = () => setTab(deviceTabFromHash());
    window.addEventListener('hashchange', syncTab);
    return () => window.removeEventListener('hashchange', syncTab);
  }, [id]);

  useEffect(() => {
    if (!latestEvent || !realtimeEventAffectsDevice(latestEvent, id)) return;
    if (latestEvent.type === 'telemetry.updated' && tab === 'state') state.reload();
    if (latestEvent.type === 'telemetry.updated' && tab === 'history') history.reload();
    if (latestEvent.type === 'device.event.received' && tab === 'events') events.reload();
    if (latestEvent.type === 'command.updated' && tab === 'commands') commands.reload();
    // reload callbacks are intentionally stable and the latest event identity is the trigger.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [latestEvent?.correlationId, latestEvent?.occurredAt, id, tab]);

  function reloadCurrentTab() {
    if (tab === 'state') state.reload();
    else if (tab === 'history') history.reload();
    else if (tab === 'events') events.reload();
    else if (tab === 'commands') commands.reload();
    else detail.reload();
  }

  function selectTab(next: DeviceDetailTab) {
    setTab(next);
    const query = new URLSearchParams(window.location.hash.split('?', 2)[1] ?? '');
    query.set('deviceId', id);
    if (next === 'overview') query.delete('tab');
    else query.set('tab', next);
    window.location.hash = `/devices?${query.toString()}`;
  }

  async function lifecycle(action: 'activate' | 'disable' | 'decommission') {
    setSubmitting(true); setError(null);
    try {
      const updated = await platform.api.request<DataRow>(`/api/v1/devices/${id}/${action}?tenantId=${encodeURIComponent(tenantId)}`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ expectedRevision: device.revision }),
      });
      onUpdated(updated);
    } catch (reason) { setError(reason instanceof Error ? reason.message : '状态变更失败'); }
    finally { setSubmitting(false); }
  }

  async function issueCredential() {
    setSubmitting(true); setError(null);
    try {
      const result = await platform.api.request<{ credential: DataRow; secret: string }>(`/api/v1/devices/${id}/credentials?tenantId=${encodeURIComponent(tenantId)}`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ type: credentialType, keyId: keyId.trim(), expiresAt: credentialDays ? new Date(Date.now() + Number(credentialDays) * 86_400_000).toISOString() : null }),
      });
      setSecret(result.secret);
      detail.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '凭证签发失败'); }
    finally { setSubmitting(false); }
  }

  async function revokeCredential(credential: DataRow) {
    if (!window.confirm(`撤销凭证“${String(credential.keyId)}”？使用该凭证的设备将无法继续接入。`)) return;
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/devices/${id}/credentials/${String(credential.id)}/revoke?tenantId=${encodeURIComponent(tenantId)}`, { method: 'POST' });
      detail.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '撤销失败'); }
    finally { setSubmitting(false); }
  }

  const stateColumns: readonly TableColumn[] = [
    { key: 'pointId', label: '属性', render: (row) => <span className="point-name"><strong>{pointsById.get(String(row.pointId))?.name ?? String(row.pointId)}</strong><small>{String(row.pointId)}</small></span> },
    { key: 'value', label: '当前值', render: (row) => formatPointValue(row.value, pointsById.get(String(row.pointId))) },
    { key: 'accessMode', label: '读写', render: (row) => pointAccessLabel(pointsById.get(String(row.pointId))?.accessMode) },
    { key: 'quality', label: '质量', render: (row) => <StatusText status={row.quality} /> },
    { key: 'source', label: '来源' },
    { key: 'observedAt', label: '采集时间', render: (row) => formatDate(row.observedAt) },
  ];
  const historyColumns: readonly TableColumn[] = [
    { key: 'pointId', label: '点位' },
    { key: 'value', label: '值' },
    { key: 'quality', label: '质量', render: (row) => <StatusText status={row.quality} /> },
    { key: 'source', label: '来源' },
    { key: 'late', label: '迟到', render: (row) => row.late ? '是' : '否' },
    { key: 'observedAt', label: '采集时间', render: (row) => formatDate(row.observedAt) },
  ];
  const commandColumns: readonly TableColumn[] = [
    { key: 'commandType', label: '功能' },
    { key: 'status', label: '状态', render: (row) => <StatusText status={row.status} /> },
    { key: 'resultCode', label: '结果码' },
    { key: 'resultMessage', label: '结果说明' },
    { key: 'attemptCount', label: '尝试次数' },
    { key: 'correlationId', label: '关联 ID' },
    { key: 'completedAt', label: '完成时间', render: (row) => formatDate(row.completedAt) },
  ];
  const eventColumns: readonly TableColumn[] = [
    { key: 'eventType', label: '事件类型' },
    { key: 'quality', label: '质量', render: (row) => <StatusText status={row.quality} /> },
    { key: 'source', label: '来源' },
    { key: 'payload', label: '事件内容', render: (row) => <span className="mono-value">{JSON.stringify(row.payload ?? {})}</span> },
    { key: 'observedAt', label: '发生时间', render: (row) => formatDate(row.observedAt) },
    { key: 'correlationId', label: '关联 ID' },
  ];

  return <div className="detail-stack">
    <section className="device-workbench-summary">
      <div className="device-workbench-summary__identity">
        <span><RadioTower /></span>
        <div><small>设备标识</small><strong>{String(device.externalId)}</strong><em>{deviceKindLabel(device.kind)} · {connectionModeLabel(device.connectionMode)}</em></div>
      </div>
      <div><small>连接状态</small><strong><StatusText status={detail.data?.connection.connectivity ?? device.connectivity ?? 'Unknown'} /></strong><em>{formatDate(detail.data?.connection.lastSeenAt ?? device.lastSeenAt)}</em></div>
      <div><small>产品模型</small><strong>{formatValue(detail.data?.profile.name)}</strong><em>V{formatValue(detail.data?.profile.version)} · {formatValue(detail.data?.profile.driverId)}</em></div>
      <div><small>模型能力</small><strong>{points.length} 个属性</strong><em>{profileFunctions(detail.data?.profile).length} 个功能</em></div>
    </section>
    <div className="detail-actions">
      <Button variant="secondary" size="small" disabled={!detail.data?.profile || device.lifecycleStatus === 'Decommissioned' || !platform.can('devices.write', 'device')} onClick={() => setConfigurationOpen(true)}>编辑配置</Button>
      <Button variant="secondary" size="small" onClick={() => { window.location.hash = `/map?deviceId=${id}`; }}>地图位置</Button>
      {device.lifecycleStatus === 'Active' && profileFunctions(detail.data?.profile).length > 0 ? <Button size="small" disabled={!platform.can('commands.execute', 'device')} onClick={() => onControl(detail.data!.profile)}><Play />设备控制</Button> : null}
      {device.lifecycleStatus === 'Provisioning' || device.lifecycleStatus === 'Disabled' ? <Button size="small" onClick={() => void lifecycle('activate')} disabled={submitting || !platform.can('devices.write', 'device')}><Power />激活</Button> : null}
      {device.lifecycleStatus === 'Active' ? <Button variant="secondary" size="small" onClick={() => void lifecycle('disable')} disabled={submitting || !platform.can('devices.write', 'device')}><PowerOff />停用</Button> : null}
      {device.lifecycleStatus !== 'Decommissioned' ? <ConfirmAction title="退役设备" description="退役后设备不能继续上报、控制或重新激活，历史数据和审计记录会保留。" confirmation={`确认退役“${String(device.name)}”？`} confirmLabel="确认退役" pendingLabel="退役中…" size="small" disabled={submitting || !platform.can('devices.write', 'device')} onConfirm={() => lifecycle('decommission')}>退役</ConfirmAction> : null}
      <Button variant="secondary" size="small" disabled={!platform.can('devices.write', 'device')} onClick={() => { setKeyId(`key-${crypto.randomUUID().slice(0, 8)}`); setCredentialOpen(true); setSecret(null); }}><KeyRound />签发凭证</Button>
      <Button variant="secondary" size="small" onClick={reloadCurrentTab}><RefreshCw />刷新当前页</Button>
    </div>
    {error ? <Notice tone="danger">{error}</Notice> : null}
    {configurationOpen && detail.data?.profile ? <DeviceConfigurationEditor device={device} profile={detail.data.profile} onClose={() => setConfigurationOpen(false)} onSaved={(updated) => { onUpdated(updated); detail.reload(); }} /> : null}
    <div className="section-tabs detail-tabs" role="tablist">
      {([['overview', '设备概览'], ['state', '实时状态'], ['history', '历史数据'], ['events', '设备事件'], ['commands', '控制记录'], ['pipeline', '数据链路'], ['calculations', '计算点'], ['model', '物模型'], ['access', '接入与拓扑']] as const).map(([value, label]) => <button key={value} role="tab" aria-selected={tab === value} data-active={tab === value} onClick={() => selectTab(value)}>{label}</button>)}
    </div>
    {tab === 'calculations' ? <CalculatedPointsPanel deviceId={id} profile={detail.data?.profile} /> : null}
    {tab === 'pipeline' ? <DataPipelinePanel deviceId={id} showEdge={device.connectionMode !== 'PlatformAuthenticated'} /> : null}
    {tab === 'overview' || tab === 'access' ? <GatewayOwnershipPanel key={id} deviceId={id} connectionMode={String(device.connectionMode)} onChanged={detail.reload} /> : null}
    {tab === 'overview' ? <LoadingTable loading={detail.loading} error={detail.error} onRetry={detail.reload}>
      <div className="detail-stack"><dl className="definition-grid">
        <div><dt>生命周期</dt><dd><StatusText status={device.lifecycleStatus} /></dd></div>
        <div><dt>连接状态</dt><dd><StatusText status={detail.data?.connection.connectivity ?? 'Unknown'} /></dd></div>
        <div><dt>最后在线</dt><dd>{formatDate(detail.data?.connection.lastSeenAt)}</dd></div>
        <div><dt>产品模型</dt><dd>{formatValue(detail.data?.profile.name)}</dd></div>
        <div><dt>Profile 版本</dt><dd>V{formatValue(detail.data?.profile.version)}</dd></div>
        <div><dt>驱动</dt><dd className="mono-value">{formatValue(detail.data?.profile.driverId)}</dd></div>
        <div><dt>连接方式</dt><dd>{connectionModeLabel(device.connectionMode)}</dd></div>
        <div><dt>设备类型</dt><dd>{deviceKindLabel(device.kind)}</dd></div>
        <div><dt>父网关</dt><dd>{device.parentDeviceId ? formatValue(parentName ?? '未找到') : '无（直连设备）'}</dd></div>
        <div><dt>激活时间</dt><dd>{formatDate(device.activatedAt)}</dd></div>
        <div><dt>创建时间</dt><dd>{formatDate(device.createdAt)}</dd></div>
        <div><dt>修订号</dt><dd>{formatValue(device.revision)}</dd></div>
      </dl>
      <Card title="激活前检查" description={`检查时间 ${formatDate(detail.data?.readiness.capturedAt)}`} actions={<StatusText status={detail.data?.readiness.ready ? 'Ready' : 'Failed'} />}>
        <div className="readiness-list">{((detail.data?.readiness.checks as DataRow[] | undefined) ?? []).map((check) => <div key={String(check.key)}><StatusText status={check.status} /><span><strong>{String(check.label)}</strong><small>{String(check.message)}</small>{check.errorCode ? <code>{String(check.errorCode)}</code> : null}</span>{check.action === 'issue-credential' ? <Button size="small" variant="secondary" onClick={() => { setKeyId(`key-${crypto.randomUUID().slice(0, 8)}`); setCredentialOpen(true); setSecret(null); }}>签发凭证</Button> : check.action ? <em>{readinessActionLabel(check.action)}</em> : null}</div>)}</div>
      </Card></div>
    </LoadingTable> : null}
    {tab === 'state' ? <LoadingTable loading={state.loading} error={state.error} onRetry={state.reload}>
      <div className="detail-stack">
        <div className="device-state-grid">
          {(state.data?.latest ?? []).slice(0, 8).map((item) => {
            const point = pointsById.get(String(item.pointId));
            return <article key={String(item.pointId)}>
              <header><span>{point?.name ?? String(item.pointId)}</span><StatusText status={item.quality} /></header>
              <strong>{formatPointValue(item.value, point)}</strong>
              <footer><code>{String(item.pointId)}</code><time>{formatDate(item.observedAt)}</time></footer>
            </article>;
          })}
        </div>
        <DataTable rows={state.data?.latest ?? []} columns={stateColumns} empty="设备暂无最新状态" />
        <div className="json-pair">
          <Card title="期望状态" actions={<Button size="small" variant="secondary" onClick={() => { window.location.hash = `/telemetry?deviceId=${encodeURIComponent(id)}&tab=shadow`; }}>参数配置</Button>} description={`版本 ${formatValue(state.data?.shadow.desiredVersion)}`}><pre className="json-viewer json-viewer--small">{JSON.stringify(state.data?.shadow.desired ?? {}, null, 2)}</pre></Card>
          <Card title="设备上报状态" description={`版本 ${formatValue(state.data?.shadow.reportedVersion)}`}><pre className="json-viewer json-viewer--small">{JSON.stringify(state.data?.shadow.reported ?? {}, null, 2)}</pre></Card>
        </div>
      </div>
    </LoadingTable> : null}
    {tab === 'history' ? <>
      <div className="table-toolbar"><div className="table-toolbar__actions">
        <select className="table-filter" aria-label="历史点位" value={pointFilter} onChange={(event) => setPointFilter(event.target.value)}><option value="">全部点位</option>{[...pointsById.values()].map((point) => <option key={point.pointId} value={point.pointId}>{point.name}</option>)}</select>
        <select className="table-filter" aria-label="历史时间范围" value={timePreset} onChange={(event) => { setTimePreset(event.target.value as TimeRangePreset); setRangeAnchor(Date.now()); }}><option value="1h">最近 1 小时</option><option value="6h">最近 6 小时</option><option value="24h">最近 24 小时</option><option value="7d">最近 7 天</option><option value="custom">自定义时间</option></select>
        {timePreset === 'custom' ? <><input type="datetime-local" aria-label="历史开始时间" value={customFrom} onChange={(event) => setCustomFrom(event.target.value)} /><input type="datetime-local" aria-label="历史结束时间" value={customTo} onChange={(event) => setCustomTo(event.target.value)} /></> : null}
        <Button variant="secondary" disabled={!history.data?.length} onClick={() => downloadData(`${String(device.name)}-历史数据`, history.data ?? [], historyColumns)}>导出数据</Button><Button variant="secondary" onClick={() => { setRangeAnchor(Date.now()); history.reload(); }}>刷新</Button>
      </div></div>
      {!range.valid ? <Notice tone="warning">请选择有效的开始与结束时间。</Notice> : <LoadingTable loading={history.loading} error={history.error} onRetry={history.reload}><TelemetryTrend rows={history.data ?? []} points={[...pointsById.values()]} pointId={pointFilter} /><DataTable rows={history.data ?? []} columns={historyColumns} empty="当前时间范围内暂无历史数据" /></LoadingTable>}
    </> : null}
    {tab === 'events' ? <LoadingTable loading={events.loading} error={events.error} onRetry={events.reload}><DataTable rows={events.data ?? []} columns={eventColumns} empty="最近 24 小时暂无设备事件" /></LoadingTable> : null}
    {tab === 'commands' ? <>
      <div className="table-toolbar"><span>最近 200 条控制记录</span>
        {platform.can('devices.read', 'command') ? <a href={`#/commands?deviceId=${encodeURIComponent(id)}`}>检索此设备的完整历史</a> : null}
      </div>
      <LoadingTable loading={commands.loading} error={commands.error} onRetry={commands.reload}>
        <DataTable rows={commands.data ?? []} columns={commandColumns} empty="该设备暂无控制记录" />
      </LoadingTable>
    </> : null}
    {tab === 'model' ? <LoadingTable loading={detail.loading} error={detail.error} onRetry={detail.reload}>
      <div className="profile-model-stack">
        <ModelSection title="属性" icon={<Gauge />} rows={propertyRows} empty="产品模型未定义属性" />
        <ModelSection title="功能" icon={<Boxes />} rows={functionRows} empty="产品模型未定义功能" />
        <ModelSection title="事件" icon={<RadioTower />} rows={eventRows} empty="产品模型未定义事件" />
      </div>
    </LoadingTable> : null}
    {tab === 'access' ? <LoadingTable loading={detail.loading} error={detail.error} onRetry={detail.reload}>
      <div className="detail-stack">
        <div className="detail-two-column">
          <Card title="访问凭证" actions={<span className="count-pill">{detail.data?.credentials.length ?? 0}</span>}>
            <DataTable rows={detail.data?.credentials ?? []} columns={[{ key: 'keyId', label: '凭证名称' }, { key: 'type', label: '类型', render: (row) => row.type === 'PreSharedKey' ? '预共享密钥' : row.type === 'ApiToken' ? 'API Token' : row.type === 'ClientCertificate' ? '证书（未启用）' : String(row.type) }, { key: 'status', label: '状态', render: (row) => <StatusText status={row.type === 'ClientCertificate' ? 'Disabled' : row.status === 'Active' && row.expiresAt && new Date(String(row.expiresAt)).getTime() <= Date.now() ? 'Expired' : row.status} /> }, { key: 'createdAt', label: '签发时间', render: (row) => formatDate(row.createdAt) }, { key: 'expiresAt', label: '到期时间', render: (row) => row.expiresAt ? formatDate(row.expiresAt) : '长期有效' }, { key: 'revoke', label: '操作', render: (row) => <Button size="small" variant="secondary" disabled={row.status !== 'Active' || submitting || !platform.can('devices.write', 'device')} onClick={() => void revokeCredential(row)}>撤销</Button> }]} />
          </Card>
          <Card title="子设备" actions={<span className="count-pill">{detail.data?.children.length ?? 0}</span>}>
            <DataTable rows={detail.data?.children ?? []} columns={[{ key: 'name', label: '名称' }, { key: 'externalId', label: '标识' }, { key: 'lifecycleStatus', label: '状态', render: (row) => <StatusText status={row.lifecycleStatus} /> }]} />
          </Card>
        </div>
        <div className="json-pair">
          <Card title="传输配置"><pre className="json-viewer json-viewer--small">{prettyJson(device.transportConfig)}</pre></Card>
          <Card title="设备配置"><pre className="json-viewer json-viewer--small">{prettyJson(device.deviceConfig)}</pre></Card>
        </div>
      </div>
    </LoadingTable> : null}
    <Modal open={credentialOpen} title="签发设备凭证" description="密钥只显示一次，请安全交付给设备。" onClose={() => { setCredentialOpen(false); setSecret(null); }} footer={<><Button variant="secondary" onClick={() => setCredentialOpen(false)}>关闭</Button>{!secret ? <Button onClick={() => void issueCredential()} disabled={!keyId.trim() || submitting}>签发</Button> : null}</>}>
      {!secret ? <div className="detail-stack"><FormField label="凭证名称"><input value={keyId} maxLength={128} onChange={(event) => setKeyId(event.target.value)} /></FormField><FormField label="认证方式"><select value={credentialType} onChange={(event) => setCredentialType(event.target.value as 'PreSharedKey' | 'ApiToken')}><option value="PreSharedKey">预共享密钥</option><option value="ApiToken">API Token</option></select></FormField><FormField label="有效期"><select value={credentialDays} onChange={(event) => setCredentialDays(event.target.value)}><option value="30">30 天</option><option value="90">90 天</option><option value="365">1 年</option><option value="">长期有效</option></select></FormField></div> : <Notice tone="warning"><strong>设备密钥</strong><div className="secret-value">{secret}</div></Notice>}
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
  </div>;
}

function ModelSection({ title, icon, rows, empty }: { title: string; icon: ReactNode; rows: DataRow[]; empty: string }) {
  const columns: readonly TableColumn[] = [
    { key: 'name', label: '名称' },
    { key: 'identifier', label: '标识', render: (row) => <code>{String(row.identifier)}</code> },
    { key: 'dataType', label: '数据类型' },
    { key: 'accessMode', label: '读写/策略', render: (row) => pointAccessLabel(row.accessMode) },
    { key: 'unit', label: '单位' },
  ];
  return <Card title={title} actions={<span className="model-section-count">{icon}{rows.length}</span>}><DataTable rows={rows} columns={columns} rowKey="identifier" empty={empty} /></Card>;
}

function profileRows(value: unknown, kind: string): DataRow[] {
  if (!Array.isArray(value)) return [];
  return value.filter((item): item is DataRow => typeof item === 'object' && item !== null).map((item, index) => ({
    ...item,
    identifier: item.pointId ?? item.eventType ?? item.functionId ?? `item-${index + 1}`,
    name: item.name ?? item.eventType ?? item.functionId ?? `${kind} ${index + 1}`,
    dataType: item.dataType ?? (kind === '功能' ? item.successCriterion : kind),
    accessMode: item.accessMode ?? item.riskLevel ?? '—',
    unit: item.unit ?? '—',
  }));
}

function formatPointValue(value: unknown, point?: ProfilePointDefinition): string {
  const formatted = typeof value === 'object' && value !== null ? JSON.stringify(value) : formatValue(value);
  return point?.unit ? `${formatted} ${point.unit}` : formatted;
}

function pointAccessLabel(value: unknown): string {
  return ({ Read: '只读', ReadOnly: '只读', Write: '只写', WriteOnly: '只写', ReadWrite: '可读写' } as Record<string, string>)[String(value)] ?? formatValue(value);
}

function deviceIdFromHash(): string {
  const query = window.location.hash.split('?', 2)[1] ?? '';
  return new URLSearchParams(query).get('deviceId') ?? '';
}

function deviceTabFromHash(): DeviceDetailTab {
  const query = window.location.hash.split('?', 2)[1] ?? '';
  const value = new URLSearchParams(query).get('tab');
  return value && ['state', 'history', 'events', 'commands', 'pipeline', 'calculations', 'model', 'access'].includes(value) ? value as DeviceDetailTab : 'overview';
}

function connectionModeLabel(value: unknown): string {
  return ({ PlatformAuthenticated: '主动上报', DriverManaged: '网关采集' } as Record<string, string>)[String(value)] ?? formatValue(value);
}

function readinessActionLabel(value: unknown): string {
  return ({
    'edit-configuration': '请修正设备配置',
    'start-gateway': '请启动匹配的 DeviceGateway',
    'activate-parent': '请先激活父网关',
    'edit-topology': '请修正设备拓扑',
    'replace-device': '请重新注册设备',
  } as Record<string, string>)[String(value)] ?? '需要处理';
}

function prettyJson(value: unknown): string {
  try {
    return JSON.stringify(typeof value === 'string' ? JSON.parse(value) : value ?? {}, null, 2);
  } catch {
    return String(value ?? '{}');
  }
}

export function realtimeEventAffectsDevice(event: PlatformRealtimeEvent, deviceId: string): boolean {
  if (event.resourceType === 'device' && event.resourceId === deviceId) return true;
  if (event.data && typeof event.data === 'object' && 'deviceId' in event.data)
    return String((event.data as { deviceId?: unknown }).deviceId ?? '') === deviceId;
  return false;
}
