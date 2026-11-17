import { useEffect, useState } from 'react';
import { Card } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { ConfirmAction, DataTable, LoadingTable, Notice, StatusText, formatDate, formatValue, type TableColumn } from './ProductUI';

const states: Record<string, string> = { Pending: '等待处理', WaitingOnline: '等待设备上线', Accepted: '等待下发', Dispatching: '正在下发', Sent: '等待设备回执', DeviceAcknowledged: '设备已应答', Verifying: '正在回读', Applying: '正在应用', AwaitingReport: '等待状态上报', Applied: '已应用', Superseded: '已被新版本替代', Rejected: '设备拒绝', Failed: '应用失败', TimedOut: '已超时', Expired: '已过期', Cancelled: '已取消' };
const qualities: Record<string, string> = { Good: '正常', Bad: '异常', Uncertain: '不确定', Offline: '离线' };
const codes: Record<string, string> = { 'shadow.report_missing': '尚无采样', 'shadow.report_quality': '采样品质异常', 'shadow.report_stale': '采样时间早于下发', 'shadow.value_mismatch': '采样与期望不一致', 'command.succeeded': '回读一致' };
export function ShadowApplicationsPanel({ deviceId, version, points, onChanged }: { deviceId: string; version: number; points: ReadonlyMap<string, { name: string }>; onChanged: () => void }) {
  const platform = usePlatform(); const tenantId = platform.tenantId;
  const [error, setError] = useState('');
  const query = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/devices/${deviceId}/shadow/applications?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId, deviceId]);
  useEffect(() => { const interval = setInterval(query.reload, 3_000); return () => clearInterval(interval); }, [query.reload]);
  const applications = (query.data ?? []).map(row => ({ ...row, ...(row.data as DataRow) }));
  const current = applications.find(row => Number(row.desiredVersion) === version);
  const results = (current?.results as DataRow[] | undefined) ?? [];
  const columns: readonly TableColumn[] = [
    { key: 'pointId', label: '参数', render: row => points.get(String(row.pointId))?.name ?? String(row.pointId) },
    { key: 'desired', label: '期望值', render: row => formatValue(row.desired) },
    { key: 'actual', label: '设备采样', render: row => formatValue(row.actual) },
    { key: 'status', label: '状态', render: row => <StatusText status={row.status === 'Applied' ? 'Succeeded' : ['Applying', 'AwaitingReport', 'WaitingOnline'].includes(String(row.status)) ? 'Pending' : row.status} label={states[String(row.status)] ?? String(row.status)} /> },
    { key: 'quality', label: '品质', render: row => <StatusText status={row.quality} label={qualities[String(row.quality)] ?? '—'} /> },
    { key: 'observedAt', label: '采样时间', render: row => formatDate(row.observedAt) },
    { key: 'code', label: '结果', render: row => codes[String(row.code)] ?? (row.code ? String(row.code) : '—') },
  ];
  async function rollback(row: DataRow) {
    setError('');
    try {
      await platform.api.request(`/api/v1/devices/${deviceId}/shadow/applications/${String(row.id)}/rollback?tenantId=${encodeURIComponent(tenantId)}`, {
        method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Control-Confirmation': 'platform.property.write' }, body: JSON.stringify({ expectedVersion: version }),
      });
      query.reload(); onChanged();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '回滚失败'); }
  }
  return <Card title="参数应用" description={current ? `版本 ${version} · ${states[String(current.status)] ?? String(current.status)}` : `版本 ${version} · 尚未下发`}>
    <LoadingTable loading={query.loading && !query.data} error={query.error} onRetry={query.reload}>
      <DataTable rows={results} columns={columns} showPagination={results.length > 10} empty={current?.status === 'WaitingOnline' ? '设备上线后自动下发' : '保存并下发后查看逐项结果'} />
      {current?.error ? <Notice tone="danger">{String(current.error)}</Notice> : null}
      {error ? <Notice tone="danger">{error}</Notice> : null}
      {applications.length ? <details><summary>应用记录</summary><DataTable rows={applications} columns={[
        { key: 'desiredVersion', label: '版本' }, { key: 'status', label: '状态', render: row => <StatusText status={row.status === 'Applied' ? 'Succeeded' : ['Applying', 'AwaitingReport', 'WaitingOnline'].includes(String(row.status)) ? 'Pending' : row.status} label={states[String(row.status)] ?? String(row.status)} /> },
        { key: 'createdAt', label: '提交时间', render: row => formatDate(row.createdAt) },
        { key: 'deadline', label: '有效期', render: row => formatDate(row.deadline) },
        { key: 'rollback', label: '操作', render: row => <ConfirmAction size="small" title="回滚设备参数" description="使用本次下发前的正常采样创建新版本，重新下发并核验。" confirmLabel="回滚并下发" disabled={!platform.can('commands.execute', 'device') || !platform.can('shadow.write', 'device') || !Object.keys((row.beforeValues as DataRow | undefined) ?? {}).length || Object.keys((row.beforeValues as DataRow | undefined) ?? {}).length !== Object.keys((row.values as DataRow | undefined) ?? {}).length} onConfirm={() => rollback(row)}>回滚</ConfirmAction> },
      ]} /></details> : null}
    </LoadingTable>
  </Card>;
}
