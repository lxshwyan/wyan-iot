import { useMemo, useState } from 'react';
import { BellRing, Plus, RefreshCw, UsersRound } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import {
  ConfirmAction, DataTable, FormField, LoadingTable, MetricCard, Modal, Notice, PageHeader, StatusText,
  SubmitForm, TableToolbar, formatDate, formatValue, useFilteredRows, type TableColumn,
} from '../components/ProductUI';
import { validatePolicyStages, type PolicyStageDraft } from './operations-ui';

type Tab = 'inbox' | 'policies' | 'groups';

interface NotificationRow extends DataRow {
  id: string;
  title: string;
  body: string;
  stage: number;
  readAt?: string | null;
  createdAt: string;
}

interface GroupRow extends DataRow {
  id: string;
  name: string;
  memberSubjectIds: string[];
  enabled: boolean;
  revision: number;
  createdAt: string;
}

interface PolicyRow extends DataRow {
  id: string;
  name: string;
  minimumSeverity: string;
  stages: Array<{ level: number; responderGroupId: string; afterMinutes: number }>;
  autoCreateWorkOrder: boolean;
  enabled: boolean;
  revision: number;
  createdAt: string;
}

interface IdentityEntry extends DataRow {
  subjectId: string;
  displayName: string;
}

interface MemberRow extends DataRow {
  subjectId: string;
  active: boolean;
}

export function NotificationsPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const [tab, setTab] = useState<Tab>('inbox');
  const [search, setSearch] = useState('');
  const [createGroupOpen, setCreateGroupOpen] = useState(false);
  const [createPolicyOpen, setCreatePolicyOpen] = useState(false);
  const [selected, setSelected] = useState<DataRow | null>(null);
  const [groupDraft, setGroupDraft] = useState({ name: '', members: [] as string[] });
  const [policyDraft, setPolicyDraft] = useState({ name: '', minimumSeverity: 'Warning', autoCreateWorkOrder: true, stages: [] as PolicyStageDraft[] });
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  const notifications = useApiQuery<NotificationRow[]>(
    (signal) => platform.api.request(`/api/v1/incident-operations/notifications?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));
  const groups = useApiQuery<GroupRow[]>(
    (signal) => platform.api.request(`/api/v1/incident-operations/responder-groups?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));
  const policies = useApiQuery<PolicyRow[]>(
    (signal) => platform.api.request(`/api/v1/incident-operations/policies?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));
  const identities = useApiQuery<IdentityEntry[]>(
    (signal) => platform.api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/identity-directory?limit=200`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));
  const members = useApiQuery<MemberRow[]>(
    (signal) => platform.api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/members`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));

  const identityBySubject = useMemo(() => new Map((identities.data ?? []).map((item) => [item.subjectId, item.displayName])), [identities.data]);
  const groupById = useMemo(() => new Map((groups.data ?? []).map((item) => [item.id, item])), [groups.data]);
  const activeMembers = useMemo(() => (members.data ?? []).filter((item) => item.active), [members.data]);
  const enabledGroups = useMemo(() => (groups.data ?? []).filter((item) => item.enabled), [groups.data]);
  const source: DataRow[] = tab === 'inbox' ? notifications.data ?? [] : tab === 'policies' ? policies.data ?? [] : groups.data ?? [];
  const rows = useFilteredRows(source, search, tab === 'inbox' ? ['title', 'body', 'stage'] : tab === 'policies' ? ['name', 'minimumSeverity', 'enabled'] : ['name', 'memberSubjectIds', 'enabled']);
  const unread = (notifications.data ?? []).filter((item) => !item.readAt).length;
  const enabledPolicyCount = (policies.data ?? []).filter((item) => item.enabled).length;
  const enabledGroupCount = enabledGroups.length;

  const columns: readonly TableColumn[] = tab === 'inbox' ? [
    { key: 'readAt', label: '状态', width: '11%', render: (row) => <StatusText status={row.readAt ? 'Read' : 'Unread'} /> },
    { key: 'title', label: '通知', width: '25%' },
    { key: 'body', label: '内容', width: '39%' },
    { key: 'stage', label: '升级阶段', width: '10%', render: (row) => `第 ${formatValue(row.stage)} 级` },
    { key: 'createdAt', label: '送达时间', width: '15%', render: (row) => formatDate(row.createdAt) },
  ] : tab === 'policies' ? [
    { key: 'name', label: '策略名称', width: '27%' },
    { key: 'minimumSeverity', label: '最低级别', width: '13%', render: (row) => <StatusText status={row.minimumSeverity} /> },
    { key: 'stages', label: '升级路径', width: '32%', render: (row) => policyPath(row as PolicyRow, groupById) },
    { key: 'autoCreateWorkOrder', label: '自动工单', width: '13%', render: (row) => row.autoCreateWorkOrder ? '开启' : '关闭' },
    { key: 'enabled', label: '状态', width: '12%', render: (row) => <StatusText status={row.enabled ? 'Active' : 'Disabled'} /> },
  ] : [
    { key: 'name', label: '响应组', width: '30%' },
    { key: 'memberSubjectIds', label: '值班成员', width: '42%', render: (row) => (row.memberSubjectIds as string[]).map((id) => identityBySubject.get(id) ?? id).join('、') },
    { key: 'enabled', label: '状态', width: '13%', render: (row) => <StatusText status={row.enabled ? 'Active' : 'Disabled'} /> },
    { key: 'createdAt', label: '创建时间', width: '15%', render: (row) => formatDate(row.createdAt) },
  ];

  function reloadAll() { notifications.reload(); groups.reload(); policies.reload(); }

  function startCreateGroup() {
    setError(null); setGroupDraft({ name: '', members: activeMembers.slice(0, 1).map((item) => item.subjectId) }); setCreateGroupOpen(true);
  }

  function startCreatePolicy() {
    setError(null);
    setPolicyDraft({ name: '', minimumSeverity: 'Warning', autoCreateWorkOrder: true, stages: enabledGroups[0] ? [{ responderGroupId: enabledGroups[0].id, afterMinutes: 0 }] : [] });
    setCreatePolicyOpen(true);
  }

  function toggleMember(subjectId: string) {
    setGroupDraft((current) => ({ ...current, members: current.members.includes(subjectId) ? current.members.filter((id) => id !== subjectId) : [...current.members, subjectId] }));
  }

  function updateStage(index: number, patch: Partial<PolicyStageDraft>) {
    setPolicyDraft((current) => ({ ...current, stages: current.stages.map((stage, stageIndex) => stageIndex === index ? { ...stage, ...patch } : stage) }));
  }

  function addStage() {
    setPolicyDraft((current) => {
      if (current.stages.length >= 3) return current;
      const nextGroup = enabledGroups.find((group) => !current.stages.some((stage) => stage.responderGroupId === group.id));
      const defaults = [0, 10, 30];
      return { ...current, stages: [...current.stages, { responderGroupId: nextGroup?.id ?? '', afterMinutes: defaults[current.stages.length] ?? 30 }] };
    });
  }

  async function createGroup() {
    if (!groupDraft.name.trim() || groupDraft.members.length === 0) { setError('请填写响应组名称并至少选择一名值班成员。'); return; }
    setSubmitting(true); setError(null);
    try {
      await platform.api.request('/api/v1/incident-operations/responder-groups', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, name: groupDraft.name.trim(), memberSubjectIds: groupDraft.members }),
      });
      setCreateGroupOpen(false); groups.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '响应组创建失败'); }
    finally { setSubmitting(false); }
  }

  async function createPolicy() {
    const issue = validatePolicyStages(policyDraft.stages);
    if (!policyDraft.name.trim() || issue) { setError(issue ?? '请填写策略名称。'); return; }
    setSubmitting(true); setError(null);
    try {
      await platform.api.request('/api/v1/incident-operations/policies', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({
          tenantId, name: policyDraft.name.trim(), minimumSeverity: policyDraft.minimumSeverity,
          autoCreateWorkOrder: policyDraft.autoCreateWorkOrder,
          stages: policyDraft.stages.map((stage, index) => ({ level: index + 1, ...stage })),
        }),
      });
      setCreatePolicyOpen(false); policies.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '升级策略创建失败'); }
    finally { setSubmitting(false); }
  }

  async function markRead(notification: NotificationRow) {
    if (notification.readAt) { setSelected(notification); return; }
    setSubmitting(true); setError(null);
    try {
      const updated = await platform.api.request<NotificationRow>(`/api/v1/incident-operations/notifications/${encodeURIComponent(notification.id)}/read`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId }),
      });
      setSelected(updated); notifications.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '通知标记失败'); }
    finally { setSubmitting(false); }
  }

  async function disableSelected() {
    if (!selected || tab === 'inbox') return;
    setSubmitting(true); setError(null);
    try {
      const resource = tab === 'policies' ? 'policies' : 'responder-groups';
      await platform.api.request(`/api/v1/incident-operations/${resource}/${encodeURIComponent(String(selected.id))}/disable`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tenantId, expectedRevision: selected.revision }),
      });
      setSelected(null); reloadAll();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '停用失败'); }
    finally { setSubmitting(false); }
  }

  const loading = tab === 'inbox' ? notifications.loading : tab === 'policies' ? policies.loading : groups.loading;
  const loadError = tab === 'inbox' ? notifications.error : tab === 'policies' ? policies.error : groups.error;
  return <>
    <PageHeader title="通知策略" description="通知记录、值班响应组和告警升级配置" actions={<><Button variant="secondary" onClick={reloadAll}><RefreshCw />刷新</Button>{tab === 'groups' ? <Button disabled={!platform.can('operations.configure', 'responder-group')} onClick={startCreateGroup}><Plus />新增响应组</Button> : null}{tab === 'policies' ? <Button disabled={enabledGroups.length === 0 || !platform.can('operations.configure', 'escalation-policy')} onClick={startCreatePolicy}><Plus />新增策略</Button> : null}</>} />
    <section className="summary-grid summary-grid--four"><MetricCard label="未读通知" value={unread} tone={unread ? 'warning' : 'healthy'} icon={<BellRing />} /><MetricCard label="启用策略" value={enabledPolicyCount} /><MetricCard label="响应组" value={enabledGroupCount} icon={<UsersRound />} /><MetricCard label="通知通道" value="站内" note="当前已验证渠道" tone="info" /></section>
    <p className="page-note">当前通知渠道：站内；机器通知使用开放集成中的 Webhook。</p>
    <div className="section-tabs section-tabs--spaced"><button data-active={tab === 'inbox'} onClick={() => { setTab('inbox'); setSearch(''); }}>通知记录</button><button data-active={tab === 'policies'} onClick={() => { setTab('policies'); setSearch(''); }}>升级策略</button><button data-active={tab === 'groups'} onClick={() => { setTab('groups'); setSearch(''); }}>响应组</button></div>
    <TableToolbar search={search} onSearch={setSearch} placeholder={tab === 'inbox' ? '搜索通知标题或内容' : tab === 'policies' ? '搜索策略或告警级别' : '搜索响应组或值班成员'} />
    <LoadingTable loading={loading} error={loadError}><DataTable rows={rows} columns={columns} onRowClick={(row) => tab === 'inbox' ? void markRead(row as NotificationRow) : setSelected(row)} empty={tab === 'inbox' ? '暂无站内通知' : tab === 'policies' ? '暂无升级策略，请先创建响应组' : '暂无响应组'} /></LoadingTable>

    <Modal open={createGroupOpen} title="新增响应组" description="响应组只接受当前组织中已启用的成员。" onClose={() => setCreateGroupOpen(false)} footer={<><Button variant="secondary" onClick={() => setCreateGroupOpen(false)}>取消</Button><Button disabled={submitting || !groupDraft.name.trim() || groupDraft.members.length === 0} onClick={() => void createGroup()}><UsersRound />创建响应组</Button></>}>
      <SubmitForm onSubmit={createGroup}><FormField label="响应组名称" wide><input autoFocus value={groupDraft.name} onChange={(event) => setGroupDraft({ ...groupDraft, name: event.target.value })} placeholder="例如：IDC 一线值班" /></FormField><FormField label="值班成员" wide hint="至少选择一人；成员变化需要创建新组或后续版本化调整。"><div className="member-choice-list">{activeMembers.map((member) => <label key={member.subjectId}><input type="checkbox" checked={groupDraft.members.includes(member.subjectId)} onChange={() => toggleMember(member.subjectId)} /><span><strong>{identityBySubject.get(member.subjectId) ?? member.subjectId}</strong><small>{member.subjectId}</small></span></label>)}</div></FormField></SubmitForm>
      {activeMembers.length === 0 ? <Notice tone="warning">当前组织没有启用成员，请先到“组织与权限”添加成员。</Notice> : null}{error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>

    <Modal open={createPolicyOpen} title="新增告警升级策略" description="第一级立即通知；后续阶段按告警首次发生时间累计计算。" onClose={() => setCreatePolicyOpen(false)} wide footer={<><Button variant="secondary" onClick={() => setCreatePolicyOpen(false)}>取消</Button><Button disabled={submitting || !policyDraft.name.trim()} onClick={() => void createPolicy()}>创建策略</Button></>}>
      <SubmitForm onSubmit={createPolicy}><FormField label="策略名称"><input autoFocus value={policyDraft.name} onChange={(event) => setPolicyDraft({ ...policyDraft, name: event.target.value })} placeholder="例如：严重告警 30 分钟升级" /></FormField><FormField label="最低告警级别"><select value={policyDraft.minimumSeverity} onChange={(event) => setPolicyDraft({ ...policyDraft, minimumSeverity: event.target.value })}><option value="Critical">严重</option><option value="Warning">警告及以上</option><option value="Info">全部告警</option></select></FormField><FormField label="自动创建工单" wide><select value={policyDraft.autoCreateWorkOrder ? 'yes' : 'no'} onChange={(event) => setPolicyDraft({ ...policyDraft, autoCreateWorkOrder: event.target.value === 'yes' })}><option value="yes">开启（推荐）</option><option value="no">关闭，仅通知</option></select></FormField><div className="form-divider form-field--wide">升级阶段</div>{policyDraft.stages.map((stage, index) => <div className="escalation-stage" key={index}><span>{index + 1}</span><FormField label="响应组"><select value={stage.responderGroupId} onChange={(event) => updateStage(index, { responderGroupId: event.target.value })}><option value="">请选择响应组</option>{enabledGroups.map((group) => <option key={group.id} value={group.id}>{group.name}</option>)}</select></FormField><FormField label="累计延时（分钟）"><input type="number" min={index === 0 ? 0 : 1} max="1440" disabled={index === 0} value={stage.afterMinutes} onChange={(event) => updateStage(index, { afterMinutes: Number(event.target.value) })} /></FormField>{index > 0 ? <Button type="button" variant="ghost" size="icon" aria-label={`删除第 ${index + 1} 级`} onClick={() => setPolicyDraft((current) => ({ ...current, stages: current.stages.filter((_, stageIndex) => stageIndex !== index) }))}>×</Button> : null}</div>)}{policyDraft.stages.length < 3 ? <Button type="button" variant="secondary" disabled={enabledGroups.length <= policyDraft.stages.length} onClick={addStage}><Plus />增加一级</Button> : null}</SubmitForm>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>

    <Modal open={Boolean(selected)} title={String(selected?.title ?? selected?.name ?? '详情')} description={tab === 'inbox' ? String(selected?.body ?? '') : String(selected?.id ?? '')} onClose={() => setSelected(null)} wide footer={tab !== 'inbox' && selected?.enabled ? <ConfirmAction title={`停用${tab === 'policies' ? '升级策略' : '响应组'}`} description={tab === 'policies' ? '停用后，新告警不会再使用该升级策略。' : '停用后，新升级阶段不能再选择该响应组。'} confirmation={`确认停用“${String(selected.name ?? selected.id)}”？`} confirmLabel="确认停用" pendingLabel="停用中…" disabled={submitting} onConfirm={disableSelected}>停用{tab === 'policies' ? '策略' : '响应组'}</ConfirmAction> : undefined}>
      {selected ? tab === 'inbox' ? <dl className="definition-grid"><div><dt>阅读状态</dt><dd><StatusText status={selected.readAt ? 'Read' : 'Unread'} /></dd></div><div><dt>升级阶段</dt><dd>第 {formatValue(selected.stage)} 级</dd></div><div><dt>送达时间</dt><dd>{formatDate(selected.createdAt)}</dd></div><div><dt>阅读时间</dt><dd>{formatDate(selected.readAt)}</dd></div><div><dt>告警 ID</dt><dd className="mono-value">{formatValue(selected.alarmId)}</dd></div><div><dt>事件 ID</dt><dd className="mono-value">{formatValue(selected.incidentId)}</dd></div></dl> : tab === 'groups' ? <dl className="definition-grid"><div><dt>状态</dt><dd><StatusText status={selected.enabled ? 'Active' : 'Disabled'} /></dd></div><div><dt>值班成员</dt><dd>{(selected.memberSubjectIds as string[]).map((id) => identityBySubject.get(id) ?? id).join('、')}</dd></div><div><dt>创建时间</dt><dd>{formatDate(selected.createdAt)}</dd></div><div><dt>版本</dt><dd>{formatValue(selected.revision)}</dd></div></dl> : <div className="detail-stack"><dl className="definition-grid"><div><dt>状态</dt><dd><StatusText status={selected.enabled ? 'Active' : 'Disabled'} /></dd></div><div><dt>最低级别</dt><dd><StatusText status={selected.minimumSeverity} /></dd></div><div><dt>自动工单</dt><dd>{selected.autoCreateWorkOrder ? '开启' : '关闭'}</dd></div><div><dt>升级级数</dt><dd>{(selected.stages as PolicyRow['stages']).length} 级</dd></div></dl><section className="policy-path">{(selected.stages as PolicyRow['stages']).map((stage) => <article key={stage.level}><span>{stage.level}</span><div><strong>{groupById.get(stage.responderGroupId)?.name ?? '响应组已停用'}</strong><small>{stage.afterMinutes === 0 ? '立即通知' : `发生后 ${stage.afterMinutes} 分钟`}</small></div></article>)}</section></div> : null}
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
  </>;
}

function policyPath(policy: PolicyRow, groupById: Map<string, GroupRow>) {
  return policy.stages.map((stage) => `${stage.afterMinutes === 0 ? '立即' : `${stage.afterMinutes} 分钟`} → ${groupById.get(stage.responderGroupId)?.name ?? '已移除响应组'}`).join('；');
}
