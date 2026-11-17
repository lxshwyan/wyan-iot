import { useEffect, useMemo, useState } from 'react';
import { RefreshCw, RotateCcw } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { ConfirmAction, DataTable, LoadingTable, Notice, StatusText, formatDate, formatValue, type TableColumn } from './ProductUI';

export function EdgeBufferPanel({ deviceId, deviceNames }: { deviceId?: string; deviceNames: ReadonlyMap<string, string> }) {
  const platform = usePlatform(); const tenant = platform.tenantId;
  const [busy, setBusy] = useState(false); const [error, setError] = useState(''); const [actionId, setActionId] = useState('');
  const params = new URLSearchParams({ tenantId: tenant }); if (deviceId) params.set('deviceId', deviceId);
  const url = params.toString();
  const query = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/device-pipeline/edge?${url}`, { signal }), [platform.api, url]);
  const action = useApiQuery<DataRow>((signal) => platform.api.request(`/api/v1/device-pipeline/edge/actions/${encodeURIComponent(actionId)}?tenantId=${encodeURIComponent(tenant)}`, { signal }), [platform.api, tenant, actionId], Boolean(actionId));
  const rows = useMemo(() => (query.data ?? []).flatMap(gateway => ((gateway.devices as DataRow[] | undefined) ?? []).map(device => ({ ...device, gatewayId: gateway.gatewayId, online: gateway.online, heartbeatAt: gateway.heartbeatAt }))), [query.data]);
  const writable = platform.can('diagnostics.capture', 'device') && platform.can('devices.write', 'device');
  useEffect(() => { setActionId(''); setError(''); }, [tenant, deviceId]);
  useEffect(() => { const timer = window.setInterval(query.reload, 10_000); return () => window.clearInterval(timer); }, [query.reload]);
  useEffect(() => {
    if (!actionId || !action.data || !['Pending', 'Running'].includes(String(action.data.state))) return undefined;
    const timer = window.setInterval(action.reload, 1500); return () => window.clearInterval(timer);
  }, [actionId, action.data, action.reload]);
  useEffect(() => { if (action.data?.state === 'Succeeded') query.reload(); }, [action.data?.state, query.reload]);
  async function submit(row: DataRow, name: 'RetryQuarantined' | 'DiscardExpired') {
    setBusy(true); setError('');
    try {
      const result = await platform.api.request<DataRow>('/api/v1/device-pipeline/edge/actions', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ tenantId: tenant, deviceId: row.deviceId, gatewayId: row.gatewayId, action: name, requestId: crypto.randomUUID(), confirmExpired: name === 'DiscardExpired' }),
      }); setActionId(String(result.id));
    } catch (reason) { setError(reason instanceof Error ? reason.message : '无法提交缓存操作，请刷新后重试。'); }
    finally { setBusy(false); }
  }
  const columns: readonly TableColumn[] = [
    ...(!deviceId ? [{ key: 'deviceId', label: '设备', render: (r: DataRow) => deviceNames.get(String(r.deviceId)) ?? String(r.deviceId) }] : []),
    { key: 'gatewayId', label: '网关', render: r => <><span>{formatValue(r.gatewayId)}</span><StatusText status={r.online ? 'Online' : 'Offline'} label={r.online ? '在线' : '心跳中断'} /></> },
    { key: 'pending', label: '待补传' }, { key: 'quarantined', label: '已隔离' }, { key: 'expired', label: '已过期' },
    { key: 'rejected', label: '容量拒收' },
    { key: 'oldestAt', label: '最早缓存', render: r => formatDate(r.oldestAt) },
    { key: 'lastError', label: '缓存错误码', render: r => <code>{formatValue(r.lastError)}</code> },
    ...(writable ? [{ key: 'actions', label: '操作', render: (r: DataRow) => <div className="table-actions">
      <Button size="small" variant="secondary" disabled={busy || !r.online || Number(r.quarantined) === 0} onClick={() => void submit(r, 'RetryQuarantined')}><RotateCcw />重试隔离数据</Button>
      <ConfirmAction size="small" disabled={busy || !r.online || Number(r.expired) === 0} title="清理已过期缓存" description="此设备所有已过期的缓存数据将从网关删除，无法恢复。" confirmLabel="清理已过期缓存" onConfirm={() => submit(r, 'DiscardExpired')}>清理过期</ConfirmAction>
    </div> }] : []),
  ];
  const actionData = action.data?.data as DataRow | undefined;
  return <section className="edge-buffer-panel" aria-label="边缘补传">
    <div className="section-heading-row"><h3 className="panel-title">边缘补传</h3><Button variant="secondary" onClick={query.reload}><RefreshCw />刷新</Button></div>
    {error || action.error ? <Notice tone="danger">{error || action.error}</Notice> : null}
    {action.data ? <Notice tone={action.data.state === 'Succeeded' ? 'success' : action.data.state === 'Expired' ? 'warning' : 'info'}>
      {action.data.state === 'Succeeded' ? `网关已执行，处理${String(actionData?.affected ?? 0)}条` : action.data.state === 'Expired' ? '操作已超时，请检查网关连接后重新提交。' : '已提交，等待网关执行。'}
    </Notice> : null}
    <LoadingTable loading={query.loading && !query.data} error={query.error} onRetry={query.reload}><DataTable rows={rows} columns={columns} empty={query.data?.length ? '网关没有待处理的设备缓存' : '未发现对应的边缘网关报告'} /></LoadingTable>
    {(query.data ?? []).some(g => !g.online) ? <Notice tone="warning">网关心跳已中断，表格显示最后收到的状态。恢复连接后自动补传。</Notice> : null}
  </section>;
}
