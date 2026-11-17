import { useEffect, useState } from 'react';
import { Button } from '@iot-platform/ui';
import { RefreshCw } from 'lucide-react';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { DataTable, FormField, LoadingTable, StatusText, formatDate, type TableColumn } from './ProductUI';

export function DiscoveryCandidatesPanel({ sourceDeviceId }: { sourceDeviceId?: string }) {
  const platform = usePlatform(); const [page, setPage] = useState(1); const [size, setSize] = useState(10); const [state, setState] = useState('Pending');
  const params = new URLSearchParams({ tenantId: platform.tenantId, page: String(page), pageSize: String(size) });
  if (sourceDeviceId) params.set('sourceDeviceId', sourceDeviceId); if (state) params.set('state', state);
  const url = params.toString();
  const query = useApiQuery<DataRow>((signal) => platform.api.request(`/api/v1/device-discoveries/?${url}`, { signal }), [platform.api, url], platform.can('diagnostics.read', 'device'));
  useEffect(() => { const timer = window.setInterval(query.reload, 10_000); return () => window.clearInterval(timer); }, [query.reload]);
  const columns: readonly TableColumn[] = [
    { key: 'name', label: '发现设备' }, { key: 'externalId', label: '设备标识' }, { key: 'driverId', label: '接入驱动' },
    { key: 'discoveredAt', label: '发现时间', render: r => formatDate(r.discoveredAt) },
    { key: 'state', label: '状态', render: r => <StatusText status={r.registeredDeviceId ? 'Succeeded' : 'Pending'} label={r.registeredDeviceId ? '已录入' : '待确认'} /> },
    { key: 'action', label: '操作', render: r => r.registeredDeviceId ? <a href={`#/devices?deviceId=${encodeURIComponent(String(r.registeredDeviceId))}`}>查看设备</a> : <Button size="small" variant="secondary" disabled={!platform.can('devices.write', 'device')} onClick={() => { window.location.hash = `/devices?create=true&discoveryId=${encodeURIComponent(String(r.id))}`; }}>确认并录入</Button> },
  ];
  return <section className="pipeline-panel"><div className="section-heading-row"><h3 className="panel-title">发现候选</h3><Button variant="secondary" onClick={query.reload}><RefreshCw />刷新</Button></div>
    <FormField label="录入状态"><select value={state} onChange={e => { setState(e.target.value); setPage(1); }}><option value="Pending">待确认</option><option value="Registered">已录入</option><option value="">全部</option></select></FormField>
    <LoadingTable loading={query.loading} error={query.error} onRetry={query.reload}><DataTable rows={(query.data?.items as DataRow[] | undefined) ?? []} columns={columns} empty="暂无设备发现候选" pagination={{ page, pageSize: size, total: Number(query.data?.total ?? 0), onChange: (next, count) => { setPage(next); setSize(count); } }} /></LoadingTable>
  </section>;
}
