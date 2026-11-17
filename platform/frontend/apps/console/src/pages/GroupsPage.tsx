import { useEffect, useMemo, useState, type ChangeEvent } from 'react';
import { Download, FolderTree, Plus, Tags, Trash2, Upload } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { ConfirmAction, DataTable, FormField, LoadingTable, Modal, Notice, PageHeader, SubmitForm, TableToolbar, formatDate, formatValue, useFilteredRows, type TableColumn } from '../components/ProductUI';

import { SearchableSelect } from '../components/SearchableSelect';
import { DeviceScopePicker } from '../components/DeviceScopePicker';
import { GroupTree } from '../components/GroupTree';

type Tab = 'groups' | 'tags';

export function GroupsPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const [tab, setTab] = useState<Tab>('groups');
  const [search, setSearch] = useState('');
  const [treeGroupId, setTreeGroupId] = useState('');
  const [createOpen, setCreateOpen] = useState(false);
  const [importOpen, setImportOpen] = useState(false);
  const [selected, setSelected] = useState<DataRow | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [groupDraft, setGroupDraft] = useState({ parentGroupId: '', name: '', description: '' });
  const [memberIds, setMemberIds] = useState<string[]>([]);
  const [tagDraft, setTagDraft] = useState({ deviceId: '', key: '', value: '' });
  const [importPayload, setImportPayload] = useState('');
  const [importResult, setImportResult] = useState<DataRow | null>(null);
  const groups = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/fleet/groups?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const tags = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/fleet/tags?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const devices = useApiQuery<DataRow[]>(async (signal) => {
    return platform.api.requestAll<DataRow>(`/api/v1/devices/?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal });
  }, [platform.api, tenantId], Boolean(tenantId));
  const profiles = useApiQuery<DataRow[]>((signal) => platform.api.requestAll(`/api/v1/products/?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const deviceNames = useMemo(() => new Map(devices.data?.map((device) => [String(device.id), String(device.name)])), [devices.data]);
  const groupRows = useMemo(() => flattenGroupRows(groups.data ?? []), [groups.data]);
  const groupNames = useMemo(() => new Map(groupRows.map((group) => [String(group.id), String(group.__path)])), [groupRows]);
  const source = tab === 'groups' ? groups : tags;
  const rows = useFilteredRows(tab === 'groups' ? groupRows.filter((group) => !treeGroupId || group.id === treeGroupId || String(group.__path).startsWith((groupNames.get(treeGroupId) ?? '') + ' / ')) : (source.data ?? []), search, tab === 'groups' ? ['name', 'description', 'memberCount', '__path'] : ['deviceId', 'key', 'value']);
  const columns: readonly TableColumn[] = tab === 'groups' ? [
    { key: 'name', label: '分组名称', width: '32%', render: (row) => <span className="group-tree-name" style={{ paddingLeft: `${Number(row.__depth ?? 0) * 1.35}rem` }}><FolderTree />{String(row.name)}</span> },
    { key: 'parentGroupId', label: '上级分组', width: '22%', render: (row) => row.parentGroupId ? groupNames.get(String(row.parentGroupId)) ?? '—' : '顶级分组' },
    { key: 'memberCount', label: '直属设备', width: '11%' },
    { key: 'description', label: '说明', width: '20%' },
    { key: 'updatedAt', label: '更新时间', width: '15%', render: (row) => formatDate(row.updatedAt) },
  ] : [
    { key: 'deviceId', label: '设备', width: '28%', render: (row) => deviceNames.get(String(row.deviceId)) ?? String(row.deviceId) },
    { key: 'key', label: '标签键', width: '24%' }, { key: 'value', label: '标签值', width: '28%' },
    { key: 'updatedAt', label: '更新时间', width: '20%', render: (row) => formatDate(row.updatedAt) },
  ];

  useEffect(() => {
    if (tab !== 'groups' || !selected) return;
    setGroupDraft({ parentGroupId: String(selected.parentGroupId ?? ''), name: String(selected.name ?? ''), description: String(selected.description ?? '') });
    setMemberIds(Array.isArray(selected.deviceIds) ? selected.deviceIds.map(String) : []);
  }, [selected, tab]);

  async function createGroup() {
    setSubmitting(true); setError(null);
    try {
      const created = await platform.api.request<DataRow>('/api/v1/fleet/groups', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, parentGroupId: groupDraft.parentGroupId || null, name: groupDraft.name.trim(), description: groupDraft.description.trim() || null }) });
      setCreateOpen(false); groups.reload(); setSelected(created);
    } catch (reason) { setError(reason instanceof Error ? reason.message : '分组创建失败'); }
    finally { setSubmitting(false); }
  }

  async function saveGroup() {
    if (!selected) return;
    setSubmitting(true); setError(null);
    try {
      await platform.api.request<DataRow>(`/api/v1/fleet/groups/${encodeURIComponent(String(selected.id))}?tenantId=${encodeURIComponent(tenantId)}`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ expectedRevision: selected.revision, parentGroupId: groupDraft.parentGroupId || null, name: groupDraft.name.trim(), description: groupDraft.description.trim() || null, deviceIds: memberIds }) });
      setSelected(null); groups.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '分组保存失败'); }
    finally { setSubmitting(false); }
  }

  async function deleteGroup() {
    if (!selected) return;
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/fleet/groups/${encodeURIComponent(String(selected.id))}?tenantId=${encodeURIComponent(tenantId)}`, { method: 'DELETE' });
      setSelected(null); groups.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '分组删除失败'); }
    finally { setSubmitting(false); }
  }

  async function saveTag() {
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/fleet/devices/${encodeURIComponent(tagDraft.deviceId)}/tags/${encodeURIComponent(tagDraft.key.trim())}?tenantId=${encodeURIComponent(tenantId)}`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ value: tagDraft.value.trim() }) });
      setCreateOpen(false); tags.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '标签保存失败'); }
    finally { setSubmitting(false); }
  }

  async function deleteTag() {
    if (!selected) return;
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/fleet/devices/${encodeURIComponent(String(selected.deviceId))}/tags/${encodeURIComponent(String(selected.key))}?tenantId=${encodeURIComponent(tenantId)}`, { method: 'DELETE' });
      setSelected(null); tags.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '标签删除失败'); }
    finally { setSubmitting(false); }
  }

  async function exportFleet() {
    setError(null);
    try {
      const content = await platform.api.request<DataRow>(`/api/v1/fleet/export?tenantId=${encodeURIComponent(tenantId)}`);
      const url = URL.createObjectURL(new Blob([JSON.stringify(content, null, 2)], { type: 'application/json' }));
      const anchor = document.createElement('a'); anchor.href = url; anchor.download = `iot-fleet-${new Date().toISOString().slice(0, 10)}.json`; anchor.click(); URL.revokeObjectURL(url);
    } catch (reason) { setError(reason instanceof Error ? reason.message : '导出失败'); }
  }

  function loadImportFile(event: ChangeEvent<HTMLInputElement>) {
    const file = event.target.files?.[0];
    if (file) void file.text().then(setImportPayload).catch(() => setError('无法读取导入文件'));
  }

  async function importDevices() {
    setSubmitting(true); setError(null); setImportResult(null);
    try {
      const parsed = JSON.parse(importPayload) as DataRow;
      const result = await platform.api.request<DataRow>('/api/v1/fleet/import', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, devices: parsed.devices ?? parsed }) });
      setImportResult(result); devices.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '批量导入失败'); }
    finally { setSubmitting(false); }
  }

  return <>
    <PageHeader title="分组与标签" description="多级设备范围、标签与批量导入导出" actions={<><Button variant="secondary" onClick={() => void exportFleet()}><Download />导出</Button><Button variant="secondary" onClick={() => { setImportOpen(true); setImportResult(null); setError(null); }}><Upload />导入</Button><Button onClick={() => { setSelected(null); setError(null); setGroupDraft({ parentGroupId: '', name: '', description: '' }); setTagDraft({ deviceId: '', key: '', value: '' }); setCreateOpen(true); }}><Plus />{tab === 'groups' ? '新建分组' : '新增标签'}</Button></>} />
    {error && !createOpen && !selected && !importOpen ? <Notice tone="danger">{error}</Notice> : null}
    <div className="section-tabs"><button data-active={tab === 'groups'} onClick={() => { setTab('groups'); setSelected(null); }}>设备分组</button><button data-active={tab === 'tags'} onClick={() => { setTab('tags'); setSelected(null); }}>设备标签</button></div>
    <TableToolbar search={search} onSearch={setSearch} placeholder="搜索分组、设备或标签" />
    <div className={tab === 'groups' ? 'resource-workspace' : undefined}>{tab === 'groups' ? <GroupTree groups={groups.data ?? []} value={treeGroupId} onChange={setTreeGroupId} /> : null}<div className="resource-workspace__content"><LoadingTable loading={source.loading || devices.loading} error={source.error ?? devices.error}><DataTable rows={rows} columns={columns} onRowClick={setSelected} empty={tab === 'groups' ? '暂无设备分组' : '暂无设备标签'} /></LoadingTable></div></div>

    <Modal open={createOpen && tab === 'groups'} title="新建设备分组" description="" onClose={() => setCreateOpen(false)} footer={<><Button variant="secondary" onClick={() => setCreateOpen(false)}>取消</Button><Button disabled={submitting || !groupDraft.name.trim()} onClick={() => void createGroup()}>创建分组</Button></>}><SubmitForm onSubmit={createGroup}><SearchableSelect label="上级分组" className="form-field--wide" value={groupDraft.parentGroupId} onChange={(value) => setGroupDraft({ ...groupDraft, parentGroupId: value })} options={[{ value: '', label: '顶级分组' }, ...groupRows.map((group) => ({ value: String(group.id), label: String(group.__path) }))]} /><FormField label="分组名称" wide><input value={groupDraft.name} onChange={(event) => setGroupDraft({ ...groupDraft, name: event.target.value })} /></FormField><FormField label="说明" wide><textarea rows={3} value={groupDraft.description} onChange={(event) => setGroupDraft({ ...groupDraft, description: event.target.value })} /></FormField></SubmitForm>{error ? <Notice tone="danger">{error}</Notice> : null}</Modal>
    <Modal open={createOpen && tab === 'tags'} title="新增或更新标签" description="相同设备与标签键会更新现有值。" onClose={() => setCreateOpen(false)} footer={<><Button variant="secondary" onClick={() => setCreateOpen(false)}>取消</Button><Button disabled={submitting} onClick={() => void saveTag()}><Tags />保存标签</Button></>}><SubmitForm onSubmit={saveTag}><SearchableSelect label="设备" value={tagDraft.deviceId} onChange={(value) => setTagDraft({ ...tagDraft, deviceId: value })} options={(devices.data ?? []).map((device) => ({ value: String(device.id), label: String(device.name), description: String(device.externalId) }))} /><FormField label="标签键"><input value={tagDraft.key} onChange={(event) => setTagDraft({ ...tagDraft, key: event.target.value })} placeholder="room.floor" /></FormField><FormField label="标签值" wide><input value={tagDraft.value} onChange={(event) => setTagDraft({ ...tagDraft, value: event.target.value })} /></FormField></SubmitForm>{error ? <Notice tone="danger">{error}</Notice> : null}</Modal>
    <Modal open={Boolean(selected) && tab === 'groups'} title={String(selected?.name ?? '')} description={`${groupNames.get(String(selected?.id)) ?? ''} · ${formatValue(selected?.memberCount)} 台直属设备`} onClose={() => setSelected(null)} wide footer={<><ConfirmAction title="删除设备分组" description="存在下级分组时不能删除；设备本身不会被删除。" confirmation={`确认删除“${String(selected?.name ?? '')}”？`} confirmLabel="确认删除" pendingLabel="删除中…" disabled={submitting} onConfirm={deleteGroup}><Trash2 />删除分组</ConfirmAction><Button disabled={submitting || !groupDraft.name.trim()} onClick={() => void saveGroup()}>保存变更</Button></>}><div className="detail-stack"><div className="form-grid"><SearchableSelect label="上级分组" value={groupDraft.parentGroupId} onChange={(value) => setGroupDraft({ ...groupDraft, parentGroupId: value })} options={[{ value: '', label: '顶级分组' }, ...eligibleParentGroups(groupRows, String(selected?.id ?? '')).map((group) => ({ value: String(group.id), label: String(group.__path) }))]} /><FormField label="分组名称"><input value={groupDraft.name} onChange={(event) => setGroupDraft({ ...groupDraft, name: event.target.value })} /></FormField><FormField label="说明" wide><input value={groupDraft.description} onChange={(event) => setGroupDraft({ ...groupDraft, description: event.target.value })} /></FormField></div><div><strong className="section-label">直属设备</strong><DeviceScopePicker devices={devices.data ?? []} profiles={profiles.data ?? []} groups={groups.data ?? []} selectedIds={memberIds} mode="multiple" onChange={setMemberIds} /></div></div>{error ? <Notice tone="danger">{error}</Notice> : null}</Modal>
    <Modal open={Boolean(selected) && tab === 'tags'} title={`${formatValue(selected?.key)} = ${formatValue(selected?.value)}`} description={deviceNames.get(String(selected?.deviceId)) ?? String(selected?.deviceId ?? '')} onClose={() => setSelected(null)} footer={<ConfirmAction title="删除设备标签" description="删除后，依赖该标签的筛选范围可能不再匹配这台设备。" confirmation={`确认删除标签“${formatValue(selected?.key)}”？`} confirmLabel="确认删除" pendingLabel="删除中…" disabled={submitting} onConfirm={deleteTag}><Trash2 />删除标签</ConfirmAction>}><dl className="definition-grid"><div><dt>设备</dt><dd>{deviceNames.get(String(selected?.deviceId)) ?? formatValue(selected?.deviceId)}</dd></div><div><dt>标签键</dt><dd>{formatValue(selected?.key)}</dd></div><div><dt>标签值</dt><dd>{formatValue(selected?.value)}</dd></div></dl>{error ? <Notice tone="danger">{error}</Notice> : null}</Modal>
    <Modal open={importOpen} title="批量导入设备" description="上传平台导出的 JSON，最多 1,000 台；单项失败不会回滚其他设备。" onClose={() => setImportOpen(false)} wide footer={<><Button variant="secondary" onClick={() => setImportOpen(false)}>关闭</Button><Button disabled={submitting || !importPayload} onClick={() => void importDevices()}><Upload />开始导入</Button></>}><div className="detail-stack"><FormField label="JSON 文件" wide><input type="file" accept="application/json,.json" onChange={loadImportFile} /></FormField><FormField label="导入内容" wide><textarea rows={10} value={importPayload} onChange={(event) => setImportPayload(event.target.value)} placeholder={'{"devices":[...]}'}/></FormField>{importResult ? <Notice tone={Number(importResult.failed) > 0 ? 'warning' : 'success'}>总计 {formatValue(importResult.total)}，成功 {formatValue(importResult.succeeded)}，失败 {formatValue(importResult.failed)}</Notice> : null}{importResult?.results ? <pre className="json-block">{JSON.stringify(importResult.results, null, 2)}</pre> : null}{error ? <Notice tone="danger">{error}</Notice> : null}</div></Modal>
  </>;
}

function flattenGroupRows(groups: DataRow[]): DataRow[] {
  const children = new Map<string, DataRow[]>();
  for (const group of groups) {
    const parent = String(group.parentGroupId ?? '');
    children.set(parent, [...(children.get(parent) ?? []), group]);
  }
  for (const values of children.values()) values.sort((left, right) => String(left.name).localeCompare(String(right.name), 'zh-CN'));
  const rows: DataRow[] = [];
  const visited = new Set<string>();
  const visit = (group: DataRow, depth: number, parentPath: string) => {
    const id = String(group.id);
    if (visited.has(id)) return;
    visited.add(id);
    const path = parentPath ? `${parentPath} / ${String(group.name)}` : String(group.name);
    rows.push({ ...group, __depth: depth, __path: path });
    for (const child of children.get(id) ?? []) visit(child, depth + 1, path);
  };
  for (const root of children.get('') ?? []) visit(root, 0, '');
  for (const orphan of groups) if (!visited.has(String(orphan.id))) visit(orphan, 0, '');
  return rows;
}

function eligibleParentGroups(groups: DataRow[], selectedId: string): DataRow[] {
  const byParent = new Map<string, string[]>();
  for (const group of groups) {
    const parent = String(group.parentGroupId ?? '');
    byParent.set(parent, [...(byParent.get(parent) ?? []), String(group.id)]);
  }
  const excluded = new Set<string>([selectedId]);
  const pending = [selectedId];
  while (pending.length) {
    const parent = pending.pop()!;
    for (const child of byParent.get(parent) ?? []) if (!excluded.has(child)) { excluded.add(child); pending.push(child); }
  }
  return groups.filter((group) => !excluded.has(String(group.id)));
}
