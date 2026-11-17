import { useEffect, useState } from 'react';
import { AlarmClock, ArrowDown, ArrowLeft, ArrowUp, BellRing, CalendarClock, Clock3, Play, Plus, RefreshCw, TerminalSquare, Trash2, Workflow } from 'lucide-react';
import { Button, Card } from '@iot-platform/ui';
import { useEditorGuard } from '../app/useEditorGuard';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { ConfirmAction, DataTable, EmptyState, FormField, LoadingTable, Modal, Notice, PageHeader, TableToolbar, formatDate } from '../components/ProductUI';
import { SearchableSelect } from '../components/SearchableSelect';
import { isHighRiskFunction, numericProfilePoints, profileFunctions, profilePoints } from '../components/ProfileCapabilities';
import { SchemaForm, createSchemaDefaults } from '../components/SchemaForm';
import { WorkflowStatus } from '../components/WorkflowUI';
import { allDocumentReferences, type DocumentPage, type DocumentRow } from '../app/document-data';
import { defaultSchedule, newScene, newSceneAction, validateSceneDraft, type SceneAction, type SceneCondition, type SceneDraft, type SceneExecution, type SceneSchedule, type SceneState } from './scene-form';

interface Preview { executesActions: boolean; conditions: Array<{ matched: boolean | null; detail: string; observedAt: string | null }>; nextTimes: string[]; }
const triggerNames: Record<string, string> = { Manual: '手动执行', Schedule: '定时执行', Condition: '条件触发' };
const scheduleNames: Record<string, string> = { Once: '指定时间', Daily: '每天', Weekly: '每周', Interval: '固定间隔' };
const conditionNames: Record<string, string> = { Property: '属性条件', Offline: '设备离线', NoData: '长时间无数据', Geofence: '进入或离开围栏' };
const actionNames: Record<string, string> = { Command: '设备控制', Notification: '发送通知', Alarm: '创建告警' };
const comparisons = [['GreaterThan', '大于'], ['GreaterThanOrEqual', '大于等于'], ['LessThan', '小于'], ['LessThanOrEqual', '小于等于'], ['Equal', '等于'], ['NotEqual', '不等于']];

export function ScenesPage() {
  const platform = usePlatform(); const tenantId = platform.tenantId;
  const [tab, setTab] = useState<'scenes' | 'executions'>(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').has('executionId') ? 'executions' : 'scenes'); const [page, setPage] = useState(1); const [size, setSize] = useState(10);
  const [search, setSearch] = useState(''); const [state, setState] = useState(''); const [scope, setScope] = useState<{ id: string; name: string } | null>(null);
  const [draft, setDraft] = useState<SceneDraft | null>(null); const [preview, setPreview] = useState<Preview | null>(null);
  useEditorGuard(draft);
  const [busy, setBusy] = useState(false); const [error, setError] = useState<string | null>(null); const [selectedId, setSelectedId] = useState(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('executionId') ?? '');
  const params = new URLSearchParams({ tenantId, page: String(page), pageSize: String(size), search, state, ...(scope ? { sceneId: scope.id } : {}) });
  const scenes = useApiQuery<DocumentPage<DocumentRow<SceneState>>>((signal) => platform.api.request(`/api/v1/scenes/?${params}`, { signal }), [platform.api, tenantId, page, size, search, state], Boolean(tenantId) && !draft && tab === 'scenes');
  const executions = useApiQuery<DocumentPage<DocumentRow<SceneExecution>>>((signal) => platform.api.request(`/api/v1/scenes/executions?${params}`, { signal }), [platform.api, tenantId, page, size, search, state, scope?.id], Boolean(tenantId) && !draft && tab === 'executions');
  const selected = useApiQuery<DocumentRow<SceneExecution>>((signal) => platform.api.request(`/api/v1/scenes/executions/${selectedId}?tenantId=${tenantId}`, { signal }), [platform.api, tenantId, selectedId], Boolean(selectedId));
  const references = useApiQuery(async (signal) => {
    const [devices, profiles, channels, fences] = await Promise.all([
      platform.api.requestAll<DataRow>(`/api/v1/devices/?tenantId=${tenantId}`, { signal }), platform.api.requestAll<DataRow>(`/api/v1/products/?tenantId=${tenantId}`, { signal }),
      platform.can('integrations.manage', 'notification-channel') ? allDocumentReferences<DataRow>(platform.api, `/api/v1/notifications/channels?tenantId=${tenantId}`, signal) : Promise.resolve([]),
      allDocumentReferences<DataRow>(platform.api, `/api/v1/map/geofences?tenantId=${tenantId}`, signal),
    ]); return { devices, profiles, channels, fences };
  }, [platform.api, tenantId], Boolean(draft));
  useEffect(() => { const timer = window.setInterval(() => { if (!draft) (tab === 'scenes' ? scenes : executions).reload(); if (selectedId) selected.reload(); }, 3000); return () => window.clearInterval(timer); }, [draft, tab, scenes.reload, executions.reload, selectedId, selected.reload]);
  const devices = references.data?.devices ?? []; const profiles = references.data?.profiles ?? [];
  function switchTab(next: typeof tab) { setTab(next); setSearch(''); setState(''); setPage(1); setError(null); }
  function edit(row: DocumentRow<SceneState>) { setDraft({ id: row.id, revision: row.revision, enabled: row.data.enabled, definition: structuredClone(row.data.definition) }); setPreview(null); setError(null); }
  function changeDefinition(patch: Partial<SceneDraft['definition']>) { if (draft) { setDraft({ ...draft, definition: { ...draft.definition, ...patch } }); setPreview(null); } }
  function changeAction(id: string, patch: Partial<SceneAction>) { if (draft) changeDefinition({ actions: draft.definition.actions.map((action) => action.actionId === id ? { ...action, ...patch } : action) }); }
  function changeCondition(index: number, patch: Partial<SceneCondition>) { if (draft) changeDefinition({ conditions: draft.definition.conditions.map((condition, current) => current === index ? { ...condition, ...patch } : condition) }); }
  async function submit(asPreview = false) {
    if (!draft) return; const issue = validateSceneDraft(draft, devices, profiles); if (issue) { setError(issue); return; }
    setBusy(true); setError(null);
    try {
      const path = asPreview ? '/api/v1/scenes/preview' : `/api/v1/scenes/${draft.id}`;
      const response = await platform.api.request<DocumentRow<SceneState> | Preview>(path, { method: !asPreview && draft.id ? 'PUT' : 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, definition: draft.definition, enabled: draft.enabled, expectedRevision: draft.revision }) });
      if (asPreview) setPreview(response as Preview); else { setDraft(null); scenes.reload(); }
    } catch (e) { setError(e instanceof Error ? e.message : '场景保存失败'); } finally { setBusy(false); }
  }
  async function toggle(row: DocumentRow<SceneState>) {
    setBusy(true); setError(null);
    try { await platform.api.request(`/api/v1/scenes/${row.id}`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, definition: row.data.definition, enabled: !row.data.enabled, expectedRevision: row.revision }) }); scenes.reload(); }
    catch (e) { setError(e instanceof Error ? e.message : '场景状态修改失败'); } finally { setBusy(false); }
  }
  async function run(row: DocumentRow<SceneState>) {
    setBusy(true); setError(null);
    try { const result = await platform.api.request<DocumentRow<SceneExecution>>(`/api/v1/scenes/${row.id}/run`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, requestId: crypto.randomUUID() }) }); setSelectedId(result.id); }
    catch (e) { setError(e instanceof Error ? e.message : '场景执行失败'); } finally { setBusy(false); }
  }
  function moveAction(index: number, direction: number) { if (!draft) return; const values = [...draft.definition.actions]; const target = index + direction; if (target < 0 || target >= values.length) return; [values[index], values[target]] = [values[target]!, values[index]!]; changeDefinition({ actions: values }); }
  const deviceOptions = devices.map((device) => ({ value: String(device.id), label: String(device.name), description: String(device.externalId) }));
  if (draft) {
    const def = draft.definition;
    const schedule = def.schedule ?? defaultSchedule();
    function changeSchedule(patch: Partial<SceneSchedule>) { changeDefinition({ schedule: { ...schedule, ...patch } }); }
    return <>
      <PageHeader title={draft.id ? '编辑自动化场景' : '新建自动化场景'} description="" actions={<><Button variant="secondary" disabled={busy} onClick={() => { setDraft(null); setError(null); }}><ArrowLeft />返回</Button><Button variant="secondary" disabled={busy || !references.data} onClick={() => void submit(true)}><Play />试算</Button><Button disabled={busy || !references.data} onClick={() => void submit()}>{busy ? '处理中…' : '保存场景'}</Button></>} />
      {error ? <Notice tone="danger">{error}</Notice> : null}
      <LoadingTable loading={references.loading && !references.data} error={references.error} onRetry={references.reload}>
        <div className="workflow-editor"><div className="detail-stack">
          <Card title="触发方式" icon={<AlarmClock />} accent="violet"><div className="detail-stack"><div className="form-grid">
            <FormField label="场景名称"><input maxLength={200} value={def.name} onChange={(e) => changeDefinition({ name: e.target.value })} /></FormField>
            <FormField label="执行方式"><select value={def.trigger} onChange={(e) => changeDefinition({ trigger: e.target.value, schedule: e.target.value === 'Schedule' ? defaultSchedule() : null, durationSeconds: 0 })}>{Object.entries(triggerNames).map(([value, name]) => <option key={value} value={value}>{name}</option>)}</select></FormField>
          </div>{def.trigger === 'Schedule' ? <div className="detail-stack"><div className="form-grid">
            <FormField label="执行周期"><select value={schedule.kind} onChange={(e) => changeSchedule({ kind: e.target.value })}>{Object.entries(scheduleNames).map(([value, name]) => <option key={value} value={value}>{name}</option>)}</select></FormField>
            {schedule.kind === 'Once' ? <FormField label="执行时间（本机时区）"><input type="datetime-local" value={schedule.at ? localInput(schedule.at) : ''} onChange={(e) => changeSchedule({ at: e.target.value ? new Date(e.target.value).toISOString() : null })} /></FormField> : schedule.kind === 'Interval' ? <FormField label="执行间隔（秒）"><input type="number" min={30} max={604800} value={schedule.intervalSeconds} onChange={(e) => changeSchedule({ intervalSeconds: Number(e.target.value) })} /></FormField> : <FormField label="每天执行时间"><input type="time" value={schedule.localTime} onChange={(e) => changeSchedule({ localTime: e.target.value })} /></FormField>}
            {['Daily', 'Weekly'].includes(schedule.kind) ? <SearchableSelect label="计划时区" value={schedule.timeZone} onChange={(timeZone) => changeSchedule({ timeZone })} options={['UTC', ...Intl.supportedValuesOf('timeZone')].map((value) => ({ value, label: value === 'Asia/Shanghai' ? '北京时间 · Asia/Shanghai' : value }))} /> : null}
            <FormField label="错过计划时"><select value={schedule.misfirePolicy} onChange={(e) => changeSchedule({ misfirePolicy: e.target.value })}><option value="RunOnce">恢复后补执行一次</option><option value="Skip">跳过错过的计划</option></select></FormField>
          </div>{schedule.kind === 'Weekly' ? <div className="workflow-checks">{[[1, '周一'], [2, '周二'], [3, '周三'], [4, '周四'], [5, '周五'], [6, '周六'], [0, '周日']].map(([day, label]) => <label className="inline-check" key={day}><input type="checkbox" checked={schedule.daysOfWeek.includes(Number(day))} onChange={(e) => changeSchedule({ daysOfWeek: e.target.checked ? [...schedule.daysOfWeek, Number(day)] : schedule.daysOfWeek.filter((value) => value !== day) })} />{label}</label>)}</div> : null}</div> : null}
          <label className="inline-check"><input type="checkbox" checked={draft.enabled} onChange={(e) => setDraft({ ...draft, enabled: e.target.checked })} />保存后启用</label>
          </div></Card>
          <Card title={def.trigger === 'Condition' ? '触发条件' : '执行条件'} icon={<Workflow />} accent="teal" actions={<select aria-label="条件组合" value={def.matchMode} onChange={(e) => changeDefinition({ matchMode: e.target.value })}><option value="All">全部条件满足</option><option value="Any">任一条件满足</option></select>}>
            {def.conditions.map((condition, index) => {
              const device = devices.find((item) => item.id === condition.deviceId); const profile = profiles.find((item) => item.id === device?.productProfileId);
              const points = condition.kind === 'Property' ? numericProfilePoints(profile) : profilePoints(profile);
              const point = points.find((item) => item.pointId === condition.pointId);
              return <div className="workflow-node" key={index}><div className="workflow-node__header"><strong>条件 {index + 1}</strong><Button variant="ghost" size="icon" aria-label={`删除条件${index + 1}`} onClick={() => changeDefinition({ conditions: def.conditions.filter((_, current) => current !== index) })}><Trash2 /></Button></div><div className="workflow-condition-grid">
                <SearchableSelect label={`条件${index + 1}设备`} value={condition.deviceId} onChange={(deviceId) => changeCondition(index, { deviceId, pointId: null })} options={deviceOptions} />
                <FormField label="判定方式"><select value={condition.kind} onChange={(e) => changeCondition(index, { kind: e.target.value, pointId: null, operator: e.target.value === 'Geofence' ? 'Outside' : 'GreaterThan' })}>{Object.entries(conditionNames).map(([value, name]) => <option key={value} value={value}>{name}</option>)}</select></FormField>
                {!['Offline', 'Geofence'].includes(condition.kind) ? <SearchableSelect label={`条件${index + 1}点位`} value={condition.pointId ?? ''} onChange={(pointId) => changeCondition(index, { pointId: pointId || null })} options={[...(condition.kind === 'NoData' ? [{ value: '', label: '全部属性' }] : []), ...points.map((item) => ({ value: item.pointId, label: item.name, description: item.unit ?? item.pointId }))]} /> : null}
                {condition.kind === 'Geofence' ? <><SearchableSelect label="电子围栏" value={condition.geofenceId ?? ''} onChange={(value) => changeCondition(index, { geofenceId: value })} options={(references.data?.fences ?? []).map(fence => ({ value: String(fence.id), label: String(fence.name) }))} /><FormField label="范围条件"><select value={condition.operator} onChange={(e) => changeCondition(index, { operator: e.target.value })}><option value="Outside">位于围栏外</option><option value="Inside">位于围栏内</option></select></FormField></> : null}{condition.kind === 'Property' ? <><FormField label="比较方式"><select value={condition.operator} onChange={(e) => changeCondition(index, { operator: e.target.value })}>{comparisons.map(([value, name]) => <option key={value} value={value}>{name}</option>)}</select></FormField><FormField label={`阈值${point?.unit ? '（' + point.unit + '）' : ''}`}><input type="number" step="any" value={condition.threshold} onChange={(e) => changeCondition(index, { threshold: Number(e.target.value) })} /></FormField></> : null}
                <FormField label={['Property', 'Geofence'].includes(condition.kind) ? '数据有效期（秒）' : '连续无上报时长（秒）'}><input type="number" min={30} max={604800} value={condition.maximumAgeSeconds} onChange={(e) => changeCondition(index, { maximumAgeSeconds: Number(e.target.value) })} /></FormField>
              </div></div>;
            })}
            {!def.conditions.length ? <EmptyState label={def.trigger === 'Condition' ? '请添加触发条件' : '不限制设备条件'} /> : null}
            <div className="workflow-action-buttons"><Button variant="secondary" disabled={def.conditions.length >= 16} onClick={() => changeDefinition({ conditions: [...def.conditions, { deviceId: '', kind: 'Property', pointId: null, operator: 'GreaterThan', threshold: 0, maximumAgeSeconds: 300 }] })}><Plus />添加条件</Button></div>
          </Card>
          <Card title="执行动作" icon={<TerminalSquare />} accent="amber">
            {def.actions.map((action, index) => {
              const device = devices.find((item) => item.id === action.deviceId); const profile = profiles.find((item) => item.id === device?.productProfileId); const functions = profileFunctions(profile); const fn = functions.find((item) => item.functionId === action.functionId);
              return <div className="workflow-node" key={action.actionId}><div className="workflow-node__header"><strong>{action.kind === 'Command' ? <TerminalSquare /> : <BellRing />}动作 {index + 1} · {actionNames[action.kind]}</strong><div className="inline-actions"><Button variant="ghost" size="icon" aria-label={`上移动作${index + 1}`} disabled={index === 0} onClick={() => moveAction(index, -1)}><ArrowUp /></Button><Button variant="ghost" size="icon" aria-label={`下移动作${index + 1}`} disabled={index === def.actions.length - 1} onClick={() => moveAction(index, 1)}><ArrowDown /></Button><Button variant="ghost" size="icon" aria-label={`删除动作${index + 1}`} onClick={() => changeDefinition({ actions: def.actions.filter((item) => item.actionId !== action.actionId) })}><Trash2 /></Button></div></div><div className="workflow-condition-grid">
                <FormField label="动作名称"><input maxLength={200} value={action.name} onChange={(e) => changeAction(action.actionId, { name: e.target.value })} /></FormField>
                {action.kind === 'Notification' ? <SearchableSelect label="通知渠道" value={action.channelId ?? ''} onChange={(channelId) => changeAction(action.actionId, { channelId })} options={(references.data?.channels ?? []).filter((item) => item.enabled).map((item) => ({ value: String(item.id), label: String(item.name), description: String(item.provider) }))} /> : <SearchableSelect label={`动作${index + 1}设备`} value={action.deviceId ?? ''} options={deviceOptions} onChange={(deviceId) => changeAction(action.actionId, { deviceId, functionId: null, parameters: {}, allowHighRisk: false })} />}
                {action.kind === 'Command' ? <SearchableSelect label="设备功能" value={action.functionId ?? ''} options={functions.map((item) => ({ value: item.functionId, label: item.name, description: item.functionId }))} onChange={(functionId) => { const next = functions.find((item) => item.functionId === functionId); changeAction(action.actionId, { functionId, name: next?.name ?? action.name, parameters: createSchemaDefaults(next?.inputSchema), allowHighRisk: false }); }} /> : null}
                {action.kind === 'Alarm' ? <FormField label="告警级别"><select value={action.severity} onChange={(e) => changeAction(action.actionId, { severity: e.target.value })}><option value="Info">提示</option><option value="Warning">警告</option><option value="Critical">严重</option></select></FormField> : null}
              </div>{action.kind === 'Command' && fn ? <><SchemaForm schemaText={fn.inputSchema} value={action.parameters} onChange={(parameters) => changeAction(action.actionId, { parameters })} emptyText="此功能无需参数" />{isHighRiskFunction(fn) ? <Notice tone="warning"><label className="inline-check"><input type="checkbox" checked={action.allowHighRisk} onChange={(e) => changeAction(action.actionId, { allowHighRisk: e.target.checked })} />允许场景自动执行此高风险功能</label></Notice> : null}</> : action.kind !== 'Command' ? <FormField label={action.kind === 'Alarm' ? '告警内容' : '通知内容'}><textarea rows={3} maxLength={4000} value={action.message} onChange={(e) => changeAction(action.actionId, { message: e.target.value })} /></FormField> : null}</div>;
            })}
            {!def.actions.length ? <EmptyState label="请添加执行动作" /> : null}
            <div className="workflow-action-buttons">{Object.entries(actionNames).map(([kind, name]) => <Button variant="secondary" key={kind} disabled={def.actions.length >= 16 || kind === 'Notification' && !platform.can('integrations.manage', 'notification-channel')} onClick={() => changeDefinition({ actions: [...def.actions, newSceneAction(kind)] })}><Plus />{name}</Button>)}</div>
          </Card>
        </div><div className="detail-stack"><Card title="执行设置" icon={<Clock3 />} accent="blue"><div className="detail-stack">
          <FormField label="执行超时（秒）"><input type="number" min={30} max={86400} value={def.executionTimeoutSeconds} onChange={(e) => changeDefinition({ executionTimeoutSeconds: Number(e.target.value) })} /></FormField>
          {def.trigger === 'Condition' ? <><FormField label="条件持续时长（秒）"><input type="number" min={0} max={86400} value={def.durationSeconds} onChange={(e) => changeDefinition({ durationSeconds: Number(e.target.value) })} /></FormField><FormField label="触发冷却（秒）"><input type="number" min={5} max={604800} value={def.cooldownSeconds} onChange={(e) => changeDefinition({ cooldownSeconds: Number(e.target.value) })} /></FormField><label className="inline-check"><input type="checkbox" checked={def.repeatWhileMatched} onChange={(e) => changeDefinition({ repeatWhileMatched: e.target.checked })} />条件持续满足时，冷却后重复执行</label></> : null}
          <label className="inline-check"><input type="checkbox" checked={def.continueOnFailure} onChange={(e) => changeDefinition({ continueOnFailure: e.target.checked })} />单个动作失败后继续后续动作</label>
        </div></Card><Card title="运行预览" icon={<CalendarClock />} accent="violet">
          {!preview ? <Button variant="secondary" disabled={busy} onClick={() => void submit(true)}>试算当前配置</Button> : <div className="detail-stack"><span className="muted-copy">试算不执行动作</span>{preview.conditions.map((condition, index) => <div className="workflow-step-result" key={index}><strong>条件 {index + 1} · {condition.matched === null ? '数据不足' : condition.matched ? '满足' : '不满足'}</strong><span>{condition.detail}</span><small>{formatDate(condition.observedAt)}</small></div>)}{preview.nextTimes.length ? <><strong>未来执行时间</strong><ol className="workflow-runtime">{preview.nextTimes.map((value) => <li key={value}><Clock3 size={14} /><time>{new Date(value).toLocaleString('zh-CN', { timeZone: schedule.timeZone, hour12: false })}</time></li>)}</ol><small className="muted-copy">计划时区：{schedule.timeZone}</small></> : null}</div>}
        </Card></div></div>
      </LoadingTable>
    </>;
  }
  const query = tab === 'scenes' ? scenes : executions;
  return <>
    <PageHeader title="自动化场景" description="" actions={<><Button variant="secondary" onClick={query.reload}><RefreshCw />刷新</Button><Button onClick={() => { setDraft(newScene()); setError(null); setPreview(null); }}><Plus />新建场景</Button></>} />
    <div className="section-tabs">{[['scenes', '场景配置'], ['executions', '执行记录']].map(([value, name]) => <button type="button" key={value} data-active={tab === value} onClick={() => switchTab(value as typeof tab)}>{name}</button>)}</div>
    {tab === 'executions' && scope ? <div className="workflow-scope"><span>{scope.name}</span><button type="button" className="text-action" onClick={() => { setScope(null); setPage(1); }}>查看全部场景</button></div> : null}
    <TableToolbar search={search} onSearch={(value) => { setSearch(value); setPage(1); }} placeholder="搜索场景名称" actions={<select aria-label="筛选场景状态" className="table-filter" value={state} onChange={(e) => { setState(e.target.value); setPage(1); }}><option value="">全部状态</option>{(tab === 'scenes' ? [['Enabled', '已启用'], ['Disabled', '已停用'], ['Error', '配置异常'], ['Archived', '已归档']] : [['Pending', '待执行'], ['Running', '执行中'], ['Waiting', '等待结果'], ['Succeeded', '已完成'], ['Failed', '失败'], ['Skipped', '已跳过']]).map(([value, name]) => <option key={value} value={value}>{name}</option>)}</select>} />
    {error ? <Notice tone="danger">{error}</Notice> : null}
    <LoadingTable loading={query.loading && !query.data} error={query.error} onRetry={query.reload}>
      {tab === 'scenes' ? <DataTable rows={scenes.data?.items ?? []} pagination={{ page, pageSize: size, total: scenes.data?.total ?? 0, onChange: (next, nextSize) => { setPage(next); setSize(nextSize); } }} columns={[
        { key: 'name', label: '场景名称', render: (row) => <span className="resource-cell"><strong>{row.name}</strong>{row.data.lastError ? <small>{row.data.lastError}</small> : null}</span> },
        { key: 'trigger', label: '触发方式', render: (row) => triggerNames[row.data.definition.trigger] },
        { key: 'state', label: '状态', render: (row) => <WorkflowStatus value={row.state} /> },
        { key: 'next', label: '下次执行', render: (row) => row.data.definition.trigger === 'Schedule' ? formatDate(row.data.nextScheduledAt) : row.data.definition.trigger === 'Condition' ? '按条件监测' : '手动触发' },
        { key: 'actions', label: '操作', render: (row) => <div className="inline-actions"><button className="text-action" type="button" disabled={busy} onClick={() => void toggle(row)}>{row.data.enabled ? '停用' : '启用'}</button><ConfirmAction size="small" title="立即执行场景" description={`将依次执行“${row.name}”已配置的动作，设备控制以实际回执为准。`} confirmLabel="立即执行" disabled={busy || !row.data.enabled} onConfirm={() => run(row)}>立即执行</ConfirmAction><button className="text-action" type="button" onClick={() => { setScope({ id: row.id, name: row.name }); switchTab('executions'); }}>执行记录</button>{!row.data.enabled && row.state !== 'Archived' ? <ConfirmAction size="small" title="归档场景" description="停止后续触发并保留执行和告警记录；已下发的动作继续按实际结果记录。" confirmLabel="归档" onConfirm={async () => { await platform.api.request(`/api/v1/scenes/${row.id}/archive?tenantId=${tenantId}&expectedRevision=${row.revision}`, { method: 'POST' }); scenes.reload(); }}>归档</ConfirmAction> : null}</div> },
      ]} onRowClick={edit} rowActionLabel="编辑" empty="尚未创建自动化场景" /> : <DataTable rows={executions.data?.items ?? []} pagination={{ page, pageSize: size, total: executions.data?.total ?? 0, onChange: (next, nextSize) => { setPage(next); setSize(nextSize); } }} columns={[
        { key: 'name', label: '场景' }, { key: 'scheduled', label: '触发时间', render: (row) => formatDate(row.data.scheduledAt) }, { key: 'reason', label: '触发来源', render: (row) => row.data.triggerReason },
        { key: 'state', label: '执行状态', render: (row) => <WorkflowStatus value={row.state} /> }, { key: 'updatedAt', label: '更新时间', render: (row) => formatDate(row.updatedAt) },
      ]} onRowClick={(row) => { setSelectedId(row.id); setError(null); }} rowActionLabel="查看结果" empty="暂无场景执行记录" />}
    </LoadingTable>
    <Modal open={Boolean(selectedId)} title={selected.data?.name ?? '场景执行结果'} onClose={() => { setSelectedId(''); setError(null); }} wide footer={<><Button variant="secondary" onClick={selected.reload}><RefreshCw />刷新结果</Button>{selected.data?.state === 'Failed' ? <ConfirmAction title="重试失败动作" description="已成功动作会保留。失败控制将产生新的执行尝试，请先核实设备当前状态。" confirmLabel="重试失败动作" onConfirm={async () => { const row = selected.data!; await platform.api.request(`/api/v1/scenes/executions/${row.id}/retry?tenantId=${tenantId}&expectedRevision=${row.revision}`, { method: 'POST' }); selected.reload(); executions.reload(); }}>重试失败动作</ConfirmAction> : null}</>}>
      <LoadingTable loading={selected.loading && !selected.data} error={selected.error} onRetry={selected.reload}>{selected.data ? <div className="detail-stack"><div className="inline-actions"><WorkflowStatus value={selected.data.state} /><span>{selected.data.data.triggerReason}</span><time>{formatDate(selected.data.data.scheduledAt)}</time></div><DataTable rows={selected.data.data.actions} rowKey="actionId" showPagination={false} columns={[
        { key: 'name', label: '动作' }, { key: 'kind', label: '类型', render: (row) => actionNames[row.kind] }, { key: 'status', label: '实际结果', render: (row) => <WorkflowStatus value={row.status} /> },
        { key: 'detail', label: '结果详情' }, { key: 'attempt', label: '尝试次数' }, { key: 'referenceId', label: '关联记录', render: (row) => row.referenceId ? <a className="workflow-detail-link" href={row.kind === 'Command' ? '#/commands' : row.kind === 'Alarm' ? '#/alarms' : '#/notification-channels'}>查看{actionNames[row.kind]}</a> : '暂无' },
      ]} empty="本次未执行动作" />{error ? <Notice tone="danger">{error}</Notice> : null}</div> : null}</LoadingTable>
    </Modal>
  </>;
}

function localInput(value: string): string { const date = new Date(value); return new Date(date.getTime() - date.getTimezoneOffset() * 60000).toISOString().slice(0, 16); }
