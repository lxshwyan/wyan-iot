import { useMemo, useState } from 'react';
import { Ban, Copy, Plus, RefreshCw } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import {
  ConfirmAction, DataTable, FormField, LoadingTable, MetricCard, Modal, Notice, PageHeader,
  StatusText, SubmitForm, TableToolbar, formatDate, formatValue, useFilteredRows, type TableColumn,
} from '../components/ProductUI';

type Tab = 'clients' | 'webhooks' | 'sinks' | 'deliveries';

export function IntegrationsPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const [tab, setTab] = useState<Tab>('clients');
  const [search, setSearch] = useState('');
  const [createOpen, setCreateOpen] = useState(false);
  const [selected, setSelected] = useState<DataRow | null>(null);
  const [oneTimeSecret, setOneTimeSecret] = useState<{ title: string; value: string } | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [clientDraft, setClientDraft] = useState({ name: '', telemetry: true, commands: false, webhooks: false });
  const [webhookDraft, setWebhookDraft] = useState({ name: '', endpoint: '', telemetry: true, commands: true, alarms: true, custom: '' });
  const [sinkDraft, setSinkDraft] = useState({ name: '', kind: 'Mqtt', telemetry: true, events: true, commands: true, alarms: true, custom: '', configuration: sinkConfigurationTemplate('Mqtt') });
  const clients = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/integrations/clients?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const webhooks = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/integrations/webhooks?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const deliveries = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/integrations/webhook-deliveries?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const sinks = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/integrations/data-sinks?tenantId=${encodeURIComponent(tenantId)}`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const sinkDeliveries = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/integrations/data-sink-deliveries?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal }), [platform.api, tenantId], Boolean(tenantId));

  const activeClients = clients.data?.filter((row) => row.status === 'Active').length ?? 0;
  const pending = [...(deliveries.data ?? []), ...(sinkDeliveries.data ?? [])].filter((row) => row.status === 'Pending').length;
  const deadLetters = [...(deliveries.data ?? []), ...(sinkDeliveries.data ?? [])].filter((row) => row.status === 'DeadLetter').length;
  const sourceRows = tab === 'clients' ? clients.data ?? [] : tab === 'webhooks' ? webhooks.data ?? [] : tab === 'sinks' ? sinks.data ?? [] : [
    ...(deliveries.data ?? []).map((row) => ({ ...row, channel: 'HTTPS Webhook' })),
    ...(sinkDeliveries.data ?? []).map((row) => ({ ...row, channel: '数据目标' })),
  ];
  const sourceLoading = tab === 'clients' ? clients.loading : tab === 'webhooks' ? webhooks.loading : tab === 'sinks' ? sinks.loading : deliveries.loading || sinkDeliveries.loading;
  const sourceError = tab === 'clients' ? clients.error : tab === 'webhooks' ? webhooks.error : tab === 'sinks' ? sinks.error : deliveries.error ?? sinkDeliveries.error;
  const filtered = useFilteredRows(sourceRows, search, tab === 'clients'
    ? ['name', 'status', 'scopes', 'id'] : tab === 'webhooks'
      ? ['name', 'endpoint', 'status', 'eventTypes'] : tab === 'sinks'
        ? ['name', 'kind', 'status', 'eventTypes'] : ['channel', 'eventType', 'status', 'correlationId', 'lastError']);

  const columns = useMemo<readonly TableColumn[]>(() => tab === 'clients' ? [
    { key: 'name', label: '客户端名称', width: '25%' },
    { key: 'scopes', label: '授权范围', width: '35%' },
    { key: 'status', label: '状态', width: '12%', render: (row) => <StatusText status={row.status} /> },
    { key: 'createdAt', label: '创建时间', width: '20%', render: (row) => formatDate(row.createdAt) },
  ] : tab === 'webhooks' ? [
    { key: 'name', label: '订阅名称', width: '20%' },
    { key: 'endpoint', label: 'HTTPS 地址', width: '34%' },
    { key: 'eventTypes', label: '事件', width: '28%' },
    { key: 'status', label: '状态', width: '12%', render: (row) => <StatusText status={row.status} /> },
  ] : tab === 'sinks' ? [
    { key: 'name', label: '目标名称', width: '24%' },
    { key: 'kind', label: '传输类型', width: '14%' },
    { key: 'eventTypes', label: '订阅事件', width: '38%' },
    { key: 'status', label: '状态', width: '12%', render: (row) => <StatusText status={row.status} /> },
    { key: 'createdAt', label: '创建时间', width: '18%', render: (row) => formatDate(row.createdAt) },
  ] : [
    { key: 'channel', label: '通道', width: '12%' },
    { key: 'eventType', label: '事件类型', width: '18%' },
    { key: 'status', label: '状态', width: '12%', render: (row) => <StatusText status={row.status} /> },
    { key: 'attemptCount', label: '尝试', width: '8%' },
    { key: 'correlationId', label: '关联 ID', width: '27%' },
    { key: 'lastError', label: '最近错误', width: '20%' },
    { key: 'createdAt', label: '创建时间', width: '18%', render: (row) => formatDate(row.createdAt) },
  ], [tab]);

  async function createClient() {
    const scopes = [clientDraft.telemetry && 'telemetry.read', clientDraft.commands && 'commands.execute', clientDraft.webhooks && 'webhooks.read'].filter(Boolean);
    setSubmitting(true); setError(null);
    try {
      const created = await platform.api.request<DataRow>('/api/v1/integrations/clients', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, name: clientDraft.name.trim(), scopes }),
      });
      setCreateOpen(false); clients.reload();
      setOneTimeSecret({ title: 'API 客户端密钥', value: String(created.secret) });
    } catch (reason) { setError(reason instanceof Error ? reason.message : '客户端创建失败'); }
    finally { setSubmitting(false); }
  }

  async function createWebhook() {
    const eventTypes = [webhookDraft.telemetry && 'telemetry.updated', webhookDraft.commands && 'command.updated', webhookDraft.alarms && 'alarm.updated', ...webhookDraft.custom.split(',')].filter(Boolean).map(String).map((value) => value.trim()).filter(Boolean);
    setSubmitting(true); setError(null);
    try {
      const created = await platform.api.request<DataRow>('/api/v1/integrations/webhooks', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, name: webhookDraft.name.trim(), endpoint: webhookDraft.endpoint.trim(), eventTypes }),
      });
      setCreateOpen(false); webhooks.reload();
      setOneTimeSecret({ title: 'Webhook 签名密钥', value: String(created.signingSecret) });
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Webhook 创建失败'); }
    finally { setSubmitting(false); }
  }

  async function createSink() {
    const eventTypes = [sinkDraft.telemetry && 'telemetry.updated', sinkDraft.events && 'device.event.received', sinkDraft.commands && 'command.updated', sinkDraft.alarms && 'alarm.updated', ...sinkDraft.custom.split(',')].filter(Boolean).map(String).map((value) => value.trim()).filter(Boolean);
    setSubmitting(true); setError(null);
    try {
      await platform.api.request('/api/v1/integrations/data-sinks', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ tenantId, name: sinkDraft.name.trim(), kind: sinkDraft.kind, eventTypes, configuration: JSON.parse(sinkDraft.configuration) as unknown }),
      });
      setCreateOpen(false); sinks.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '数据目标创建失败'); }
    finally { setSubmitting(false); }
  }

  async function revokeClient() {
    if (!selected) return;
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/integrations/clients/${encodeURIComponent(String(selected.id))}/revoke?tenantId=${encodeURIComponent(tenantId)}`, { method: 'POST' });
      setSelected(null); clients.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '客户端吊销失败'); }
    finally { setSubmitting(false); }
  }

  const reload = () => { clients.reload(); webhooks.reload(); deliveries.reload(); sinks.reload(); sinkDeliveries.reload(); };
  return <>
    <PageHeader title="开放集成" description="API 凭证、权限范围与可靠事件推送" actions={<><Button variant="secondary" onClick={reload}><RefreshCw />刷新</Button>{tab !== 'deliveries' ? <Button onClick={() => { setError(null); setCreateOpen(true); }}><Plus />{tab === 'webhooks' ? '新增 Webhook' : tab === 'sinks' ? '新增数据目标' : '新增客户端'}</Button> : null}</>} />
    <section className="summary-grid summary-grid--four"><MetricCard label="启用客户端" value={activeClients} /><MetricCard label="推送目标" value={(webhooks.data?.length ?? 0) + (sinks.data?.length ?? 0)} /><MetricCard label="等待投递" value={pending} tone={pending ? 'warning' : 'healthy'} /><MetricCard label="死信" value={deadLetters} tone={deadLetters ? 'danger' : 'healthy'} /></section>
    <div className="section-tabs"><button data-active={tab === 'clients'} onClick={() => setTab('clients')}>API 客户端</button><button data-active={tab === 'webhooks'} onClick={() => setTab('webhooks')}>Webhook</button><button data-active={tab === 'sinks'} onClick={() => setTab('sinks')}>MQTT / Redis / 数据库</button><button data-active={tab === 'deliveries'} onClick={() => setTab('deliveries')}>投递记录</button></div>
    <TableToolbar search={search} onSearch={setSearch} placeholder="搜索名称、事件、Scope 或关联 ID" />
    <LoadingTable loading={sourceLoading} error={sourceError}><DataTable rows={filtered} columns={columns} onRowClick={setSelected} empty={tab === 'deliveries' ? '暂无投递记录' : '暂无集成配置'} /></LoadingTable>

    <Modal open={createOpen && tab === 'clients'} title="新增 API 客户端" description="密钥只显示一次；客户端使用 client_credentials 换取短期令牌。" onClose={() => setCreateOpen(false)} footer={<><Button variant="secondary" onClick={() => setCreateOpen(false)}>取消</Button><Button disabled={submitting} onClick={() => void createClient()}>创建客户端</Button></>}>
      <SubmitForm onSubmit={createClient}><FormField label="客户端名称" wide><input value={clientDraft.name} onChange={(event) => setClientDraft({ ...clientDraft, name: event.target.value })} /></FormField><FormField label="授权范围" wide><div className="check-list"><label><input type="checkbox" checked={clientDraft.telemetry} onChange={(event) => setClientDraft({ ...clientDraft, telemetry: event.target.checked })} />读取遥测</label><label><input type="checkbox" checked={clientDraft.commands} onChange={(event) => setClientDraft({ ...clientDraft, commands: event.target.checked })} />执行控制</label><label><input type="checkbox" checked={clientDraft.webhooks} onChange={(event) => setClientDraft({ ...clientDraft, webhooks: event.target.checked })} />读取 Webhook</label></div></FormField></SubmitForm>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
    <Modal open={createOpen && tab === 'webhooks'} title="新增 Webhook" description="仅允许公网 HTTPS 地址；投递使用 HMAC-SHA256 签名并自动重试。" onClose={() => setCreateOpen(false)} footer={<><Button variant="secondary" onClick={() => setCreateOpen(false)}>取消</Button><Button disabled={submitting} onClick={() => void createWebhook()}>创建 Webhook</Button></>}>
      <SubmitForm onSubmit={createWebhook}><FormField label="订阅名称"><input value={webhookDraft.name} onChange={(event) => setWebhookDraft({ ...webhookDraft, name: event.target.value })} /></FormField><FormField label="HTTPS 地址"><input type="url" value={webhookDraft.endpoint} onChange={(event) => setWebhookDraft({ ...webhookDraft, endpoint: event.target.value })} /></FormField><FormField label="标准事件" wide><div className="check-list"><label><input type="checkbox" checked={webhookDraft.telemetry} onChange={(event) => setWebhookDraft({ ...webhookDraft, telemetry: event.target.checked })} />遥测更新</label><label><input type="checkbox" checked={webhookDraft.commands} onChange={(event) => setWebhookDraft({ ...webhookDraft, commands: event.target.checked })} />命令状态</label><label><input type="checkbox" checked={webhookDraft.alarms} onChange={(event) => setWebhookDraft({ ...webhookDraft, alarms: event.target.checked })} />告警更新</label></div></FormField><FormField label="扩展事件" wide hint="多个事件用英文逗号分隔"><input value={webhookDraft.custom} onChange={(event) => setWebhookDraft({ ...webhookDraft, custom: event.target.value })} /></FormField></SubmitForm>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
    <Modal open={createOpen && tab === 'sinks'} title="新增可靠数据目标" description="目标配置会加密保存；失败自动重试，超过上限进入死信。" onClose={() => setCreateOpen(false)} footer={<><Button variant="secondary" onClick={() => setCreateOpen(false)}>取消</Button><Button disabled={submitting || !sinkDraft.name.trim()} onClick={() => void createSink()}>创建数据目标</Button></>} wide>
      <SubmitForm onSubmit={createSink}>
        <FormField label="目标名称"><input value={sinkDraft.name} onChange={(event) => setSinkDraft({ ...sinkDraft, name: event.target.value })} /></FormField>
        <FormField label="传输类型"><select value={sinkDraft.kind} onChange={(event) => { const kind = event.target.value; setSinkDraft({ ...sinkDraft, kind, configuration: sinkConfigurationTemplate(kind) }); }}><option value="Mqtt">MQTT 5</option><option value="Redis">Redis Stream / PubSub</option><option value="PostgreSql">PostgreSQL 表</option></select></FormField>
        <FormField label="标准事件" wide><div className="check-list"><label><input type="checkbox" checked={sinkDraft.telemetry} onChange={(event) => setSinkDraft({ ...sinkDraft, telemetry: event.target.checked })} />遥测更新</label><label><input type="checkbox" checked={sinkDraft.events} onChange={(event) => setSinkDraft({ ...sinkDraft, events: event.target.checked })} />设备事件</label><label><input type="checkbox" checked={sinkDraft.commands} onChange={(event) => setSinkDraft({ ...sinkDraft, commands: event.target.checked })} />命令状态</label><label><input type="checkbox" checked={sinkDraft.alarms} onChange={(event) => setSinkDraft({ ...sinkDraft, alarms: event.target.checked })} />告警更新</label></div></FormField>
        <FormField label="扩展事件" wide hint="多个事件用英文逗号分隔"><input value={sinkDraft.custom} onChange={(event) => setSinkDraft({ ...sinkDraft, custom: event.target.value })} /></FormField>
        <FormField label="连接配置 JSON" wide hint="密码和连接串只在当前表单填写，保存后不再返回明文。"><textarea className="mono-input" rows={12} value={sinkDraft.configuration} onChange={(event) => setSinkDraft({ ...sinkDraft, configuration: event.target.value })} /></FormField>
      </SubmitForm>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
    <Modal open={Boolean(oneTimeSecret)} title={oneTimeSecret?.title ?? ''} description="这是唯一一次显示，请立即保存到安全的凭证系统。" onClose={() => setOneTimeSecret(null)} footer={<Button onClick={() => void navigator.clipboard.writeText(oneTimeSecret?.value ?? '')}><Copy />复制密钥</Button>}><Notice tone="warning">关闭后平台不会再次返回明文。</Notice><pre className="credential-block">{oneTimeSecret?.value}</pre></Modal>
    <Modal open={Boolean(selected)} title={String(selected?.name ?? selected?.eventType ?? '集成详情')} description={String(selected?.id ?? '')} onClose={() => { setSelected(null); setError(null); }} wide footer={tab === 'clients' && selected?.status === 'Active' ? <ConfirmAction title="吊销 API 客户端" description="吊销后，现有客户端凭证将不能再换取访问令牌。" confirmation={`确认吊销“${String(selected.name ?? selected.id)}”？该操作不能恢复。`} confirmLabel="确认吊销" pendingLabel="吊销中…" disabled={submitting} onConfirm={revokeClient}><Ban />吊销客户端</ConfirmAction> : undefined}>
      {selected ? <div className="detail-stack"><dl className="definition-grid">{Object.entries(selected).filter(([key]) => !['secret', 'signingSecret', 'payload'].includes(key)).slice(0, 12).map(([key, value]) => <div key={key}><dt>{detailLabel(key)}</dt><dd>{detailValue(key, value)}</dd></div>)}</dl>{selected.payload ? <pre className="json-block">{JSON.stringify(selected.payload, null, 2)}</pre> : null}</div> : null}
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
  </>;
}

function detailLabel(key: string) {
  const labels: Record<string, string> = { id: '标识', name: '名称', kind: '传输类型', channel: '通道', scopes: '授权范围', status: '状态', createdAt: '创建时间', revokedAt: '吊销时间', endpoint: '回调地址', eventTypes: '事件类型', eventType: '事件类型', attemptCount: '尝试次数', correlationId: '关联 ID', nextAttemptAt: '下次重试', deliveredAt: '送达时间', lastError: '最近错误', revision: '修订号' };
  return labels[key] ?? key;
}

function detailValue(key: string, value: unknown) {
  if (key === 'status') return <StatusText status={value} />;
  return key.toLowerCase().includes('at') ? formatDate(value) : formatValue(value);
}

function sinkConfigurationTemplate(kind: string): string {
  const value = kind === 'Redis'
    ? { host: 'redis.example.com', port: 6380, tls: true, channel: 'iot:events', mode: 'stream', database: 0, username: '', password: '' }
    : kind === 'PostgreSql'
      ? { connectionString: 'Host=db.example.com;Port=5432;Database=iot;Username=iot_writer;Password=replace-me;SSL Mode=Require', schema: 'public', table: 'iot_events' }
      : { host: 'mqtt.example.com', port: 8883, tls: true, topic: 'iot/events/{eventType}', username: '', password: '', qos: 1, retain: false };
  return JSON.stringify(value, null, 2);
}
