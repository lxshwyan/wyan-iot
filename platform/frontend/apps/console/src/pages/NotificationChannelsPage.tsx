import { useEffect, useState } from 'react';
import { ArrowLeft, Mail, Plus, RefreshCw, Send, Settings2 } from 'lucide-react';
import { Button, Card } from '@iot-platform/ui';
import { useEditorGuard } from '../app/useEditorGuard';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { ConfirmAction, DataTable, FormField, LoadingTable, Modal, Notice, PageHeader, TableToolbar, formatDate } from '../components/ProductUI';
import { SchemaForm, createSchemaDefaults, parseObjectSchema, validateSchemaValue, type JsonObject } from '../components/SchemaForm';
import { WorkflowStatus } from '../components/WorkflowUI';
import { type DocumentPage, type DocumentRow } from '../app/document-data';

interface Provider extends DataRow { id: string; name: string; settingsSchema: string; secretsSchema: string; }
interface Channel extends DataRow { id: string; name: string; provider: string; enabled: boolean; settings: JsonObject; hasCredentials: boolean; alarmEvents: string[]; ruleIds: string[]; revision: number; }
interface Delivery extends DataRow { channelId: string; channelName: string; provider: string; title: string; message: string; source: string; createdAt: string; attempts: Array<{ number: number; at: string; status: string; detail: string }>; receipt?: string | null; }
interface ChannelDraft { id: string; name: string; provider: string; enabled: boolean; settings: JsonObject; secrets: JsonObject; alarmEvents: string[]; ruleIds: string[]; revision: number; }

export function NotificationChannelsPage() {
  const platform = usePlatform(); const tenantId = platform.tenantId;
  const [tab, setTab] = useState<'channels' | 'deliveries'>(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').has('deliveryId') ? 'deliveries' : 'channels'); const [page, setPage] = useState(1); const [size, setSize] = useState(10);
  const [search, setSearch] = useState(''); const [state, setState] = useState('');
  const [draft, setDraft] = useState<ChannelDraft | null>(null); const [busy, setBusy] = useState(false); const [error, setError] = useState<string | null>(null);
  useEditorGuard(draft);
  const [testChannel, setTestChannel] = useState<Channel | null>(null); const [testTitle, setTestTitle] = useState('微言物联网平台 · 渠道测试');
  const [testMessage, setTestMessage] = useState('这是一条由你发起的渠道连通测试。'); const [selectedId, setSelectedId] = useState(() => new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('deliveryId') ?? '');
  const providers = useApiQuery<Provider[]>((signal) => platform.api.request(`/api/v1/notifications/providers?tenantId=${tenantId}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const params = new URLSearchParams({ tenantId, page: String(page), pageSize: String(size), search, state });
  const channels = useApiQuery<DocumentPage<Channel>>((signal) => platform.api.request(`/api/v1/notifications/channels?${params}`, { signal }), [platform.api, tenantId, page, size, search, state], Boolean(tenantId) && tab === 'channels' && !draft);
  const deliveries = useApiQuery<DocumentPage<DocumentRow<Delivery>>>((signal) => platform.api.request(`/api/v1/notifications/deliveries?${params}`, { signal }), [platform.api, tenantId, page, size, search, state], Boolean(tenantId) && tab === 'deliveries' && !draft);
  const selected = useApiQuery<DocumentRow<Delivery>>((signal) => platform.api.request(`/api/v1/notifications/deliveries/${selectedId}?tenantId=${tenantId}`, { signal }), [platform.api, tenantId, selectedId], Boolean(selectedId));
  useEffect(() => { const timer = window.setInterval(() => { if (tab === 'deliveries') deliveries.reload(); if (selectedId) selected.reload(); }, 3000); return () => window.clearInterval(timer); }, [tab, selectedId, deliveries.reload, selected.reload]);
  const provider = providers.data?.find((item) => item.id === draft?.provider);
  const providerName = (value: string) => providers.data?.find((item) => item.id === value)?.name ?? value;
  function changeTab(next: typeof tab) { setTab(next); setPage(1); setSearch(''); setState(''); setError(null); }
  function create() { const first = providers.data?.[0]; if (!first) return; setError(null); setDraft({ id: '', name: '', provider: first.id, enabled: true, settings: createSchemaDefaults(first.settingsSchema), secrets: {}, alarmEvents: [], ruleIds: [], revision: 0 }); }
  function edit(channel: Channel) { setError(null); setDraft({ ...channel, secrets: {} }); }
  async function save() {
    if (!draft || !provider) return;
    const secretsSchema = parseObjectSchema(provider.secretsSchema);
    const issues = [...validateSchemaValue(provider.settingsSchema, draft.settings), ...validateSchemaValue(draft.id && secretsSchema.ok ? { ...secretsSchema.schema, required: [] } : provider.secretsSchema, draft.secrets)];
    if (!draft.name.trim() || issues.length) { setError(issues.join('；') || '请填写渠道名称。'); return; }
    setBusy(true); setError(null);
    try { await platform.api.request(`/api/v1/notifications/channels${draft.id ? '/' + draft.id : ''}`, { method: draft.id ? 'PUT' : 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ...draft, tenantId, expectedRevision: draft.revision }) }); setDraft(null); channels.reload(); }
    catch (e) { setError(e instanceof Error ? e.message : '渠道保存失败'); } finally { setBusy(false); }
  }
  async function toggle(channel: Channel) {
    setBusy(true); setError(null);
    try { await platform.api.request(`/api/v1/notifications/channels/${channel.id}`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ...channel, tenantId, expectedRevision: channel.revision, enabled: !channel.enabled, secrets: null }) }); channels.reload(); }
    catch (e) { setError(e instanceof Error ? e.message : '渠道状态修改失败'); } finally { setBusy(false); }
  }
  async function sendTest() {
    if (!testChannel) return; setBusy(true); setError(null);
    try { const delivery = await platform.api.request<DocumentRow<Delivery>>(`/api/v1/notifications/channels/${testChannel.id}/test`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, requestId: crypto.randomUUID(), title: testTitle, message: testMessage }) }); setTestChannel(null); setSelectedId(delivery.id); changeTab('deliveries'); }
    catch (e) { setError(e instanceof Error ? e.message : '测试投递提交失败'); } finally { setBusy(false); }
  }
  async function retry() {
    const row = selected.data; if (!row) return; setBusy(true); setError(null);
    try { await platform.api.request(`/api/v1/notifications/deliveries/${row.id}/retry?tenantId=${tenantId}&expectedRevision=${row.revision}`, { method: 'POST' }); selected.reload(); deliveries.reload(); }
    catch (e) { setError(e instanceof Error ? e.message : '重试失败'); } finally { setBusy(false); }
  }

  if (draft) return <>
    <PageHeader title={draft.id ? '配置通知渠道' : '新增通知渠道'} description="" actions={<><Button variant="secondary" disabled={busy} onClick={() => { setDraft(null); setError(null); }}><ArrowLeft />返回</Button><Button disabled={busy || !provider} onClick={() => void save()}>{busy ? '保存中…' : '保存渠道'}</Button></>} />
    {error ? <Notice tone="danger">{error}</Notice> : null}
    <LoadingTable loading={providers.loading && !providers.data} error={providers.error} onRetry={providers.reload}>
      <div className="workflow-editor">
        <Card title="渠道配置" icon={<Settings2 />} accent="violet"><div className="detail-stack">
          <div className="form-grid"><FormField label="渠道名称"><input maxLength={200} value={draft.name} onChange={(e) => setDraft({ ...draft, name: e.target.value })} /></FormField>
            <FormField label="通知方式"><select disabled={Boolean(draft.id)} value={draft.provider} onChange={(e) => { const next = providers.data?.find((item) => item.id === e.target.value); if (next) setDraft({ ...draft, provider: next.id, settings: createSchemaDefaults(next.settingsSchema), secrets: {} }); }}>{providers.data?.map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}</select></FormField></div>
          {provider && provider.settingsSchema !== '{}' ? <SchemaForm schemaText={provider.settingsSchema} value={draft.settings} onChange={(settings) => setDraft({ ...draft, settings })} emptyText="" /> : null}
          <label className="inline-check"><input type="checkbox" checked={draft.enabled} onChange={(e) => setDraft({ ...draft, enabled: e.target.checked })} />启用渠道</label>
        </div></Card>
        <div className="detail-stack"><Card title="凭据" icon={<Mail />} accent="blue"><div className="detail-stack">
          {draft.id ? <span className="muted-copy">已保存的凭据不回显；留空保留原值。</span> : null}
          {provider ? <SchemaForm schemaText={provider.secretsSchema} value={draft.secrets} onChange={(secrets) => setDraft({ ...draft, secrets })} emptyText="此渠道无需凭据" /> : null}
        </div></Card><Card title="告警自动通知" accent="amber"><div className="workflow-checks">{[['Active', '活动告警'], ['Acknowledged', '告警确认'], ['Recovered', '告警恢复'], ['Closed', '告警关闭']].map(([value, label]) => <label className="inline-check" key={value}><input type="checkbox" checked={draft.alarmEvents.includes(value!)} onChange={(e) => setDraft({ ...draft, alarmEvents: e.target.checked ? [...draft.alarmEvents, value!] : draft.alarmEvents.filter((item) => item !== value) })} />{label}</label>)}</div></Card></div>
      </div>
    </LoadingTable>
  </>;
  const query = tab === 'channels' ? channels : deliveries;
  return <>
    <PageHeader title="通知渠道" description="" actions={<><Button variant="secondary" onClick={() => query.reload()}><RefreshCw />刷新</Button><Button disabled={!providers.data?.length} onClick={create}><Plus />新增渠道</Button></>} />
    <div className="section-tabs">{[['channels', '通知渠道'], ['deliveries', '投递记录']].map(([value, label]) => <button type="button" key={value} data-active={tab === value} onClick={() => changeTab(value as typeof tab)}>{label}</button>)}</div>
    <TableToolbar search={search} onSearch={(value) => { setSearch(value); setPage(1); }} placeholder={tab === 'channels' ? '搜索渠道名称' : '搜索通知标题'} actions={<select className="table-filter" aria-label="筛选状态" value={state} onChange={(e) => { setState(e.target.value); setPage(1); }}><option value="">全部状态</option>{(tab === 'channels' ? [['Enabled', '已启用'], ['Disabled', '已停用']] : [['Pending', '待执行'], ['ProviderAccepted', '服务商已受理'], ['Retrying', '等待重试'], ['Failed', '失败'], ['Unknown', '结果未知']]).map(([value, label]) => <option key={value} value={value}>{label}</option>)}</select>} />
    {error ? <Notice tone="danger">{error}</Notice> : null}
    {providers.error ? <Notice tone="danger">{providers.error}</Notice> : null}
    <LoadingTable loading={query.loading && !query.data} error={query.error} onRetry={query.reload}>
      {tab === 'channels' ? <DataTable rows={channels.data?.items ?? []} pagination={{ page, pageSize: size, total: channels.data?.total ?? 0, onChange: (next, nextSize) => { setPage(next); setSize(nextSize); } }} columns={[
        { key: 'name', label: '渠道名称' }, { key: 'provider', label: '通知方式', render: (row) => providerName(row.provider) },
        { key: 'enabled', label: '状态', render: (row) => <WorkflowStatus value={row.enabled ? 'Enabled' : 'Disabled'} /> },
        { key: 'alarmEvents', label: '告警订阅', render: (row) => row.alarmEvents.length ? row.alarmEvents.map((event) => ({ Active: '活动', Acknowledged: '确认', Recovered: '恢复', Closed: '关闭' })[event]).join('、') : '由场景调用' },
        { key: 'actions', label: '操作', render: (row) => <div className="inline-actions"><button className="text-action" type="button" disabled={busy || !row.enabled} onClick={() => { setError(null); setTestChannel(row); }}>发送测试</button><button className="text-action" type="button" disabled={busy} onClick={() => void toggle(row)}>{row.enabled ? '停用' : '启用'}</button>{!row.enabled ? <ConfirmAction size="small" title="删除渠道" description="删除后无法继续使用此渠道；已有投递记录保留。" confirmLabel="删除" onConfirm={async () => { await platform.api.request(`/api/v1/notifications/channels/${row.id}?tenantId=${tenantId}&expectedRevision=${row.revision}`, { method: 'DELETE' }); channels.reload(); }}>删除</ConfirmAction> : null}</div> },
      ]} onRowClick={edit} rowActionLabel="配置" empty="尚未配置通知渠道" /> : <DataTable rows={deliveries.data?.items ?? []} pagination={{ page, pageSize: size, total: deliveries.data?.total ?? 0, onChange: (next, nextSize) => { setPage(next); setSize(nextSize); } }} columns={[
        { key: 'name', label: '通知标题' }, { key: 'channel', label: '通知渠道', render: (row) => row.data.channelName },
        { key: 'state', label: '状态', render: (row) => <WorkflowStatus value={row.state} /> },
        { key: 'attempts', label: '发送次数', render: (row) => row.data.attempts.length },
        { key: 'updatedAt', label: '更新时间', render: (row) => formatDate(row.updatedAt) },
      ]} onRowClick={(row) => { setSelectedId(row.id); setError(null); }} rowActionLabel="查看记录" empty="暂无投递记录" />}
    </LoadingTable>
    <Modal open={Boolean(testChannel)} title={`发送测试 · ${testChannel?.name ?? ''}`} onClose={() => setTestChannel(null)} footer={<><Button variant="secondary" onClick={() => setTestChannel(null)}>取消</Button><Button disabled={busy || !testTitle.trim() || !testMessage.trim()} onClick={() => void sendTest()}><Send />发送测试</Button></>}><div className="detail-stack"><FormField label="标题"><input maxLength={200} value={testTitle} onChange={(e) => setTestTitle(e.target.value)} /></FormField><FormField label="消息"><textarea rows={4} maxLength={4000} value={testMessage} onChange={(e) => setTestMessage(e.target.value)} /></FormField>{error ? <Notice tone="danger">{error}</Notice> : null}</div></Modal>
    <Modal open={Boolean(selectedId)} title="通知投递记录" onClose={() => { setSelectedId(''); setError(null); }} wide footer={<><Button variant="secondary" onClick={() => selected.reload()}><RefreshCw />刷新结果</Button>{selected.data && ['Failed', 'Unknown', 'PartiallyAccepted', 'Expired'].includes(selected.data.state) ? <ConfirmAction title="重试投递" description={selected.data.state === 'Unknown' ? '上次发送结果未知，请先核对接收端，重试可能产生重复通知。' : selected.data.state === 'PartiallyAccepted' ? '只重试服务商未受理的号码，已受理号码会保留。' : '使用当前渠道配置重新投递此通知。'} confirmLabel="确认重试" disabled={busy} onConfirm={retry}>重试投递</ConfirmAction> : null}</>}>
      <LoadingTable loading={selected.loading && !selected.data} error={selected.error} onRetry={selected.reload}>{selected.data ? <div className="detail-stack"><div className="inline-actions"><WorkflowStatus value={selected.data.state} /><span>{selected.data.data.channelName}</span></div><strong>{selected.data.data.title}</strong><p className="workflow-message">{selected.data.data.message}</p><DataTable rows={selected.data.data.attempts.map((attempt) => ({ ...attempt, id: attempt.number }))} showPagination={false} columns={[{ key: 'number', label: '次数' }, { key: 'at', label: '时间', render: (row) => formatDate(row.at) }, { key: 'status', label: '结果', render: (row) => <WorkflowStatus value={row.status} /> }, { key: 'detail', label: '详情' }]} empty="等待工作进程发送" />{selected.data.data.receipt ? <details><summary>服务商回执</summary><pre className="json-block">{selected.data.data.receipt}</pre></details> : null}{error ? <Notice tone="danger">{error}</Notice> : null}</div> : null}</LoadingTable>
    </Modal>
  </>;
}
