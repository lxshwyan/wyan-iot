import { useEffect, useState } from 'react';
import { Button, Card } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { ConfirmAction, LoadingTable, Notice, formatDate } from './ProductUI';
import { SearchableSelect } from './SearchableSelect';
import './gateway-ownership.css';

export function GatewayOwnershipPanel({ deviceId, connectionMode, onChanged }: { deviceId: string; connectionMode: string; onChanged: () => void }) {
  const platform = usePlatform(); const tenant = platform.tenantId;
  const [selected, setSelected] = useState(''); const [busy, setBusy] = useState(false); const [error, setError] = useState('');
  const query = useApiQuery<DataRow>((signal) => platform.api.request(`/api/v1/devices/${deviceId}/gateway/?tenantId=${encodeURIComponent(tenant)}`, { signal }), [platform.api, tenant, deviceId]);
  const assignment = query.data?.assignment as DataRow | null | undefined;
  const data = assignment?.data as DataRow | undefined;
  const gatewayId = String(data?.gatewayId ?? '');
  const gateways = (query.data?.gateways as DataRow[] | undefined) ?? [];
  const selectedGateway = gateways.find(g => g.gatewayId === selected);
  useEffect(() => { setSelected(gatewayId); }, [deviceId, gatewayId]);
  useEffect(() => { const timer = setInterval(query.reload, 5_000); return () => clearInterval(timer); }, [query.reload]);
  const inherited = Boolean(query.data && query.data.rootDeviceId !== deviceId);
  const leaseActive = Boolean(data?.leaseUntil && new Date(String(data.leaseUntil)).getTime() > Date.now());
  const pendingHandoff = data?.holderGateway && data.holderGateway !== data.gatewayId;
  async function assign() {
    setBusy(true); setError('');
    try {
      await platform.api.request(`/api/v1/devices/${deviceId}/gateway/?tenantId=${encodeURIComponent(tenant)}`, {
        method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ gatewayId: selected, expectedRevision: Number(data?.assignmentRevision ?? 0), authorizeGateway: !selectedGateway?.authorized && query.data?.canAuthorize === true }),
      });
      query.reload(); onChanged();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '分配失败'); }
    finally { setBusy(false); }
  }
  async function revokeAuthorization() {
    setBusy(true); setError('');
    try {
      await platform.api.request(`/api/v1/gateway-authorizations?tenantId=${encodeURIComponent(tenant)}`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ gatewayId: selected, enabled: false }) });
      query.reload(); onChanged();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '撤销授权失败'); }
    finally { setBusy(false); }
  }
  return <Card title={connectionMode === 'DriverManaged' ? '采集网关' : '下行网关'} description={pendingHandoff ? '正在移交采集' : data?.holderGateway && leaseActive ? '已取得执行租约' : connectionMode === 'DriverManaged' ? '等待分配或连接' : '未配置下行通道'}>
    <LoadingTable loading={query.loading && !query.data} error={query.error} onRetry={query.reload}>
      {inherited ? <Button variant="secondary" size="small" onClick={() => { window.location.hash = `/devices?deviceId=${encodeURIComponent(String(query.data?.rootDeviceId))}`; }}>沿用 {String(query.data?.rootDeviceName)} 的采集网关</Button> : <div className="gateway-owner-controls">
        <SearchableSelect label="执行网关" value={selected} onChange={setSelected} options={gateways.map(g => ({ value: String(g.gatewayId), label: String(g.gatewayId), description: `${g.online ? '在线' : '离线'}${g.authorized ? '' : ' · 需要组织授权'}` }))} placeholder="选择采集网关" emptyLabel="暂无可用网关" disabled={!platform.can('devices.write', 'device')} />
        <div className="table-actions"><Button size="small" disabled={!selected || !selectedGateway || busy || !platform.can('devices.write', 'device')} onClick={() => void assign()}>{selectedGateway && !selectedGateway.authorized ? '授权并分配' : '分配网关'}</Button>{selectedGateway?.authorized && query.data?.canAuthorize ? <ConfirmAction size="small" title="撤销网关组织授权" description="该网关将停止此组织的采集与控制。离线实例在租约截止时停止。" confirmLabel="撤销授权" disabled={busy} onConfirm={revokeAuthorization}>撤销组织授权</ConfirmAction> : null}</div>
      </div>}
      {pendingHandoff ? <Notice tone="warning">等待 {String(data?.holderGateway)} 停止采集；离线时最迟在 {formatDate(data?.leaseUntil)} 后交接。</Notice> : null}
      {data?.holderGateway ? <dl className="gateway-owner-facts"><div><dt>{leaseActive ? '当前执行' : '上次执行'}</dt><dd>{String(data.holderGateway)}</dd></div><div><dt>租约有效期</dt><dd>{formatDate(data.leaseUntil)}</dd></div></dl> : null}
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </LoadingTable>
  </Card>;
}
