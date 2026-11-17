import { useState } from 'react';
import { Boxes, RefreshCw } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { DataTable, LoadingTable, Modal, Notice, PageHeader, StatusText, TableToolbar, formatValue, useFilteredRows, type TableColumn } from '../components/ProductUI';

export function DriversPage() {
  const platform = usePlatform(); const tenantId = platform.tenantId; const [search, setSearch] = useState(''); const [selected, setSelected] = useState<DataRow | null>(null);
  const query = useApiQuery<DataRow>((signal) => platform.api.request(`/api/v1/operations/drivers?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const runtimeDrivers = (query.data?.drivers as DataRow[] | undefined) ?? [];
  const catalog = (query.data?.catalog as DataRow[] | undefined) ?? [];
  const catalogByDriver = catalog.filter((manifest, index) => catalog.findIndex((item) => item.driverId === manifest.driverId) === index);
  const allDriverIds = [...new Set([...runtimeDrivers, ...catalogByDriver].map((item) => String(item.driverId)))];
  const driverRows = allDriverIds.map((driverId) => {
    const driver = runtimeDrivers.find((item) => item.driverId === driverId) ?? {};
    const manifest = catalogByDriver.find((item) => item.driverId === driverId);
    return { ...manifest, ...driver, driverId, protocol: manifest?.protocol ?? driverId, support: manifest?.support, certification: manifest?.certification, runtimeStatus: driver.runtimeStatus ?? 'Available' };
  });
  const rows = useFilteredRows(driverRows, search, ['protocol', 'driverId', 'support', 'versionRanges', 'platformContractRanges', 'runtimeStatus']);
  const columns: readonly TableColumn[] = [
    { key: 'protocol', label: '协议', width: '16%' },
    { key: 'driverId', label: '驱动 ID', width: '19%', render: (row) => <span className="mono-value">{formatValue(row.driverId)}</span> },
    { key: 'runtimeStatus', label: '运行状态', width: '12%', render: (row) => <StatusText status={row.runtimeStatus} /> },
    { key: 'installedVersions', label: '已安装版本', width: '14%' },
    { key: 'profileCount', label: 'Profile', width: '9%' },
    { key: 'deviceCount', label: '设备', width: '8%' },
    { key: 'instanceCount', label: '实例', width: '8%' },
    { key: 'certification', label: '认证等级', width: '14%', render: (row) => certificationLabel(row.certification) },
  ];
  const selectedManifest = catalog.find((manifest) => manifest.driverId === selected?.driverId);
  const selectedInstances = Array.isArray(selected?.instances) ? selected.instances as DataRow[] : [];
  const instanceColumns: readonly TableColumn[] = [
    { key: 'deviceName', label: '设备', width: '22%', render: (row) => <div><strong>{formatValue(row.deviceName)}</strong><small className="table-subline mono-value">{formatValue(row.externalId)}</small></div> },
    { key: 'gatewayId', label: '所属网关', width: '18%' },
    { key: 'state', label: '状态', width: '10%', render: (row) => <StatusText status={row.state} /> },
    { key: 'operations', label: '操作数', width: '10%' },
    { key: 'failures', label: '失败', width: '8%' },
    { key: 'timeouts', label: '超时', width: '8%' },
    { key: 'droppedPushMessages', label: '丢弃上报', width: '10%' },
    { key: 'lastError', label: '最后错误', width: '14%' },
    { key: 'pipeline', label: '数据链路', render: row => <a href={`#/diagnostics?deviceId=${encodeURIComponent(String(row.deviceId))}`}>查看链路</a> },
  ];
  const catalogNotice = query.data?.note
    ? String(query.data.note)
    : !query.loading && catalogByDriver.length === 0
      ? '没有活动 Gateway 上报驱动 Manifest。启动 DeviceGateway 后，已安装插件会自动出现在这里，不需要修改前端。'
      : null;
  return <>
    <PageHeader title="驱动与协议" description="" actions={<>{platform.can('runtime.manage', 'driver-package') ? <a className="ui-button ui-button--primary" href="#/driver-packages">驱动包与部署</a> : null}<Button variant="secondary" onClick={query.reload}><RefreshCw />刷新</Button></>} />
    {catalogNotice ? <Notice tone="warning">{catalogNotice}</Notice> : null}
    <TableToolbar search={search} onSearch={setSearch} placeholder="搜索协议、驱动或认证说明…" />
    <LoadingTable loading={query.loading} error={query.error} onRetry={query.reload}><DataTable rows={rows} columns={columns} onRowClick={setSelected} empty="暂无 Profile 声明驱动" /></LoadingTable>
    <Modal open={Boolean(selected)} title={String(selected?.driverId ?? '')} description="驱动安装、配置契约、实例与分配详情" onClose={() => setSelected(null)} wide footer={selectedManifest ? <Button disabled={!platform.can('products.write', 'product-profile')} onClick={() => { window.location.hash = `/products?create=true&driverId=${encodeURIComponent(String(selectedManifest.driverId))}`; }}><Boxes />使用此驱动创建产品</Button> : undefined}><div className="detail-stack"><dl className="definition-grid"><div><dt>运行时状态</dt><dd><StatusText status={selected?.runtimeStatus} /></dd></div><div><dt>运行来源</dt><dd>{formatValue(selected?.runtimeSource)}</dd></div><div><dt>已安装版本</dt><dd>{formatValue(selected?.installedVersions)}</dd></div><div><dt>协议</dt><dd>{formatValue(selected?.protocols)}</dd></div><div><dt>运行实例</dt><dd>{formatValue(selected?.runningInstances)} / {formatValue(selected?.instanceCount)}</dd></div><div><dt>失败 / 超时</dt><dd>{formatValue(selected?.failures)} / {formatValue(selected?.timeouts)}</dd></div><div><dt>最后错误</dt><dd>{formatValue(selected?.lastError)}</dd></div><div><dt>设备数</dt><dd>{formatValue(selected?.deviceCount)}</dd></div><div><dt>需驱动设备</dt><dd>{formatValue(selected?.runtimeRequiredDeviceCount)}</dd></div><div><dt>主动上报设备</dt><dd>{formatValue(selected?.ingressManagedDeviceCount)}</dd></div><div><dt>Profile 数</dt><dd>{formatValue(selected?.profileCount)}</dd></div><div><dt>已发布 Profile</dt><dd>{formatValue(selected?.publishedProfileCount)}</dd></div><div><dt>版本约束</dt><dd>{formatValue(selected?.versionRanges)}</dd></div><div><dt>隔离模式</dt><dd>{formatValue(selectedManifest?.isolationMode)}</dd></div><div><dt>许可证</dt><dd>{formatValue(selectedManifest?.license)}</dd></div><div><dt>支持模型</dt><dd>{formatValue(selectedManifest?.models)}</dd></div><div><dt>配置项</dt><dd>{schemaFieldCount(selectedManifest?.transportConfigSchema) + schemaFieldCount(selectedManifest?.deviceConfigSchema)} 项</dd></div><div><dt>认证等级</dt><dd>{certificationLabel(selectedManifest?.certification)}</dd></div><div><dt>验证时间</dt><dd>{certificationDate(selectedManifest?.certification)}</dd></div></dl><div className="detail-section"><div className="section-heading"><div><h3>设备运行实例</h3><p className="muted">按设备查看操作、失败、超时、上报丢弃和最后错误</p></div></div><DataTable rows={selectedInstances} columns={instanceColumns} rowKey="instanceId" empty="当前没有活动的设备运行实例" /></div>{selectedManifest?.certification ? <CertificationEvidence certification={selectedManifest.certification as DataRow} /> : <Notice tone="warning">尚未提交可复现认证证据，不能据此承诺具体设备型号兼容。</Notice>}{selectedManifest?.support ? <Notice>{String(selectedManifest.support)}</Notice> : null}</div></Modal>
  </>;
}

function CertificationEvidence({ certification }: { certification: DataRow }) {
  return <div className="detail-section"><div className="section-heading"><div><h3>认证证据</h3><p className="muted">验证通过与待现场确认项分开显示</p></div></div><dl className="definition-grid"><div><dt>证据位置</dt><dd className="mono-value">{formatValue(certification.evidenceReference)}</dd></div><div><dt>已验证</dt><dd>{formatValue(certification.verifiedScenarios)}</dd></div><div><dt>待验证</dt><dd>{formatValue(certification.pendingScenarios)}</dd></div></dl></div>;
}

function certificationLabel(value: unknown): string {
  const level = value && typeof value === 'object' ? String((value as DataRow).level ?? '') : '';
  if (level === 'hardware') return '实机认证';
  if (level === 'protocol-fixture') return '协议夹具认证';
  if (level === 'configuration') return '配置校验';
  return '未认证';
}

function certificationDate(value: unknown): string {
  const raw = value && typeof value === 'object' ? (value as DataRow).verifiedAt : null;
  if (typeof raw !== 'string') return '—';
  const date = new Date(raw);
  return Number.isNaN(date.getTime()) ? '—' : date.toLocaleDateString('zh-CN');
}

function schemaFieldCount(value: unknown): number {
  try {
    const schema = typeof value === 'string' ? JSON.parse(value) as { properties?: Record<string, unknown> } : value as { properties?: Record<string, unknown> } | null;
    return schema?.properties ? Object.keys(schema.properties).length : 0;
  } catch {
    return 0;
  }
}
