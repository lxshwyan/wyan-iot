import { useEffect, useMemo, useState } from 'react';
import { Calculator, Plus, RefreshCw, Trash2 } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { ConfirmAction, DataTable, EmptyState, FormField, LoadingTable, Modal, Notice, StatusText, formatDate, formatValue, type TableColumn } from './ProductUI';
import { SearchableSelect } from './SearchableSelect';
import './calculated-points.css';

const operations: Record<string, string> = { Sum: '求和', Average: '平均值', Minimum: '最小值', Maximum: '最大值', Difference: '输入1 − 输入2', Multiply: '相乘', Ratio: '输入1 ÷ 输入2', Linear: '单点换算', CounterDay: '今日累计增量', CounterMonth: '本月累计增量' };
type Input = { deviceId: string; pointId: string };
type Draft = { pointId: string; operation: string; inputs: Input[]; maximumAgeSeconds: number; intervalSeconds: number; factor: number; offset: number; timeZone: string; resetToZero: boolean; enabled: boolean; expectedVersion: number };
function points(profile: DataRow | undefined, target: boolean): DataRow[] { return ((profile?.properties as DataRow[] | undefined) ?? []).filter(p => ['Integer', 'Decimal'].includes(String(p.dataType)) && (target ? p.samplingMode === 'Calculated' : p.samplingMode !== 'Calculated' && p.accessMode !== 'Write')); }

export function CalculatedPointsPanel({ deviceId, profile }: { deviceId: string; profile: DataRow | null | undefined }) {
  const platform = usePlatform(); const tenant = platform.tenantId;
  const [draft, setDraft] = useState<Draft | null>(null); const [busy, setBusy] = useState(false); const [error, setError] = useState('');
  const [page, setPage] = useState(1); const [size, setSize] = useState(10);
  const query = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/calculated-points/?tenantId=${encodeURIComponent(tenant)}&deviceId=${encodeURIComponent(deviceId)}`, { signal }), [platform.api, tenant, deviceId]);
  const references = useApiQuery(async (signal) => {
    const [devices, profiles] = await Promise.all([platform.api.requestAll<DataRow>(`/api/v1/devices/?tenantId=${tenant}`, { signal }), platform.api.requestAll<DataRow>(`/api/v1/products/?tenantId=${tenant}`, { signal })]);
    return { devices, profiles };
  }, [platform.api, tenant], Boolean(draft));
  const profiles = useMemo(() => new Map((references.data?.profiles ?? []).map(p => [String(p.id), p])), [references.data]);
  const devices = references.data?.devices ?? [];
  const targets = points(profile ?? undefined, true);
  const writable = platform.can('devices.write', 'device');
  useEffect(() => { setDraft(null); setError(''); setPage(1); }, [tenant, deviceId]);
  useEffect(() => { const timer = window.setInterval(query.reload, 10_000); return () => window.clearInterval(timer); }, [query.reload]);
  const rows = (query.data ?? []).map(row => ({ ...row, ...(row.definition as DataRow) })).sort((a, b) => String(a.pointId).localeCompare(String(b.pointId)));
  function edit(row?: DataRow) {
    setError('');
    const definition = row?.definition as DataRow | undefined;
    setDraft(definition ? { pointId: String(definition.pointId), operation: String(definition.operation), inputs: (definition.inputs as Input[]).map(i => ({ deviceId: i.deviceId, pointId: i.pointId })), maximumAgeSeconds: Number(definition.maximumAgeSeconds), intervalSeconds: Number(definition.intervalSeconds), factor: Number(definition.factor), offset: Number(definition.offset), timeZone: String(definition.timeZone), resetToZero: definition.resetToZero === true, enabled: definition.enabled === true, expectedVersion: Number(definition.version) }
      : { pointId: String(targets.find(p => !rows.some(r => r.pointId === p.pointId))?.pointId ?? ''), operation: 'Sum', inputs: [{ deviceId, pointId: String(points(profile ?? undefined, false)[0]?.pointId ?? '') }], maximumAgeSeconds: 300, intervalSeconds: 10, factor: 1, offset: 0, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone, resetToZero: false, enabled: true, expectedVersion: 0 });
  }
  async function save() {
    if (!draft) return; setBusy(true); setError('');
    try {
      await platform.api.request('/api/v1/calculated-points/', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ...draft, tenantId: tenant, deviceId }) });
      setDraft(null); query.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '计算配置保存失败'); }
    finally { setBusy(false); }
  }
  async function run(row: DataRow) {
    setBusy(true); setError('');
    try { await platform.api.request(`/api/v1/calculated-points/${String(row.id)}/evaluate?tenantId=${tenant}`, { method: 'POST' }); query.reload(); }
    catch (reason) { setError(reason instanceof Error ? reason.message : '计算未完成'); } finally { setBusy(false); }
  }
  async function remove(row: DataRow) {
    setError('');
    try { await platform.api.request(`/api/v1/calculated-points/${String(row.id)}?tenantId=${tenant}&expectedVersion=${String(row.version)}`, { method: 'DELETE' }); query.reload(); }
    catch (reason) { setError(reason instanceof Error ? reason.message : '删除失败'); }
  }
  function setOperation(operation: string) {
    if (!draft) return;
    const count = operation === 'Difference' || operation === 'Ratio' ? 2 : operation === 'Linear' || operation.startsWith('Counter') ? 1 : draft.inputs.length;
    setDraft({ ...draft, operation, inputs: Array.from({ length: count }, (_, i) => draft.inputs[i] ?? { deviceId, pointId: '' }) });
  }
  const columns: readonly TableColumn[] = [
    { key: 'pointId', label: '输出点位', render: r => String(targets.find(p => p.pointId === r.pointId)?.name ?? r.pointId) },
    { key: 'operation', label: '计算方式', render: r => operations[String(r.operation)] ?? String(r.operation) },
    { key: 'value', label: '最近结果', render: r => formatValue((r.outcome as DataRow | undefined)?.value) },
    { key: 'state', label: '状态', render: r => <StatusText status={!r.enabled ? 'Disabled' : (r.outcome as DataRow | undefined)?.state} label={!r.enabled ? '已暂停' : ({ Succeeded: '已计算', Waiting: '等待有效输入', Failed: '失败', Running: '计算中' }[String((r.outcome as DataRow | undefined)?.state)] ?? '等待计算')} /> },
    { key: 'observedAt', label: '结果时间', render: r => formatDate((r.outcome as DataRow | undefined)?.observedAt) },
    { key: 'message', label: '诊断', render: r => formatValue((r.outcome as DataRow | undefined)?.message) },
    ...(writable ? [{ key: 'actions', label: '操作', render: (r: DataRow) => <div className="table-actions"><Button size="small" variant="secondary" onClick={() => edit(r)}>编辑</Button><Button size="small" variant="secondary" disabled={busy || !r.enabled} onClick={() => void run(r)}>立即计算</Button><ConfirmAction size="small" title="删除计算配置" description="停止此点位的后续计算，已有历史数据保留。" onConfirm={() => remove(r)}>删除</ConfirmAction></div> }] : []),
  ];
  return <section className="calculated-points-panel">
    <div className="section-heading-row"><h3 className="panel-title">计算点</h3><div className="table-actions"><Button variant="secondary" onClick={query.reload}><RefreshCw />刷新</Button><Button disabled={!writable || !targets.some(p => !rows.some(r => r.pointId === p.pointId))} onClick={() => edit()}><Plus />新增计算</Button></div></div>
    {error && !draft ? <Notice tone="danger">{error}</Notice> : null}
    {!targets.length ? <EmptyState label="物模型中没有计算点" /> : <LoadingTable loading={query.loading} error={query.error} onRetry={query.reload}><DataTable rows={rows.slice((page - 1) * size, page * size)} columns={columns} empty="尚未配置计算" pagination={{ page, pageSize: size, total: rows.length, onChange: (p, s) => { setPage(p); setSize(s); } }} /></LoadingTable>}
    <Modal open={Boolean(draft)} title={draft?.expectedVersion ? '编辑计算点' : '新增计算点'} onClose={() => setDraft(null)} wide footer={<><Button variant="secondary" disabled={busy} onClick={() => setDraft(null)}>取消</Button><Button disabled={busy || !draft?.pointId || draft.inputs.some(i => !i.pointId || !i.deviceId)} onClick={() => void save()}><Calculator />{busy ? '保存中' : '保存计算'}</Button></>}>
      {error ? <Notice tone="danger">{error}</Notice> : null}
      <LoadingTable loading={references.loading} error={references.error} onRetry={references.reload}>{draft ? <div className="calculation-form">
        <div className="capability-field-grid"><FormField label="输出点位"><select disabled={draft.expectedVersion > 0} value={draft.pointId} onChange={e => setDraft({ ...draft, pointId: e.target.value })}><option value="">选择计算点</option>{targets.filter(p => draft.expectedVersion || !rows.some(r => r.pointId === p.pointId)).map(p => <option key={String(p.pointId)} value={String(p.pointId)}>{String(p.name)}{p.unit ? `（${String(p.unit)}）` : ''}</option>)}</select></FormField>
        <FormField label="计算方式"><select value={draft.operation} onChange={e => setOperation(e.target.value)}>{Object.entries(operations).map(([value, label]) => <option key={value} value={value}>{label}</option>)}</select></FormField></div>
        <div className="calculation-inputs">{draft.inputs.map((input, index) => {
          const source = devices.find(d => d.id === input.deviceId); const sourceProfile = input.deviceId === deviceId ? profile ?? undefined : profiles.get(String(source?.productProfileId));
          const available = points(sourceProfile, false);
          const update = (next: Input) => setDraft({ ...draft, inputs: draft.inputs.map((i, n) => n === index ? next : i) });
          return <div className="calculation-input" key={index}><span>输入{index + 1}</span><SearchableSelect label="设备" value={input.deviceId} onChange={next => update({ deviceId: next, pointId: '' })} options={devices.filter(d => d.lifecycleStatus === 'Active').map(d => ({ value: String(d.id), label: String(d.name) }))} /><SearchableSelect label="数值点位" value={input.pointId} onChange={next => update({ ...input, pointId: next })} options={available.map(p => ({ value: String(p.pointId), label: String(p.name), description: String(p.unit ?? p.pointId) }))} />{draft.inputs.length > 1 && !['Difference', 'Ratio'].includes(draft.operation) ? <Button variant="secondary" size="small" aria-label={`移除输入${index + 1}`} onClick={() => setDraft({ ...draft, inputs: draft.inputs.filter((_, n) => n !== index) })}><Trash2 /></Button> : null}</div>;
        })}</div>
        {!['Difference', 'Ratio', 'Linear', 'CounterDay', 'CounterMonth'].includes(draft.operation) ? <Button variant="secondary" disabled={draft.inputs.length >= 8} onClick={() => setDraft({ ...draft, inputs: [...draft.inputs, { deviceId, pointId: '' }] })}><Plus />添加输入</Button> : null}
        <div className="capability-field-grid"><FormField label="结果倍数"><input type="number" step="any" value={draft.factor} onChange={e => setDraft({ ...draft, factor: Number(e.target.value) })} /></FormField><FormField label="结果偏移"><input type="number" step="any" value={draft.offset} onChange={e => setDraft({ ...draft, offset: Number(e.target.value) })} /></FormField><FormField label="计算周期（秒）"><input type="number" min={1} max={3600} value={draft.intervalSeconds} onChange={e => setDraft({ ...draft, intervalSeconds: Number(e.target.value) })} /></FormField><FormField label="输入有效期（秒）"><input type="number" min={1} max={86400} value={draft.maximumAgeSeconds} onChange={e => setDraft({ ...draft, maximumAgeSeconds: Number(e.target.value) })} /></FormField>
        {draft.operation.startsWith('Counter') ? <><FormField label="统计时区"><select value={draft.timeZone} onChange={e => setDraft({ ...draft, timeZone: e.target.value })}>{[...new Set([draft.timeZone, Intl.DateTimeFormat().resolvedOptions().timeZone, 'Asia/Shanghai', 'UTC'])].map(z => <option key={z}>{z}</option>)}</select></FormField><FormField label="计数器归零"><select value={String(draft.resetToZero)} onChange={e => setDraft({ ...draft, resetToZero: e.target.value === 'true' })}><option value="false">检测到归零时停止统计</option><option value="true">按归零后的计数补偿</option></select></FormField></> : null}
        <label className="schema-checkbox"><input type="checkbox" checked={draft.enabled} onChange={e => setDraft({ ...draft, enabled: e.target.checked })} /><span>启用计算</span></label></div>
        {draft.operation.startsWith('Counter') ? <Notice>累计增量从统计期内首个有效采样开始；不足两个采样时等待数据。</Notice> : null}
      </div> : null}</LoadingTable>
    </Modal>
  </section>;
}
