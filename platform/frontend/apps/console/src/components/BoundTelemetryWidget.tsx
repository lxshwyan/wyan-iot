import { useEffect, useMemo } from 'react';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { profilePoints } from './ProfileCapabilities';
import { EmptyState, LoadingTable, MetricCard, formatDate, formatTelemetryValue, formatValue } from './ProductUI';
import { TelemetryTrend } from './TelemetryTrend';

export function BoundTelemetryWidget({ widget }: { widget: { title: string; type: string; configuration: Record<string, unknown> } }) {
  const platform = usePlatform();
  const deviceId = String(widget.configuration.deviceId ?? '');
  const pointId = String(widget.configuration.pointId ?? '');
  const range = String(widget.configuration.timePreset ?? '24h');
  const revision = platform.events.find((event) => event.resourceId === deviceId)?.occurredAt;
  const query = useApiQuery<{ rows: DataRow[]; profile: DataRow }>(async (signal) => {
    const device = await platform.api.request<DataRow>(`/api/v1/devices/${encodeURIComponent(deviceId)}?tenantId=${encodeURIComponent(platform.tenantId)}`, { signal });
    const profile = await platform.api.request<DataRow>(`/api/v1/products/${String(device.productProfileId)}?tenantId=${encodeURIComponent(platform.tenantId)}`, { signal });
    if (widget.type === 'telemetry-value') return { profile, rows: await platform.api.request<DataRow[]>(`/api/v1/devices/${deviceId}/state?tenantId=${encodeURIComponent(platform.tenantId)}`, { signal }) };
    const to = new Date(); const hours = ({ '1h': 1, '6h': 6, '24h': 24, '7d': 168 } as Record<string, number>)[range] ?? 24;
    const params = new URLSearchParams({ tenantId: platform.tenantId, pointId, from: new Date(to.getTime() - hours * 3_600_000).toISOString(), to: to.toISOString() });
    return { profile, rows: await platform.api.requestAll(`/api/v1/devices/${deviceId}/telemetry?${params}`, { signal }) };
  }, [platform.api, platform.tenantId, deviceId, pointId, range, widget.type, revision], Boolean(deviceId && pointId));
  useEffect(() => { const timer = window.setInterval(query.reload, 30_000); return () => window.clearInterval(timer); }, [query.reload]);
  const points = useMemo(() => profilePoints(query.data?.profile), [query.data?.profile]);
  if (!deviceId || !pointId) return <EmptyState label="请配置设备与点位" />;
  const point = points.find((item) => item.pointId === pointId);
  const sample = query.data?.rows.find((row) => row.pointId === pointId);
  return <LoadingTable loading={query.loading} error={query.error} onRetry={query.reload}>
    {widget.type === 'telemetry-trend' ? <TelemetryTrend title={widget.title} rows={query.data?.rows ?? []} points={points} pointId={pointId} />
      : <MetricCard label={widget.title} value={sample ? <span title={formatValue(sample.value)}>{formatTelemetryValue(sample.value)}</span> : '暂无数据'} unit={sample ? point?.unit ?? '' : ''} note={sample ? `${({ Good: '正常', Bad: '异常', Uncertain: '不确定', Offline: '离线' } as Record<string, string>)[String(sample.quality)] ?? '未知'} · ${formatDate(sample.observedAt)}` : ''} tone={sample && ['Bad', 'Offline'].includes(String(sample.quality)) ? 'danger' : 'neutral'} />}
  </LoadingTable>;
}
