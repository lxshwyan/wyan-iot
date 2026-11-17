import { useMemo, useState } from 'react';
import { MapPinned, Plus, RefreshCw, Settings2 } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { useDeviceMapData } from '../components/DeviceMapPanel';
import { DevicePositionHistory } from '../components/DevicePositionHistory';
import { DeviceMapCanvas } from '../components/DeviceMapCanvas';
import { DeviceLocationEditor } from '../components/DeviceLocationEditor';
import type { SelectedPlace } from '../components/PlaceSearch';
import { SearchableSelect } from '../components/SearchableSelect';
import { GroupTree } from '../components/GroupTree';
import { hasCoordinates, locationStatus } from '../components/map-data';
import { DataTable, FormField, LoadingTable, Modal, Notice, PageHeader, StatusText, TableToolbar, formatDate } from '../components/ProductUI';

export function MapPage() {
  const platform = usePlatform();
  const [historyDevice, setHistoryDevice] = useState<string | null>(null);
  const [groupId, setGroupId] = useState('');
  const [search, setSearch] = useState('');
  const [status, setStatus] = useState('');
  const [deviceId, setDeviceId] = useState(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('deviceId') ?? '');
  const [editorOpen, setEditorOpen] = useState(Boolean(deviceId));
  const [picked, setPicked] = useState<SelectedPlace | null>(null);
  const [mapPicking, setMapPicking] = useState(false);
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [styleUrl, setStyleUrl] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const query = useDeviceMapData(groupId);
  const groups = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/fleet/groups?tenantId=${platform.tenantId}`, { signal }), [platform.api, platform.tenantId]);
  const devices = useApiQuery<DataRow[]>((signal) => platform.api.requestAll(`/api/v1/devices/?tenantId=${platform.tenantId}`, { signal }), [platform.api, platform.tenantId], editorOpen);
  const rows = useMemo(() => (query.data?.rows ?? []).filter((row) => (!status || row.status === status) && `${String(row.name)} ${String(row.externalId)}`.toLocaleLowerCase().includes(search.trim().toLocaleLowerCase())), [query.data?.rows, search, status]);
  const mapped = rows.filter(hasCoordinates).length;
  function edit(id: string) { setDeviceId(id); setPicked(null); setEditorOpen(true); }
  async function saveSettings() {
    setSaving(true); setError(null);
    try { await platform.api.request(`/api/v1/map/settings?tenantId=${platform.tenantId}`, { method: 'PUT', body: JSON.stringify({ styleUrl: styleUrl.trim(), expectedRevision: query.data?.settings.revision ?? 0 }) }); setSettingsOpen(false); query.reload(); }
    catch (reason) { setError(reason instanceof Error ? reason.message : '地图设置保存失败'); }
    finally { setSaving(false); }
  }
  return <>
    <PageHeader title="设备地图" description="" actions={<><a className="ui-button ui-button--secondary" href="#/geofences">电子围栏</a><Button variant="secondary" onClick={query.reload}><RefreshCw />刷新</Button><Button variant="secondary" disabled={!platform.can('devices.write', 'device') || !query.data} onClick={() => { setStyleUrl(query.data?.settings.styleUrl ?? ''); setError(null); setSettingsOpen(true); }}><Settings2 />地图服务</Button><Button disabled={!platform.can('devices.write', 'device')} onClick={() => { setPicked(null); setEditorOpen(true); }}><Plus />配置位置</Button></>} />
    <TableToolbar search={search} onSearch={setSearch} placeholder="搜索设备名称或标识" actions={<>
      <select className="table-filter" aria-label="位置数据状态" value={status} onChange={(event) => setStatus(event.target.value)}><option value="">全部位置状态</option>{['Fixed', 'Live', 'Stale', 'Missing', 'Invalid', 'Restricted'].map((item) => <option key={item} value={item}>{locationStatus(item)}</option>)}</select>
    </>} />
    {groups.error ? <Notice tone="danger">分组读取失败：{groups.error}</Notice> : null}
    <LoadingTable loading={query.loading && !query.data} error={query.error} onRetry={query.reload}>
      <div className="resource-workspace"><GroupTree groups={groups.data ?? []} value={groupId} onChange={setGroupId} /><div className="resource-workspace__content"><div className={`map-workspace ${editorOpen ? 'map-workspace--editing' : ''}`}>
        {editorOpen ? <aside className="map-workspace__editor">
          <SearchableSelect label="选择设备" value={deviceId} onChange={edit} options={(devices.data ?? []).filter((device) => device.lifecycleStatus !== 'Decommissioned').map((device) => ({ value: String(device.id), label: String(device.name), description: String(device.externalId) }))} placeholder="搜索并选择设备" />
          {devices.error ? <Notice tone="danger">{devices.error}</Notice> : null}
          {deviceId ? <DeviceLocationEditor key={deviceId} deviceId={deviceId} picked={picked} onPreview={setPicked} onMapPicking={setMapPicking} onSaved={query.reload} onClose={() => { setEditorOpen(false); setPicked(null); }} /> : <Button variant="secondary" onClick={() => setEditorOpen(false)}>关闭配置</Button>}
        </aside> : null}
        <section className="map-workspace__view">
          <div className="map-workspace__status"><span><MapPinned />{mapped} 个可展示位置</span><span>{rows.length - mapped} 个等待或无效位置 · WGS84</span></div>
          {query.data ? <DeviceMapCanvas rows={rows} styleUrl={query.data.settings.styleUrl} onPick={(id) => edit(id)} selection={editorOpen ? picked : null} {...(editorOpen && deviceId && mapPicking ? { onCoordinatePick: (longitude: number, latitude: number) => setPicked({ longitude, latitude }) } : {})} /> : null}
          {!rows.length && !query.loading ? <div className="map-empty-action"><Button variant="secondary" disabled={!platform.can('devices.write', 'device')} onClick={() => setEditorOpen(true)}><Plus />为设备设置位置</Button></div> : null}
        </section>
      </div>
      <DataTable rows={rows} rowKey="deviceId" columns={[
        { key: 'name', label: '设备' }, { key: 'connectivity', label: '连接状态', render: (row) => <StatusText status={row.connectivity} /> },
        { key: 'status', label: '位置状态', render: (row) => locationStatus(row.status) },
        { key: 'label', label: '安装位置', render: (row) => row.label ? String(row.label) : row.status === 'Missing' ? '未配置位置' : row.source === 'Telemetry' ? '设备上报位置' : '地图选点' }, { key: 'observedAt', label: '位置时间', render: (row) => formatDate(row.observedAt) },
        { key: 'history', label: '轨迹', render: (row) => <Button variant="secondary" size="small" disabled={!platform.can('telemetry.read', 'device')} onClick={(event) => { event.stopPropagation(); setHistoryDevice(String(row.deviceId)); }}>位置历史</Button> },
      ]} onRowClick={(row) => edit(String(row.deviceId))} rowActionLabel="查看位置配置" empty="没有符合筛选条件的位置" />
      </div></div>
    </LoadingTable>
    <Modal open={Boolean(historyDevice)} title="设备位置历史" onClose={() => setHistoryDevice(null)} wide>{historyDevice && query.data ? <DevicePositionHistory deviceId={historyDevice} styleUrl={query.data.settings.styleUrl} /> : null}</Modal>
    <Modal open={settingsOpen} title="地图服务" description="默认使用 OpenFreeMap；也可填写自建或其他服务的 MapLibre 样式 JSON 地址。" onClose={() => setSettingsOpen(false)} footer={<><Button variant="secondary" onClick={() => setSettingsOpen(false)}>取消</Button><Button disabled={saving || !styleUrl.trim()} onClick={() => void saveSettings()}>{saving ? '保存中…' : '保存设置'}</Button></>}>
      {error ? <Notice tone="danger">{error}</Notice> : null}
      <FormField label="HTTPS 样式地址" hint="底图需与 WGS84 坐标匹配；保留地图数据署名。"><input type="url" value={styleUrl} maxLength={2048} onChange={(event) => setStyleUrl(event.target.value)} /></FormField>
    </Modal>
  </>;
}
