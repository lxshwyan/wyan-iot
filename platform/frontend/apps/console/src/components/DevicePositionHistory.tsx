import { useMemo, useState } from 'react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { DataTable, FormField, LoadingTable, Notice, formatDate } from './ProductUI';
import { DeviceMapCanvas } from './DeviceMapCanvas';
import { trajectoryOverlay } from './map-overlays';
import { downloadData } from './export-data';
import { type DocumentPage } from '../app/document-data';

interface Fix extends DataRow { deviceId: string; longitude: number; latitude: number; observedAt: string; source: string; messageId: string; }
export function DevicePositionHistory({ deviceId, styleUrl }: { deviceId: string; styleUrl: string }) {
  const platform = usePlatform(); const [hours, setHours] = useState(24); const [anchor, setAnchor] = useState(Date.now());
  const result = useApiQuery<{ rows: Fix[]; total: number }>(async signal => { const rows: Fix[] = []; let total = 0;
    for (let page = 1; page <= 50; page++) { const query = new URLSearchParams({ tenantId: platform.tenantId, from: new Date(anchor - hours * 3600000).toISOString(), to: new Date(anchor).toISOString(), page: String(page), pageSize: '100' }); const batch = await platform.api.request<DocumentPage<Fix>>(`/api/v1/map/devices/${deviceId}/history?${query}`, { signal }); rows.push(...batch.items); total = batch.total; if (rows.length >= total) break; }
    return { rows, total };
  }, [platform.api, platform.tenantId, deviceId, hours, anchor]);
  const overlay = useMemo(() => trajectoryOverlay(result.data?.rows ?? [], 900), [result.data]);
  const positions = useMemo(() => (result.data?.rows ?? []).map(row => ({ ...row, status: 'Live' })), [result.data]);
  return <div className="detail-stack"><div className="inline-actions"><FormField label="位置历史范围"><select value={hours} onChange={event => { setHours(Number(event.target.value)); setAnchor(Date.now()); }}><option value={24}>最近24小时</option><option value={168}>最近7天</option><option value={720}>最近30天</option></select></FormField><Button variant="secondary" onClick={() => setAnchor(Date.now())}>刷新</Button><Button variant="secondary" disabled={!result.data?.rows.length} onClick={() => downloadData('设备位置历史', result.data?.rows ?? [], [{ key: 'observedAt', label: '时间' }, { key: 'longitude', label: 'WGS84经度' }, { key: 'latitude', label: 'WGS84纬度' }, { key: 'source', label: '来源' }])}>导出已加载记录</Button></div><LoadingTable loading={result.loading} error={result.error} onRetry={result.reload}>{result.data ? <>{result.data.total > result.data.rows.length ? <Notice tone="warning">本次展示前{result.data.rows.length}条，共{result.data.total}条，请缩小时间范围查看其余记录。</Notice> : null}<DeviceMapCanvas rows={positions} styleUrl={styleUrl} overlay={overlay} /><DataTable rows={result.data.rows} rowKey="messageId" columns={[{ key: 'observedAt', label: '位置时间', render: row => formatDate(row.observedAt) }, { key: 'source', label: '来源', render: row => row.source === 'Fixed' ? '固定位置变更' : '设备上报' }, { key: 'longitude', label: '经度' }, { key: 'latitude', label: '纬度' }]} empty="此范围没有位置历史" /></> : null}</LoadingTable></div>;
}
