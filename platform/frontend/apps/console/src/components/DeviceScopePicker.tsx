import { useMemo, useState } from 'react';
import { CompactText } from './CompactText';
import { Button } from '@iot-platform/ui';
import type { DataRow } from '../app/PlatformContext';
import { DataTable, StatusText, TableToolbar, deviceKindLabel, formatDate, formatValue, type TableColumn } from './ProductUI';
import { deviceGroupPaths, filterDevicesByScope } from './device-scope';
import { GroupTree } from './GroupTree';
import { SearchableSelect } from './SearchableSelect';

export function DeviceScopePicker({
  devices,
  profiles,
  groups,
  selectedIds,
  mode,
  onChange,
  onSingleComplete,
  lockedProductProfileId = '',
  initialConnectivity = '',
}: {
  devices: DataRow[];
  profiles: DataRow[];
  groups: DataRow[];
  selectedIds: string[];
  mode: 'single' | 'multiple';
  onChange: (ids: string[]) => void;
  onSingleComplete?: () => void;
  lockedProductProfileId?: string;
  initialConnectivity?: string;
}) {
  const [search, setSearch] = useState('');
  const [productProfileId, setProductProfileId] = useState(lockedProductProfileId);
  const [groupId, setGroupId] = useState('');
  const [connectivity, setConnectivity] = useState(initialConnectivity);
  const profileNames = useMemo(() => new Map(profiles.map((profile) => [String(profile.id), `${String(profile.name)} · V${String(profile.version)}`])), [profiles]);
  const groupPaths = useMemo(() => deviceGroupPaths(groups), [groups]);
  const filtered = useMemo(() => filterDevicesByScope(devices, groups, {
    search,
    productProfileId: lockedProductProfileId || productProfileId,
    groupId,
    connectivity,
  }), [connectivity, devices, groupId, groups, lockedProductProfileId, productProfileId, search]);
  const selectedSet = useMemo(() => new Set(selectedIds), [selectedIds]);

  function selectSingle(device: DataRow) {
    onChange([String(device.id)]);
    onSingleComplete?.();
  }

  function toggle(deviceId: string) {
    onChange(selectedSet.has(deviceId) ? selectedIds.filter((id) => id !== deviceId) : [...selectedIds, deviceId]);
  }

  const columns: readonly TableColumn[] = [
    ...(mode === 'multiple' ? [{
      key: '__selected', label: '选择', width: '7%', render: (device: DataRow) => {
        const id = String(device.id);
        return <input type="checkbox" aria-label={`选择${String(device.name)}`} checked={selectedSet.has(id)} onChange={() => toggle(id)} />;
      },
    }] : []),
    { key: 'name', label: '设备', width: '24%', render: (device) => <div className="device-scope-picker__device"><CompactText value={String(device.name)} /><CompactText value={`${String(device.externalId)} · ${deviceKindLabel(device.kind)}`} secondary /></div> },
    { key: 'productProfileId', label: '产品模型', width: '24%', render: (device) => profileNames.get(String(device.productProfileId)) ?? formatValue(device.productProfileId) },
    { key: '__groups', label: '设备分组', width: '22%', render: (device) => groupPaths.get(String(device.id))?.join('、') || '未分组' },
    { key: 'connectivity', label: '连接状态', width: '12%', render: (device) => <StatusText status={device.connectivity} /> },
    { key: 'lastSeenAt', label: '最后通信', width: '18%', render: (device) => formatDate(device.lastSeenAt) },
  ];

  const filterActions = <>
    {!lockedProductProfileId ? <SearchableSelect label="按产品模型筛选" value={productProfileId} onChange={setProductProfileId} options={[{ value: '', label: '全部产品模型' }, ...profiles.map((profile) => ({ value: String(profile.id), label: `${String(profile.name)} · V${String(profile.version)}` }))]} /> : null}
    <select className="table-filter" aria-label="按连接状态筛选" value={connectivity} onChange={(event) => setConnectivity(event.target.value)}>
      <option value="">全部连接状态</option>
      <option value="Online">在线</option>
      <option value="Offline">离线</option>
      <option value="Unknown">未知</option>
    </select>
  </>;

  return <div className="device-scope-picker resource-workspace">
    <GroupTree groups={groups} value={groupId} onChange={setGroupId} />
    <div className="resource-workspace__content">
    <TableToolbar search={search} onSearch={setSearch} placeholder="搜索设备名称、标识或类型" actions={filterActions} />
    <div className="device-scope-picker__summary">
      <span>符合条件 <strong>{filtered.length}</strong> 台</span>
      {mode === 'multiple' ? <>
        <span>已选择 <strong>{selectedIds.length}</strong> 台</span>
        <div>
          <Button type="button" size="small" variant="secondary" disabled={!filtered.length} onClick={() => onChange([...new Set([...selectedIds, ...filtered.map((device) => String(device.id))])])}>选择筛选结果</Button>
          <Button type="button" size="small" variant="ghost" disabled={!selectedIds.length} onClick={() => onChange([])}>清空选择</Button>
        </div>
      </> : <span>选择后立即应用</span>}
    </div>
    <DataTable rows={filtered} columns={columns} {...(mode === 'single' ? { onRowClick: selectSingle, rowActionLabel: '选择' } : {})} empty="没有符合条件的设备" />
    </div>
  </div>;
}
