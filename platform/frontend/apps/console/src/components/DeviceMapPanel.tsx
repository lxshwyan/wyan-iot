import { useEffect } from 'react';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { DeviceMapCanvas } from './DeviceMapCanvas';
import { LoadingTable } from './ProductUI';

export function useDeviceMapData(groupId = '') {
  const platform = usePlatform();
  const query = useApiQuery(async (signal) => {
    const params = new URLSearchParams({ tenantId: platform.tenantId }); if (groupId) params.set('groupId', groupId);
    const [rows, settings] = await Promise.all([
      platform.api.requestAll<DataRow>(`/api/v1/map/locations?${params}`, { signal }),
      platform.api.request<{ styleUrl: string; revision: number; coordinateSystem: string }>(`/api/v1/map/settings?tenantId=${platform.tenantId}`, { signal }),
    ]);
    return { rows, settings };
  }, [platform.api, platform.tenantId, groupId]);
  useEffect(() => { const timer = window.setInterval(query.reload, 30_000); return () => window.clearInterval(timer); }, [query.reload]);
  return query;
}

export function DeviceMapPanel({ groupId = '' }: { groupId?: string }) {
  const query = useDeviceMapData(groupId);
  return <LoadingTable loading={query.loading && !query.data} error={query.error} onRetry={query.reload}>
    {query.data ? <DeviceMapCanvas rows={query.data.rows} styleUrl={query.data.settings.styleUrl} onPick={(id) => { window.location.hash = `/devices?deviceId=${encodeURIComponent(id)}`; }} /> : null}
  </LoadingTable>;
}
