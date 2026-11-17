import { useEffect } from 'react';
import { Activity, ArrowUpRight, RefreshCw } from 'lucide-react';
import { Button, Card } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { profilePoints } from './ProfileCapabilities';
import { DataTable, EmptyState, LoadingTable, StatusText, formatDate, formatTelemetryValue, formatValue } from './ProductUI';

export function RecentTelemetryCard({ title }: { title: string }) {
  const platform = usePlatform(); const tenantId = platform.tenantId;
  const allowed = platform.can('telemetry.read', 'device') && platform.can('devices.read', 'device');
  const query = useApiQuery(async (signal) => {
    const page = await platform.api.request<{ items: DataRow[]; total: number }>(`/api/v1/devices/search?${new URLSearchParams({ tenantId, connectivity: 'Online', pageSize: '6', page: '1' })}`, { signal });
    const profiles = new Map<string, Promise<DataRow>>();
    for (const device of page.items) {
      const id = String(device.productProfileId);
      if (!profiles.has(id)) profiles.set(id, platform.api.request<DataRow>(`/api/v1/products/${id}?tenantId=${tenantId}`, { signal }));
    }
    const rows = (await Promise.all(page.items.map(async (device) => {
      const [state, profile] = await Promise.all([
        platform.api.request<DataRow[]>(`/api/v1/devices/${String(device.id)}/state?tenantId=${tenantId}`, { signal }), profiles.get(String(device.productProfileId))!,
      ]);
      const points = new Map(profilePoints(profile).map((point) => [point.pointId, point]));
      return state.map((sample): DataRow & { id: string } => {
        const point = points.get(String(sample.pointId));
        return { ...sample, id: `${String(device.id)}:${String(sample.pointId)}`, deviceId: device.id, deviceName: device.name, externalId: device.externalId, pointName: point?.name ?? sample.pointId, unit: point?.unit ?? '' };
      });
    }))).flat().sort((a, b) => Date.parse(String(b.observedAt)) - Date.parse(String(a.observedAt)) || a.id.localeCompare(b.id)).slice(0, 8);
    return { rows, onlineDevices: page.total, sampledDevices: page.items.length };
  }, [platform.api, tenantId], Boolean(tenantId) && allowed);
  useEffect(() => { if (!allowed) return; const timer = window.setInterval(query.reload, 30_000); return () => window.clearInterval(timer); }, [query.reload, allowed]);
  return <Card title={title} icon={<Activity />} accent="teal" className="recent-telemetry" actions={allowed ? <><Button variant="ghost" size="icon" aria-label="刷新最新数据" onClick={query.reload}><RefreshCw /></Button><a href="#/telemetry">全部数据<ArrowUpRight /></a></> : undefined}>
    {!allowed ? <EmptyState label="暂无设备数据查看权限" /> : <LoadingTable loading={query.loading} error={query.error} onRetry={query.reload}>
      <DataTable rows={query.data?.rows ?? []} showPagination={false} emptyHeader headerStyle="accent" empty="暂无设备上报" columns={[
        { key: 'deviceName', label: '设备', width: '29%', render: (row) => <span className="resource-cell"><a href={`#/devices?deviceId=${String(row.deviceId)}&tab=state`}>{String(row.deviceName)}</a><small>{String(row.externalId)}</small></span> },
        { key: 'pointName', label: '指标', width: '21%' },
        { key: 'value', label: '数据值', width: '20%', render: (row) => <span className="telemetry-reading"><strong title={formatValue(row.value)}>{formatTelemetryValue(row.value)}</strong>{row.unit ? <small>{String(row.unit)}</small> : null}<StatusText status={row.quality} /></span> },
        { key: 'observedAt', label: '采集时间', width: '30%', render: (row) => formatDate(row.observedAt) },
      ]} />
      <div className="section-footnote">在线设备最多取 6 台 · 显示最新 8 项属性</div>
    </LoadingTable>}
  </Card>;
}
