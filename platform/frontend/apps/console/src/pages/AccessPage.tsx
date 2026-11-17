import { useMemo, useState } from 'react';
import { Plus, ShieldMinus, UserRoundCog } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import {
  ConfirmAction,
  DataTable,
  FormField,
  LoadingTable,
  Modal,
  Notice,
  PageHeader,
  StatusText,
  SubmitForm,
  TableToolbar,
  formatDate,
  formatValue,
  useFilteredRows,
  type TableColumn,
} from '../components/ProductUI';

type Tab = 'members' | 'grants';

interface IdentityEntry extends DataRow {
  subjectId: string;
  displayName: string;
  firstSeenAt: string;
  lastSeenAt: string;
}

interface AccessAction extends DataRow {
  action: string;
  name: string;
  category: string;
  description: string;
  resourceTypes: string[];
}

interface AccessResourceType extends DataRow {
  resourceType: string;
  name: string;
  supportsSpecificResources: boolean;
}

interface AccessResource extends DataRow {
  resourceType: string;
  id: string;
  name: string;
  description?: string | null;
}

interface AccessCatalog extends DataRow {
  actions: AccessAction[];
  resourceTypes: AccessResourceType[];
  resources: AccessResource[];
}

interface MemberRow extends DataRow {
  subjectId: string;
  role: string;
  active: boolean;
  createdAt: string;
  displayName: string;
}

const emptyCatalog: AccessCatalog = { actions: [], resourceTypes: [], resources: [] };

export function AccessPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const [tab, setTab] = useState<Tab>('members');
  const [search, setSearch] = useState('');
  const [createOpen, setCreateOpen] = useState(false);
  const [selected, setSelected] = useState<DataRow | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [memberDraft, setMemberDraft] = useState({ subjectId: '', role: 'Viewer', active: true });
  const [grantDraft, setGrantDraft] = useState({ subjectId: '', resourceType: '*', resourceId: '', action: '', effect: 'Allow' });
  const members = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/members`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const grants = useApiQuery<DataRow[]>((signal) => platform.api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/grants`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const identities = useApiQuery<IdentityEntry[]>((signal) => platform.api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/identity-directory?limit=100`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const catalogQuery = useApiQuery<AccessCatalog>((signal) => platform.api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/access-catalog`, { signal }), [platform.api, tenantId], Boolean(tenantId));
  const catalog = catalogQuery.data ?? emptyCatalog;
  const identityBySubject = useMemo(() => new Map((identities.data ?? []).map((item) => [item.subjectId, item])), [identities.data]);
  const actionByCode = useMemo(() => new Map(catalog.actions.map((item) => [item.action, item])), [catalog.actions]);
  const resourceTypeByCode = useMemo(() => new Map(catalog.resourceTypes.map((item) => [item.resourceType, item])), [catalog.resourceTypes]);
  const resourceByKey = useMemo(() => new Map(catalog.resources.map((item) => [`${item.resourceType}:${item.id}`, item])), [catalog.resources]);
  const memberRows = useMemo(() => (members.data ?? []).map<MemberRow>((row) => ({
    ...row,
    subjectId: String(row.subjectId),
    role: String(row.role),
    active: Boolean(row.active),
    createdAt: String(row.createdAt),
    displayName: identityBySubject.get(String(row.subjectId))?.displayName ?? String(row.subjectId),
  })), [identityBySubject, members.data]);
  const grantRows = useMemo(() => (grants.data ?? []).map((row) => {
    const subjectId = String(row.subjectId);
    const action = actionByCode.get(String(row.action));
    const resourceType = String(row.resourceType);
    const resourceId = row.resourceId ? String(row.resourceId) : '';
    const resource = resourceId ? resourceByKey.get(`${resourceType}:${resourceId}`) : undefined;
    return {
      ...row,
      displayName: identityBySubject.get(subjectId)?.displayName ?? subjectId,
      actionName: action?.name ?? String(row.action),
      scopeName: resourceType === '*'
        ? '全部相关资源'
        : resource?.name ?? `${resourceTypeByCode.get(resourceType)?.name ?? resourceType}${resourceId ? '（已移除）' : ' · 全部'}`,
    };
  }), [actionByCode, grants.data, identityBySubject, resourceByKey, resourceTypeByCode]);
  const source = tab === 'members' ? members : grants;
  const sourceRows: DataRow[] = tab === 'members' ? memberRows : grantRows;
  const rows = useFilteredRows<DataRow>(sourceRows, search, tab === 'members'
    ? ['displayName', 'subjectId', 'role', 'active']
    : ['displayName', 'subjectId', 'actionName', 'scopeName', 'effect']);
  const availableIdentities = (identities.data ?? []).filter((item) =>
    !memberRows.some((member) => String(member.subjectId) === item.subjectId));
  const selectedAction = actionByCode.get(grantDraft.action) ?? catalog.actions[0];
  const allowedResourceTypes = (selectedAction?.resourceTypes ?? [])
    .map((type) => resourceTypeByCode.get(type))
    .filter((item): item is AccessResourceType => Boolean(item));
  const selectedResourceType = resourceTypeByCode.get(grantDraft.resourceType);
  const selectableResources = catalog.resources.filter((item) => item.resourceType === grantDraft.resourceType);
  const columns: readonly TableColumn[] = tab === 'members' ? [
    { key: 'displayName', label: '成员', width: '38%', render: (row) => <span className="primary-cell"><strong>{formatValue(row.displayName)}</strong><small>{formatValue(row.subjectId)}</small></span> },
    { key: 'role', label: '角色', width: '20%', render: (row) => roleLabel(String(row.role)) },
    { key: 'active', label: '状态', width: '16%', render: (row) => <StatusText status={row.active ? 'Active' : 'Disabled'} /> },
    { key: 'createdAt', label: '加入时间', width: '24%', render: (row) => formatDate(row.createdAt) },
  ] : [
    { key: 'displayName', label: '成员', width: '24%' },
    { key: 'effect', label: '效果', width: '10%', render: (row) => <StatusText status={row.effect === 'Allow' ? 'Allowed' : 'Denied'} /> },
    { key: 'actionName', label: '权限', width: '22%' },
    { key: 'scopeName', label: '资源范围', width: '42%' },
  ];

  async function saveMember() {
    if (!memberDraft.subjectId) { setError('请选择账号。'); return; }
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/members/${encodeURIComponent(memberDraft.subjectId)}`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ role: memberDraft.role, active: memberDraft.active }) });
      setCreateOpen(false); members.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '成员保存失败'); }
    finally { setSubmitting(false); }
  }

  async function createGrant() {
    const action = grantDraft.action || catalog.actions[0]?.action || '';
    if (!grantDraft.subjectId || !action) { setError('请选择成员和权限。'); return; }
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/grants`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ...grantDraft, action, resourceId: grantDraft.resourceId || null }) });
      setCreateOpen(false); grants.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '授权创建失败'); }
    finally { setSubmitting(false); }
  }

  async function removeGrant() {
    if (!selected) return;
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/grants/${encodeURIComponent(String(selected.id))}`, { method: 'DELETE' });
      setSelected(null); grants.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '授权撤销失败'); }
    finally { setSubmitting(false); }
  }

  function editMember(row: DataRow) {
    setMemberDraft({ subjectId: String(row.subjectId), role: String(row.role), active: Boolean(row.active) });
    setError(null);
    setCreateOpen(true);
  }

  function startCreate() {
    setError(null);
    if (tab === 'members') {
      setMemberDraft({ subjectId: availableIdentities[0]?.subjectId ?? '', role: 'Viewer', active: true });
    } else {
      setGrantDraft({
        subjectId: String(memberRows.find((row) => row.active)?.subjectId ?? ''),
        resourceType: '*',
        resourceId: '',
        action: catalog.actions[0]?.action ?? '',
        effect: 'Allow',
      });
    }
    setCreateOpen(true);
  }

  function changeAction(action: string) {
    setGrantDraft((current) => ({ ...current, action, resourceType: '*', resourceId: '' }));
  }

  function changeResourceType(resourceType: string) {
    setGrantDraft((current) => ({ ...current, resourceType, resourceId: '' }));
  }

  const editingMember = memberRows.some((row) => row.subjectId === memberDraft.subjectId);

  return <>
    <PageHeader title="组织与权限" description="成员角色与资源范围" actions={<Button onClick={startCreate}><Plus />{tab === 'members' ? '添加成员' : '新增授权'}</Button>} />
    <Notice>账号来自已登录身份目录；权限动作和资源范围由平台校验。</Notice>
    <div className="section-tabs section-tabs--spaced"><button data-active={tab === 'members'} onClick={() => setTab('members')}>成员与角色</button><button data-active={tab === 'grants'} onClick={() => setTab('grants')}>资源授权</button></div>
    <TableToolbar search={search} onSearch={setSearch} placeholder="搜索成员、角色、权限或资源" />
    <LoadingTable loading={source.loading || identities.loading || catalogQuery.loading} error={source.error ?? identities.error ?? catalogQuery.error}><DataTable rows={rows} columns={columns} onRowClick={tab === 'members' ? editMember : setSelected} empty={tab === 'members' ? '暂无组织成员' : '暂无资源级授权'} /></LoadingTable>

    <Modal open={createOpen && tab === 'members'} title={editingMember ? '编辑组织成员' : '添加组织成员'} description="从已登录平台的账号中选择成员。" onClose={() => setCreateOpen(false)} footer={<><Button variant="secondary" onClick={() => setCreateOpen(false)}>取消</Button><Button disabled={submitting || !memberDraft.subjectId} onClick={() => void saveMember()}><UserRoundCog />保存成员</Button></>}>
      <SubmitForm onSubmit={saveMember}><FormField label="账号" wide>{editingMember ? <select disabled value={memberDraft.subjectId}><option value={memberDraft.subjectId}>{identityLabel(identityBySubject.get(memberDraft.subjectId), memberDraft.subjectId)}</option></select> : <select autoFocus value={memberDraft.subjectId} onChange={(event) => setMemberDraft({ ...memberDraft, subjectId: event.target.value })}><option value="">请选择账号</option>{availableIdentities.map((item) => <option key={item.subjectId} value={item.subjectId}>{identityLabel(item, item.subjectId)}</option>)}</select>}</FormField><FormField label="组织角色"><select value={memberDraft.role} onChange={(event) => setMemberDraft({ ...memberDraft, role: event.target.value })}><option value="Owner">所有者</option><option value="Administrator">管理员</option><option value="Operator">操作员</option><option value="Viewer">只读用户</option></select></FormField><FormField label="账号状态"><select value={memberDraft.active ? 'active' : 'disabled'} onChange={(event) => setMemberDraft({ ...memberDraft, active: event.target.value === 'active' })}><option value="active">启用</option><option value="disabled">停用</option></select></FormField></SubmitForm>
      {!editingMember && availableIdentities.length === 0 ? <Notice>暂无可添加账号。账号首次登录平台后会进入候选目录。</Notice> : null}
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
    <Modal open={createOpen && tab === 'grants'} title="新增资源授权" description="拒绝规则优先于允许规则。" onClose={() => setCreateOpen(false)} footer={<><Button variant="secondary" onClick={() => setCreateOpen(false)}>取消</Button><Button disabled={submitting || !grantDraft.subjectId || !selectedAction} onClick={() => void createGrant()}>创建授权</Button></>}>
      <SubmitForm onSubmit={createGrant}><FormField label="成员"><select value={grantDraft.subjectId} onChange={(event) => setGrantDraft({ ...grantDraft, subjectId: event.target.value })}><option value="">请选择成员</option>{memberRows.filter((row) => row.active).map((row) => <option key={row.subjectId} value={row.subjectId}>{row.displayName} · {roleLabel(row.role)}</option>)}</select></FormField><FormField label="效果"><select value={grantDraft.effect} onChange={(event) => setGrantDraft({ ...grantDraft, effect: event.target.value })}><option value="Allow">允许</option><option value="Deny">拒绝</option></select></FormField><FormField label="权限" wide {...(selectedAction?.description ? { hint: selectedAction.description } : {})}><select value={selectedAction?.action ?? ''} onChange={(event) => changeAction(event.target.value)}>{groupActions(catalog.actions).map(([category, actions]) => <optgroup key={category} label={category}>{actions.map((action) => <option key={action.action} value={action.action}>{action.name}</option>)}</optgroup>)}</select></FormField><FormField label="资源类型"><select value={grantDraft.resourceType} onChange={(event) => changeResourceType(event.target.value)}><option value="*">全部相关资源</option>{allowedResourceTypes.map((item) => <option key={item.resourceType} value={item.resourceType}>{item.name}</option>)}</select></FormField>{grantDraft.resourceType !== '*' && selectedResourceType?.supportsSpecificResources ? <FormField label="资源范围"><select value={grantDraft.resourceId} onChange={(event) => setGrantDraft({ ...grantDraft, resourceId: event.target.value })}><option value="">全部{selectedResourceType.name}</option>{selectableResources.map((item) => <option key={item.id} value={item.id}>{item.name}{item.description ? ` · ${item.description}` : ''}</option>)}</select></FormField> : null}</SubmitForm>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
    <Modal open={Boolean(selected)} title="资源授权详情" description={selected ? String(selected.actionName ?? selected.action) : ''} onClose={() => setSelected(null)} footer={<ConfirmAction title="撤销资源授权" description="撤销后，该成员将立即失去此资源范围内的权限。" confirmation={`${formatValue(selected?.displayName)} · ${formatValue(selected?.actionName)} · ${formatValue(selected?.scopeName)}`} confirmLabel="确认撤销" pendingLabel="撤销中…" disabled={submitting} onConfirm={removeGrant}><ShieldMinus />撤销授权</ConfirmAction>}><dl className="definition-grid"><div><dt>成员</dt><dd>{formatValue(selected?.displayName)}</dd></div><div><dt>效果</dt><dd>{selected ? <StatusText status={selected.effect === 'Allow' ? 'Allowed' : 'Denied'} /> : null}</dd></div><div><dt>权限</dt><dd>{formatValue(selected?.actionName)}</dd></div><div><dt>资源范围</dt><dd>{formatValue(selected?.scopeName)}</dd></div><div><dt>创建时间</dt><dd>{formatDate(selected?.createdAt)}</dd></div></dl><details className="developer-details"><summary>开发者信息</summary><dl className="definition-grid"><div><dt>主体标识</dt><dd className="mono-value">{formatValue(selected?.subjectId)}</dd></div><div><dt>动作代码</dt><dd className="mono-value">{formatValue(selected?.action)}</dd></div><div><dt>资源类型</dt><dd className="mono-value">{formatValue(selected?.resourceType)}</dd></div><div><dt>资源标识</dt><dd className="mono-value">{formatValue(selected?.resourceId)}</dd></div></dl></details>{error ? <Notice tone="danger">{error}</Notice> : null}</Modal>
  </>;
}

function identityLabel(identity: IdentityEntry | undefined, subjectId: string) {
  if (!identity || identity.displayName === subjectId) return subjectId;
  return `${identity.displayName} · ${subjectId}`;
}

function roleLabel(role: string) {
  return ({ Owner: '所有者', Administrator: '管理员', Operator: '操作员', Viewer: '只读用户' } as Record<string, string>)[role] ?? role;
}

function groupActions(actions: AccessAction[]): [string, AccessAction[]][] {
  const groups = new Map<string, AccessAction[]>();
  for (const action of actions) groups.set(action.category, [...(groups.get(action.category) ?? []), action]);
  return [...groups.entries()];
}
