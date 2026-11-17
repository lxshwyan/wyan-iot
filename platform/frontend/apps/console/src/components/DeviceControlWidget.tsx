import { useState } from 'react';
import { Button } from '@iot-platform/ui';
import { Play } from 'lucide-react';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { DeviceControlModal } from './DeviceControlModal';
import { LoadingTable, StatusText } from './ProductUI';

export function DeviceControlWidget({ deviceId }: { deviceId: string }) {
  const platform = usePlatform();
  const [open, setOpen] = useState(false);
  const query = useApiQuery(async (signal) => {
    const device = await platform.api.request<DataRow>(`/api/v1/devices/${encodeURIComponent(deviceId)}?tenantId=${platform.tenantId}`, { signal });
    const profile = await platform.api.request<DataRow>(`/api/v1/products/${String(device.productProfileId)}?tenantId=${platform.tenantId}`, { signal });
    return { device, profile };
  }, [platform.api, platform.tenantId, deviceId]);
  return <LoadingTable loading={query.loading} error={query.error} onRetry={query.reload}>
    {query.data ? <div className="visualization-control"><strong>{String(query.data.device.name)}</strong><StatusText status={query.data.device.lifecycleStatus} /><Button disabled={query.data.device.lifecycleStatus !== 'Active' || !platform.can('commands.execute', 'device')} onClick={() => setOpen(true)}><Play />选择功能并控制</Button><DeviceControlModal device={open ? query.data.device : null} profile={open ? query.data.profile : null} onClose={() => setOpen(false)} onCompleted={query.reload} /></div> : null}
  </LoadingTable>;
}
