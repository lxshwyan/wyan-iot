import { useEffect, useMemo, useState } from 'react';
import { Database, RefreshCw, Save, Search } from 'lucide-react';
import { Button, Card } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { downloadData } from '../components/export-data';
import { TelemetryTrend } from '../components/TelemetryTrend';
import { ShadowApplicationsPanel } from '../components/ShadowApplicationsPanel';
import { DeviceScopePicker } from '../components/DeviceScopePicker';
import { SchemaForm, validateSchemaValue, type JsonObject } from '../components/SchemaForm';
import {
  pointLabel,
  pointObjectSchema,
  profileForDevice,
  profilePoints,
  writableProfileProperties,
} from '../components/ProfileCapabilities';
import {
  ConfirmAction,
  DataTable,
  EmptyState,
  FormField,
  LoadingTable,
  Modal,
  Notice,
  PageHeader,
  StatusText,
  formatDate,
  formatValue,
  type TableColumn,
} from '../components/ProductUI';
import { filterTelemetryRows, resolveTimeRange, type TimeRangePreset } from './data-control-filters';

type DataTab = 'latest' | 'history' | 'aggregate' | 'shadow';

export function TelemetryPage() {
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
  const [deviceId, setDeviceId] = useState(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('deviceId') ?? '');
  const [devicePickerOpen, setDevicePickerOpen] = useState(false);
  const [tab, setTab] = useState<DataTab>(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('tab') === 'shadow' ? 'shadow' : new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('tab') === 'history' ? 'history' : 'latest');
  const [pointId, setPointId] = useState(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('pointId') ?? '');
  const [quality, setQuality] = useState('');
  const [source, setSource] = useState('');
  const [bucketSeconds, setBucketSeconds] = useState('300');
  const [timePreset, setTimePreset] = useState<TimeRangePreset>('24h');
  const [rangeAnchor, setRangeAnchor] = useState(() => Date.now());
  const [customFrom, setCustomFrom] = useState(() => toLocalDateTimeInput(Date.now() - 24 * 60 * 60 * 1_000));
  const [customTo, setCustomTo] = useState(() => toLocalDateTimeInput(Date.now()));
  const [desiredValues, setDesiredValues] = useState<JsonObject>({});
  const [saveError, setSaveError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const range = useMemo(() => resolveTimeRange(timePreset, rangeAnchor, customFrom, customTo), [customFrom, customTo, rangeAnchor, timePreset]);
  const selectedDevice = devices.data?.find((device) => String(device.id) === deviceId) ?? null;
  const profilesById = useMemo(() => new Map((profiles.data ?? []).map((profile) => [String(profile.id), profile])), [profiles.data]);
  const selectedProfile = profileForDevice(selectedDevice, profilesById);
  const points = useMemo(() => profilePoints(selectedProfile), [selectedProfile]);
  const pointsById = useMemo(() => new Map(points.map((point) => [point.pointId, point])), [points]);
  const writablePoints = useMemo(() => writableProfileProperties(selectedProfile), [selectedProfile]);
  const desiredSchema = useMemo(() => pointObjectSchema(writablePoints), [writablePoints]);
  const productName = selectedProfile ? `${String(selectedProfile.name)} · V${String(selectedProfile.version)}` : '未绑定产品模型';

  useEffect(() => {
    if (!deviceId && devices.data?.[0]?.id) setDeviceId(String(devices.data[0].id));
  }, [deviceId, devices.data]);

  useEffect(() => {
    if (selectedProfile && pointId && !points.some((point) => point.pointId === pointId)) setPointId('');
  }, [pointId, points]);

  const latest = useApiQuery<DataRow[]>(
    (signal) => platform.api.request(`/api/v1/devices/${deviceId}/state?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId, deviceId], Boolean(deviceId) && (tab === 'latest' || tab === 'shadow'));
  const history = useApiQuery<DataRow[]>(async (signal) => {
    const query = new URLSearchParams({ tenantId, from: range.from, to: range.to, limit: '500' });
    if (pointId.trim()) query.set('pointId', pointId.trim());
    return platform.api.requestAll<DataRow>(`/api/v1/devices/${deviceId}/telemetry?${query}`, { signal });
  }, [platform.api, tenantId, deviceId, pointId, range.from, range.to], Boolean(deviceId) && tab === 'history' && range.valid);
  const aggregates = useApiQuery<DataRow[]>(
    (signal) => platform.api.request(`/api/v1/devices/${deviceId}/telemetry/aggregate?${new URLSearchParams({ tenantId, from: range.from, to: range.to, pointId: pointId.trim(), bucketSeconds })}`, { signal }),
    [platform.api, tenantId, deviceId, pointId, bucketSeconds, range.from, range.to], Boolean(deviceId) && tab === 'aggregate' && Boolean(pointId.trim()) && range.valid);
  const shadow = useApiQuery<DataRow>(
    (signal) => platform.api.request(`/api/v1/devices/${deviceId}/shadow?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId, deviceId], Boolean(deviceId) && tab === 'shadow');

  useEffect(() => {
    if (isJsonObject(shadow.data?.desired)) setDesiredValues(shadow.data.desired);
    else if (shadow.data) setDesiredValues({});
  }, [shadow.data]);

  const latestRows = useMemo(() => filterTelemetryRows(latest.data ?? [], pointId, quality, source), [latest.data, pointId, quality, source]);
  const historyRows = useMemo(() => filterTelemetryRows(history.data ?? [], pointId, quality, source), [history.data, pointId, quality, source]);
  const aggregateRows = useMemo(() => (aggregates.data ?? []).filter((row) => !quality || String(row.quality) === quality), [aggregates.data, quality]);

  function refreshData() {
    setRangeAnchor(Date.now());
    latest.reload(); history.reload(); aggregates.reload(); shadow.reload();
  }

  function changeTimePreset(value: TimeRangePreset) {
    setTimePreset(value);
    setRangeAnchor(Date.now());
  }

  async function saveDesired(apply = false) {
    if (!deviceId || !shadow.data) return;
    const validationErrors = validateSchemaValue(desiredSchema, desiredValues);
    if (validationErrors.length) {
      setSaveError(validationErrors.join(' '));
      return;
    }
    setSaving(true); setSaveError(null);
    try {
      const saved = await platform.api.request<DataRow>(`/api/v1/devices/${deviceId}/shadow/desired?tenantId=${encodeURIComponent(tenantId)}`, {
        method: 'PUT', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ expectedVersion: shadow.data.desiredVersion, values: desiredValues }),
      });
      if (apply) await platform.api.request(`/api/v1/devices/${deviceId}/shadow/apply?tenantId=${encodeURIComponent(tenantId)}`, {
        method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Control-Confirmation': 'platform.property.write' }, body: JSON.stringify({ expectedVersion: saved.desiredVersion }),
      });
      shadow.reload(); latest.reload();
    } catch (reason) { setSaveError(reason instanceof Error ? reason.message : '期望状态保存失败'); }
    finally { setSaving(false); }
  }

  const latestColumns: readonly TableColumn[] = [
    { key: 'pointId', label: '点位', width: '22%', render: (row) => pointDisplay(row.pointId, pointsById) }, { key: 'value', label: '当前值', width: '18%', render: (row) => valueDisplay(row.value, row.pointId, pointsById) },
    { key: 'quality', label: '质量', width: '12%', render: (row) => <StatusText status={row.quality} /> },
    { key: 'source', label: '来源', width: '12%' }, { key: 'observedAt', label: '采集时间', width: '20%', render: (row) => formatDate(row.observedAt) },
    { key: 'messageId', label: '消息 ID', width: '20%' },
  ];
  const historyColumns: readonly TableColumn[] = [
    { key: 'pointId', label: '点位', render: (row) => pointDisplay(row.pointId, pointsById) }, { key: 'value', label: '值', render: (row) => valueDisplay(row.value, row.pointId, pointsById) }, { key: 'quality', label: '质量', render: (row) => <StatusText status={row.quality} /> },
    { key: 'source', label: '来源' }, { key: 'late', label: '迟到', render: (row) => row.late ? '是' : '否' }, { key: 'observedAt', label: '采集时间', render: (row) => formatDate(row.observedAt) },
  ];
  const aggregateColumns: readonly TableColumn[] = [
    { key: 'bucketStart', label: '时间桶', render: (row) => formatDate(row.bucketStart) }, { key: 'count', label: '样本数' }, { key: 'minimum', label: '最小值' },
    { key: 'maximum', label: '最大值' }, { key: 'average', label: '平均值' }, { key: 'sum', label: '合计' }, { key: 'quality', label: '质量' },
  ];

  return (
    <>
      <PageHeader title="设备数据" description="实时状态、历史趋势、聚合统计与设备影子" actions={<><Button variant="secondary" disabled={tab === 'shadow' || !(tab === 'latest' ? latestRows.length : tab === 'history' ? historyRows.length : aggregateRows.length)} onClick={() => downloadData(String(selectedDevice?.name ?? '设备数据'), tab === 'latest' ? latestRows : tab === 'history' ? historyRows : aggregateRows, tab === 'aggregate' ? aggregateColumns : tab === 'latest' ? latestColumns : historyColumns)}>导出数据</Button><Button variant="secondary" onClick={refreshData}><RefreshCw />刷新</Button></>} />
      <Card className="data-workbench">
        <div className="device-query-target">
          <div className="device-query-target__identity"><Database aria-hidden="true" /><span><strong>{selectedDevice ? String(selectedDevice.name) : '尚未选择设备'}</strong><small>{selectedDevice ? `${String(selectedDevice.externalId)} · ${productName}` : '按产品、分组、状态或设备标识快速定位'}</small></span>{selectedDevice ? <StatusText status={selectedDevice.connectivity} /> : null}</div>
          <Button variant="secondary" onClick={() => setDevicePickerOpen(true)}><Search />{selectedDevice ? '切换设备' : '选择设备'}</Button>
        </div>
        <div className="segmented-tabs" role="tablist">
          {([['latest', '最新状态'], ['history', '历史数据'], ['aggregate', '聚合统计'], ['shadow', '设备影子']] as const).map(([id, label]) => <button key={id} role="tab" aria-selected={tab === id} data-active={tab === id} onClick={() => setTab(id)}>{label}</button>)}
        </div>
        {tab !== 'shadow' ? <div className="data-filter-grid">
          <FormField label="数据点位"><select value={pointId} onChange={(event) => setPointId(event.target.value)}><option value="">{tab === 'aggregate' ? '请选择点位' : '全部点位'}</option>{points.map((point) => <option key={point.pointId} value={point.pointId}>{pointLabel(point)}</option>)}</select></FormField>
          <FormField label="数据质量"><select value={quality} onChange={(event) => setQuality(event.target.value)}><option value="">全部质量</option><option value="Good">正常</option><option value="Uncertain">不确定</option><option value="Bad">异常</option></select></FormField>
          {tab !== 'aggregate' ? <FormField label="数据来源"><select value={source} onChange={(event) => setSource(event.target.value)}><option value="">全部来源</option><option value="Driver">驱动采集</option><option value="Device">设备上报</option><option value="Gateway">网关转发</option></select></FormField> : null}
          {(tab === 'history' || tab === 'aggregate') ? <FormField label="时间范围"><select value={timePreset} onChange={(event) => changeTimePreset(event.target.value as TimeRangePreset)}><option value="1h">最近 1 小时</option><option value="6h">最近 6 小时</option><option value="24h">最近 24 小时</option><option value="7d">最近 7 天</option><option value="custom">自定义时间</option></select></FormField> : null}
          {tab === 'aggregate' ? <FormField label="统计间隔"><select value={bucketSeconds} onChange={(event) => setBucketSeconds(event.target.value)}><option value="60">1 分钟</option><option value="300">5 分钟</option><option value="900">15 分钟</option><option value="3600">1 小时</option></select></FormField> : null}
          {timePreset === 'custom' && (tab === 'history' || tab === 'aggregate') ? <><FormField label="开始时间"><input type="datetime-local" value={customFrom} onChange={(event) => setCustomFrom(event.target.value)} /></FormField><FormField label="结束时间"><input type="datetime-local" value={customTo} onChange={(event) => setCustomTo(event.target.value)} /></FormField></> : null}
        </div> : null}
      </Card>

      {!range.valid && (tab === 'history' || tab === 'aggregate') ? <Notice tone="warning">开始时间必须早于结束时间。</Notice> : null}
      {!deviceId ? <EmptyState label="选择设备查看数据" /> : null}
      {deviceId && tab === 'latest' ? <LoadingTable loading={latest.loading} error={latest.error} onRetry={latest.reload}><DataTable rows={latestRows} columns={latestColumns} empty="当前筛选条件下暂无最新状态" /></LoadingTable> : null}
      {deviceId && tab === 'history' && range.valid ? <LoadingTable loading={history.loading} error={history.error} onRetry={history.reload}><TelemetryTrend rows={historyRows} points={points} pointId={pointId} /><DataTable rows={historyRows} columns={historyColumns} empty="当前筛选条件下暂无历史数据" /></LoadingTable> : null}
      {deviceId && tab === 'aggregate' && !pointId.trim() ? <EmptyState label="选择点位查看聚合数据" /> : null}
      {deviceId && tab === 'aggregate' && pointId.trim() && range.valid ? <LoadingTable loading={aggregates.loading} error={aggregates.error} onRetry={aggregates.reload}><TelemetryTrend rows={aggregateRows} points={points} pointId={pointId} aggregate /><DataTable rows={aggregateRows} columns={aggregateColumns} empty="当前筛选条件下暂无聚合数据" /></LoadingTable> : null}
      {deviceId && tab === 'shadow' ? <LoadingTable loading={shadow.loading} error={shadow.error} onRetry={shadow.reload}>
        {shadow.data ? <div className="shadow-grid">
          <Card title="期望状态" description={`版本 ${formatValue(shadow.data.desiredVersion)}`} {...(writablePoints.length ? { actions: <div className="table-actions"><Button size="small" variant="secondary" onClick={() => void saveDesired()} disabled={saving || !platform.can('shadow.write', 'device')}><Save />保存</Button><ConfirmAction size="small" variant="primary" title="应用设备参数" description="将当前参数保存为新版本并下发到设备，回读一致后确认应用。" confirmLabel="保存并下发" disabled={saving || !platform.can('shadow.write', 'device') || !platform.can('commands.execute', 'device')} onConfirm={() => saveDesired(true)}>保存并下发</ConfirmAction></div> } : {})}><SchemaForm schemaText={desiredSchema} value={desiredValues} onChange={setDesiredValues} emptyText="该产品没有可写属性。" />{saveError ? <Notice tone="danger">{saveError}</Notice> : null}</Card>
          <Card title="设备当前参数"><DataTable rows={latestRows.filter(row => writablePoints.some(point => point.pointId === row.pointId))} columns={latestColumns.filter(column => !['source', 'messageId'].includes(column.key))} showPagination={writablePoints.length > 10} empty="尚未收到参数采样" /></Card>
        </div> : null}
        {shadow.data ? <ShadowApplicationsPanel key={`${deviceId}-${String(shadow.data.desiredVersion)}`} deviceId={deviceId} version={Number(shadow.data.desiredVersion)} points={pointsById} onChanged={shadow.reload} /> : null}
      </LoadingTable> : null}

      <Modal open={devicePickerOpen} title="选择查询设备" description="可按产品模型、多级分组和在线状态缩小范围。" onClose={() => setDevicePickerOpen(false)} wide footer={<Button variant="secondary" onClick={() => setDevicePickerOpen(false)}>关闭</Button>}>
        <DeviceScopePicker devices={devices.data ?? []} profiles={profiles.data ?? []} groups={groups.data ?? []} selectedIds={deviceId ? [deviceId] : []} mode="single" onChange={(ids) => setDeviceId(ids[0] ?? '')} onSingleComplete={() => setDevicePickerOpen(false)} />
      </Modal>
    </>
  );
}

function pointDisplay(value: unknown, pointsById: ReadonlyMap<string, ReturnType<typeof profilePoints>[number]>): string {
  const point = pointsById.get(String(value));
  return point ? `${point.name} · ${point.pointId}` : formatValue(value);
}

function valueDisplay(value: unknown, pointId: unknown, pointsById: ReadonlyMap<string, ReturnType<typeof profilePoints>[number]>): string {
  const unit = pointsById.get(String(pointId))?.unit;
  return `${formatValue(value)}${unit ? ` ${unit}` : ''}`;
}

function isJsonObject(value: unknown): value is JsonObject {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function toLocalDateTimeInput(value: number): string {
  const date = new Date(value);
  const offset = date.getTimezoneOffset() * 60 * 1_000;
  return new Date(date.getTime() - offset).toISOString().slice(0, 16);
}
