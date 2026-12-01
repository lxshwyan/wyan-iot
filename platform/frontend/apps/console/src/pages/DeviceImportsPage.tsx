import { useEffect, useRef, useState } from 'react';
import { ArrowLeft, Download, FileCheck2, Plus, RefreshCw, Upload } from 'lucide-react';
import { Button, Card } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { ConfirmAction, DataTable, FormField, LoadingTable, Modal, Notice, PageHeader, formatDate } from '../components/ProductUI';
import { SearchableSelect } from '../components/SearchableSelect';
import { SchemaForm, createSchemaDefaults } from '../components/SchemaForm';
import { downloadData, downloadJson } from '../components/export-data';
import { WorkflowStatus } from '../components/WorkflowUI';
import { type DocumentPage } from '../app/document-data';
import { parseDeviceFile, type ImportInput } from './device-import-file';

interface Summary { total: number; ready: number; created: number; active: number; invalid: number; failed: number; needsAttention: number; }
interface ImportItem extends DataRow { rowNumber: number; input: ImportInput; status: string; deviceId: string; errorCode?: string; message?: string; credentialAvailable: boolean; hasReported?: boolean | null; }
interface Batch extends DataRow { id: string; fileName: string; state: string; revision: number; rows: ImportItem[]; summary: Summary; }
interface BatchList extends DataRow { id: string; name: string; state: string; revision: number; updatedAt: string; summary: Summary; }

export function DeviceImportsPage() {
  const platform = usePlatform(); const tenantId = platform.tenantId; const fileRef = useRef<HTMLInputElement>(null);
  const [creating, setCreating] = useState(false); const [product, setProduct] = useState(''); const [prepare, setPrepare] = useState(true);
  const [file, setFile] = useState<File | null>(null); const [selectedId, setSelectedId] = useState(''); const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null); const [page, setPage] = useState(1); const [size, setSize] = useState(10);
  const [correcting, setCorrecting] = useState<ImportItem | null>(null);
  const [waitingOnly, setWaitingOnly] = useState(false);
  const canReadReports = platform.can('telemetry.read', 'device');
  const profiles = useApiQuery<DataRow[]>((signal) => platform.api.requestAll(`/api/v1/products/?tenantId=${tenantId}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const batches = useApiQuery<DocumentPage<BatchList>>((signal) => platform.api.request(`/api/v1/fleet/imports/?tenantId=${tenantId}&page=${page}&pageSize=${size}`, { signal }), [platform.api, tenantId, page, size], Boolean(tenantId) && !creating && !selectedId);
  const selected = useApiQuery<Batch>((signal) => platform.api.request(`/api/v1/fleet/imports/${selectedId}?tenantId=${tenantId}&includeReporting=${canReadReports}`, { signal }), [platform.api, tenantId, selectedId, canReadReports], Boolean(selectedId));
  const profile = profiles.data?.find(row => row.id === product); const batch = selected.data;
  const waitingRows = batch?.rows.filter(row => row.hasReported === false) ?? [];
  const correctedProfile = profiles.data?.find(row => row.id === correcting?.input.productProfileId);
  useEffect(() => { if (!batch || !['Pending', 'Running'].includes(batch.state)) return; const timer = window.setInterval(selected.reload, 2000); return () => window.clearInterval(timer); }, [batch?.state, selected.reload]);
  function template() { if (!profile) return; downloadData('设备导入模板', [], [{ key: 'name', label: '设备名称' }, { key: 'externalId', label: '设备编号' }, { key: 'parentExternalId', label: '父设备编号' }, { key: 'kind', label: '设备类型' }, { key: 'transportConfig', label: '传输配置' }, { key: 'deviceConfig', label: '设备配置' }]); }
  async function preview() {
    if (!file || !profile) return; setBusy(true); setError(null);
    try {
      if (file.size > 4_000_000) throw new Error('文件不能超过4MB，请拆分后导入。');
      const rows = parseDeviceFile(await file.text(), file.name, { connectionMode: profile.driverId === 'mqtt.normalized' ? 'PlatformAuthenticated' : 'DriverManaged', transportConfig: createSchemaDefaults(profile.transportConfigSchema), deviceConfig: createSchemaDefaults(profile.deviceConfigSchema) });
      const result = await platform.api.request<Batch>('/api/v1/fleet/imports/preview', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, requestId: crypto.randomUUID(), fileName: file.name, productProfileId: product, prepareAccess: prepare, rows }) });
      setSelectedId(result.id); setCreating(false); setFile(null);
    } catch (e) { setError(e instanceof Error ? e.message : '文件预检失败'); } finally { setBusy(false); }
  }
  async function confirm() { if (!batch) return; setBusy(true); setError(null); try { await platform.api.request(`/api/v1/fleet/imports/${batch.id}/confirm?tenantId=${tenantId}&expectedRevision=${batch.revision}`, { method: 'POST' }); selected.reload(); } catch (e) { setError(e instanceof Error ? e.message : '提交失败'); throw e; } finally { setBusy(false); } }
  async function credentials() { if (!batch) return; setBusy(true); setError(null); try { const result = await platform.api.request(`/api/v1/fleet/imports/${batch.id}/credentials?tenantId=${tenantId}`, { method: 'POST' }); downloadJson('设备接入凭据-请妥善保管', result); selected.reload(); } catch (e) { setError(e instanceof Error ? e.message : '下载失败'); } finally { setBusy(false); } }
  function exportRows(errorsOnly: boolean) { if (!batch) return; downloadData(errorsOnly ? '设备导入错误' : '设备导入结果', batch.rows.filter(row => !errorsOnly || ['Invalid', 'Failed', 'NeedsAttention'].includes(row.status)).map(row => ({ rowNumber: row.rowNumber, ...row.input, status: row.status, message: row.message })), [{ key: 'rowNumber', label: '数据行' }, { key: 'name', label: '设备名称' }, { key: 'externalId', label: '设备编号' }, { key: 'parentExternalId', label: '父设备编号' }, { key: 'kind', label: '设备类型' }, { key: 'transportConfig', label: '传输配置' }, { key: 'deviceConfig', label: '设备配置' }, { key: 'status', label: '结果' }, { key: 'message', label: '原因' }]); }
  async function saveCorrection() { if (!batch || !correcting) return; setBusy(true); setError(null); try { await platform.api.request(`/api/v1/fleet/imports/${batch.id}/rows/${correcting.rowNumber}?tenantId=${tenantId}`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ expectedRevision: batch.revision, input: correcting.input }) }); setCorrecting(null); selected.reload(); } catch (e) { setError(e instanceof Error ? e.message : '修正失败'); } finally { setBusy(false); } }
  function back() { setWaitingOnly(false); setCreating(false); setSelectedId(''); setError(null); batches.reload(); }
  return <>
    <PageHeader title={creating ? '批量注册设备' : selectedId ? batch?.fileName ?? '导入批次' : '设备导入'} description="" actions={creating || selectedId ? <Button variant="secondary" onClick={back}><ArrowLeft />返回批次</Button> : <><Button variant="secondary" onClick={batches.reload}><RefreshCw />刷新</Button><Button onClick={() => { setCreating(true); setError(null); }}><Plus />批量注册</Button></>} />
    {error && !correcting ? <Notice tone="danger">{error}</Notice> : null}
    {creating ? <LoadingTable loading={profiles.loading} error={profiles.error} onRetry={profiles.reload}><Card title="设备文件" icon={<Upload />} accent="blue"><div className="detail-stack"><div className="form-grid"><FormField label="产品版本"><SearchableSelect label="选择产品版本" value={product} onChange={setProduct} options={(profiles.data ?? []).filter(row => row.status === 'Published').map(row => ({ value: String(row.id), label: `${row.name} · V${row.version}` }))} placeholder="选择已发布产品" /></FormField><FormField label="CSV / JSON文件"><input ref={fileRef} type="file" accept=".csv,.json" onChange={event => setFile(event.target.files?.[0] ?? null)} /></FormField></div><label className="checkbox-field"><input type="checkbox" checked={prepare} onChange={event => setPrepare(event.target.checked)} />签发接入凭据，检查并激活就绪设备</label><div className="inline-actions"><Button variant="secondary" disabled={!profile} onClick={template}><Download />下载CSV模板</Button><Button variant="secondary" disabled={!profile} onClick={() => downloadJson('设备导入模板', { rows: [{ name: '', externalId: '', kind: 'Device', transportConfig: createSchemaDefaults(profile?.transportConfigSchema), deviceConfig: createSchemaDefaults(profile?.deviceConfigSchema) }] })}><Download />下载JSON模板</Button><Button disabled={busy || !file || !profile} onClick={() => void preview()}><FileCheck2 />{busy ? '预检中…' : '预检文件'}</Button></div></div></Card></LoadingTable>
      : selectedId ? <LoadingTable loading={selected.loading && !batch} error={selected.error} onRetry={selected.reload}>{batch ? <>
        <div className="table-toolbar">
          <div className="inline-actions"><WorkflowStatus value={batch.state} /><span>{batch.summary.total} 行</span><span>待导入 {batch.summary.ready}</span><span>已建档 {batch.summary.created + batch.summary.active}</span><span>需处理 {batch.summary.invalid + batch.summary.failed + batch.summary.needsAttention}</span></div>
          <div className="inline-actions">
            {canReadReports ? <label className="checkbox-field">
              <input type="checkbox" checked={waitingOnly} onChange={event => setWaitingOnly(event.target.checked)} />仅看待首次上报（{waitingRows.length}）</label> : null}
            <Button variant="secondary" onClick={selected.reload}><RefreshCw />刷新状态</Button>
            <Button variant="secondary" onClick={() => exportRows(true)}>导出错误</Button>
            <Button variant="secondary" onClick={() => exportRows(false)}>导出结果</Button>{batch.rows.some(row => row.credentialAvailable) ? <Button variant="secondary" disabled={busy || ['Pending', 'Running'].includes(batch.state)} onClick={() => void credentials()}><Download />下载接入凭据</Button> : null}{!['Pending', 'Running', 'Completed', 'Invalid'].includes(batch.state) ? <ConfirmAction title="确认设备导入" description="仅处理通过预检和待重试的行；已建档设备不会重复创建。" confirmLabel="确认导入" onConfirm={confirm}><Button disabled={busy || batch.summary.ready + batch.summary.failed + batch.summary.needsAttention === 0}>{batch.state === 'Prepared' ? '确认导入' : '重试失败行'}</Button></ConfirmAction> : null}</div>
        </div>
        <DataTable rows={waitingOnly ? waitingRows : batch.rows} rowKey="rowNumber" columns={[
          { key: 'rowNumber', label: '行' },
          { key: 'name', label: '设备', render: row => <div className="cell-stack"><strong>{row.input.name || '未填写名称'}</strong><span>{row.input.externalId}</span></div> },
          { key: 'status', label: '结果', render: row => <WorkflowStatus value={row.status} /> },
          { key: 'hasReported', label: '首次上报', render: row => row.hasReported === true ? '已收到数据' : row.hasReported === false ? '待首次上报' : ['Created', 'Active', 'NeedsAttention'].includes(row.status) ? '不可查看' : '—' },
          { key: 'message', label: '原因', render: row => row.status === 'Active' && row.hasReported ? '已激活' : row.message ?? '预检通过' },
          { key: 'action', label: '操作', render: row => <div className="inline-actions">{['Created', 'Active', 'NeedsAttention'].includes(row.status) ? <><a href={`#/devices?deviceId=${row.deviceId}`}>设备详情</a>{typeof row.hasReported === 'boolean' ? <a href={`#/devices?deviceId=${row.deviceId}&tab=pipeline`}>数据链路</a> : null}</> : ['Invalid', 'Failed'].includes(row.status) ? <Button variant="secondary" size="small" onClick={() => { setCorrecting(structuredClone(row)); setError(null); }}>修正</Button> : null}</div> }
        ]} empty={waitingOnly ? '没有等待首次上报的设备' : '没有设备行'} />
      </> : null}</LoadingTable>
        : <LoadingTable loading={batches.loading && !batches.data} error={batches.error} onRetry={batches.reload}><DataTable rows={batches.data?.items ?? []} pagination={{ page, pageSize: size, total: batches.data?.total ?? 0, onChange: (next, nextSize) => { setPage(next); setSize(nextSize); } }} columns={[{ key: 'name', label: '文件' }, { key: 'state', label: '状态', render: row => <WorkflowStatus value={row.state} /> }, { key: 'summary', label: '设备', render: row => `${row.summary.total} 行 · 已建档 ${row.summary.created + row.summary.active} · 需处理 ${row.summary.invalid + row.summary.failed + row.summary.needsAttention}` }, { key: 'updatedAt', label: '更新时间', render: row => formatDate(row.updatedAt) }]} onRowClick={row => setSelectedId(row.id)} rowActionLabel="查看结果" empty="暂无设备导入批次" /></LoadingTable>}
    <Modal open={Boolean(correcting)} title={`修正第${correcting?.rowNumber ?? ''}行`} onClose={() => setCorrecting(null)} wide footer={<><Button variant="secondary" onClick={() => setCorrecting(null)}>取消</Button><Button disabled={busy} onClick={() => void saveCorrection()}>重新预检此行</Button></>}>{correcting ? <div className="detail-stack">{error ? <Notice tone="danger">{error}</Notice> : null}<div className="form-grid"><FormField label="设备名称"><input value={correcting.input.name} onChange={event => setCorrecting({ ...correcting, input: { ...correcting.input, name: event.target.value } })} /></FormField><FormField label="设备编号"><input value={correcting.input.externalId} onChange={event => setCorrecting({ ...correcting, input: { ...correcting.input, externalId: event.target.value } })} /></FormField><FormField label="父设备编号"><input value={correcting.input.parentExternalId ?? ''} onChange={event => setCorrecting({ ...correcting, input: { ...correcting.input, parentExternalId: event.target.value || null } })} /></FormField></div><SchemaForm schemaText={correctedProfile?.transportConfigSchema} emptyText="无需传输配置" value={correcting.input.transportConfig} onChange={value => setCorrecting({ ...correcting, input: { ...correcting.input, transportConfig: value } })} /><SchemaForm schemaText={correctedProfile?.deviceConfigSchema} emptyText="无需设备配置" value={correcting.input.deviceConfig} onChange={value => setCorrecting({ ...correcting, input: { ...correcting.input, deviceConfig: value } })} /></div> : null}</Modal>
  </>;
}
