import { useState } from 'react';
import { RefreshCw } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { DataTable, LoadingTable, Modal, PageHeader, StatusText, TableToolbar, formatDate, formatValue, useFilteredRows, type TableColumn } from '../components/ProductUI';

export function AuditPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const query = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/audit?limit=500`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const [search, setSearch] = useState('');
  const [outcome, setOutcome] = useState('');
  const [selected, setSelected] = useState<DataRow | null>(null);
  const searched = useFilteredRows(query.data ?? [], search, ['actorSubjectId', 'action', 'resourceType', 'resourceId', 'summary', 'traceId', 'sourceIp']);
  const rows = outcome ? searched.filter((row) => row.outcome === outcome) : searched;
  const columns: readonly TableColumn[] = [
    { key: 'occurredAt', label: '时间', width: '18%', render: (row) => formatDate(row.occurredAt) },
    { key: 'actorSubjectId', label: '操作主体', width: '20%' }, { key: 'action', label: '操作', width: '17%' },
    { key: 'resourceType', label: '资源', width: '13%' }, { key: 'outcome', label: '结果', width: '10%', render: (row) => <StatusText status={row.outcome} /> },
    { key: 'summary', label: '摘要', width: '24%' },
  ];
  return <>
    <PageHeader title="审计日志" description="安全相关操作、拒绝结果与请求关联链路" actions={<><span className="count-pill" aria-label="审计查询范围">最近 500 条</span><Button variant="secondary" onClick={query.reload}><RefreshCw />刷新</Button></>} />
    <TableToolbar search={search} onSearch={setSearch} placeholder="搜索主体、操作、资源、Trace ID 或 IP" actions={<select className="table-filter" aria-label="筛选审计结果" value={outcome} onChange={(event) => setOutcome(event.target.value)}><option value="">全部结果</option><option value="Succeeded">成功</option><option value="Denied">拒绝</option><option value="Failed">失败</option></select>} />
    <LoadingTable loading={query.loading} error={query.error} onRetry={query.reload}><DataTable rows={rows} columns={columns} onRowClick={setSelected} empty="暂无审计记录" /></LoadingTable>
    <Modal open={Boolean(selected)} title="审计事件" description={formatDate(selected?.occurredAt)} onClose={() => setSelected(null)} wide><dl className="definition-grid"><div><dt>操作主体</dt><dd>{formatValue(selected?.actorSubjectId)}</dd></div><div><dt>结果</dt><dd><StatusText status={selected?.outcome} /></dd></div><div><dt>来源 IP</dt><dd>{formatValue(selected?.sourceIp)}</dd></div><div><dt>操作</dt><dd>{formatValue(selected?.action)}</dd></div><div><dt>资源类型</dt><dd>{formatValue(selected?.resourceType)}</dd></div><div><dt>资源 ID</dt><dd>{formatValue(selected?.resourceId)}</dd></div><div><dt>Trace ID</dt><dd className="mono-value">{formatValue(selected?.traceId)}</dd></div><div><dt>事件 ID</dt><dd className="mono-value">{formatValue(selected?.id)}</dd></div><div><dt>摘要</dt><dd>{formatValue(selected?.summary)}</dd></div></dl></Modal>
  </>;
}
