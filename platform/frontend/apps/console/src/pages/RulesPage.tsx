import { SearchableSelect } from '../components/SearchableSelect';
import { useMemo, useState } from 'react';
import { Plus, RotateCcw, Rocket, FlaskConical, Trash2 } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import {
  commandRiskLabel,
  isHighRiskFunction,
  numericProfilePoints,
  pointLabel,
  profileFunctions,
  profileForDevice,
  type ProfileFunctionDefinition,
  type ProfilePointDefinition,
} from '../components/ProfileCapabilities';
import { SchemaForm, createSchemaDefaults, validateSchemaValue, type JsonObject } from '../components/SchemaForm';
import {
  ConfirmAction, DataTable, EmptyState, FormField, LoadingTable, Modal, Notice, PageHeader, StatusText,
  SubmitForm, TableToolbar, formatDate, formatValue, useFilteredRows, type TableColumn,
} from '../components/ProductUI';

const searchKeys = ['name', 'alarmType', 'severity', 'status', 'condition'];

const emptyDraft = {
  name: '', sourceDeviceId: '', pointId: '', severity: 'Warning', operator: 'GreaterThan', threshold: '0',
  requiredSamples: '1', durationSeconds: '0', recoveryThreshold: '', maximumSampleGapSeconds: '300', matchMode: 'All', cooldownSeconds: '60', maximumTriggersPerHour: '20', linkageDeviceId: '', linkageCommandType: '',
};

export function RulesPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const query = useApiQuery<DataRow[]>(
    (signal) => platform.api.request(`/api/v1/rules/?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));
  const devices = useApiQuery<DataRow[]>(async (signal) => {
    return platform.api.requestAll<DataRow>(`/api/v1/devices/?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal });
  }, [platform.api, tenantId], Boolean(tenantId));
  const profiles = useApiQuery<DataRow[]>(async (signal) => {
    return platform.api.requestAll<DataRow>(`/api/v1/products/?tenantId=${encodeURIComponent(tenantId)}&limit=500`, { signal });
  }, [platform.api, tenantId], Boolean(tenantId));
  const [search, setSearch] = useState('');
  const [selected, setSelected] = useState<DataRow | null>(null);
  const [createOpen, setCreateOpen] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [draft, setDraft] = useState(emptyDraft);
  const [sourceRuleId, setSourceRuleId] = useState<string | null>(null);
  const [sourceAlarmType, setSourceAlarmType] = useState('');
  const [extraConditions, setExtraConditions] = useState<Array<{ pointId: string; operator: string; threshold: string }>>([]);
  const [previewOpen, setPreviewOpen] = useState(false);
  const [previewValues, setPreviewValues] = useState<Record<string, string>>({});
  const [previewResult, setPreviewResult] = useState<DataRow | null>(null);
  const [linkageParameters, setLinkageParameters] = useState<JsonObject>({});
  const [linkageConfirmed, setLinkageConfirmed] = useState(false);

  const profilesById = useMemo(() => new Map((profiles.data ?? []).map((profile) => [String(profile.id), profile])), [profiles.data]);
  const devicesById = useMemo(() => new Map((devices.data ?? []).map((device) => [String(device.id), device])), [devices.data]);
  const deviceNames = useMemo(() => new Map((devices.data ?? []).map((device) => [String(device.id), String(device.name)])), [devices.data]);
  const activeDevices = useMemo(() => (devices.data ?? []).filter((device) => device.lifecycleStatus === 'Active'), [devices.data]);
  const sourceDevices = useMemo(() => activeDevices.filter((device) => numericProfilePoints(profileForDevice(device, profilesById)).length > 0), [activeDevices, profilesById]);
  const selectedSourceDevice = devicesById.get(draft.sourceDeviceId) ?? null;
  const selectedSourceProfile = profileForDevice(selectedSourceDevice, profilesById);
  const sourcePoints = useMemo(() => numericProfilePoints(selectedSourceProfile), [selectedSourceProfile]);
  const selectedPoint = sourcePoints.find((point) => point.pointId === draft.pointId) ?? null;
  const selectedLinkageDevice = devicesById.get(draft.linkageDeviceId) ?? null;
  const selectedLinkageProfile = profileForDevice(selectedLinkageDevice, profilesById);
  const linkageCommands = useMemo(() => profileFunctions(selectedLinkageProfile), [selectedLinkageProfile]);
  const selectedLinkageCommand = linkageCommands.find((item) => item.functionId === draft.linkageCommandType) ?? null;
  const highRiskLinkage = isHighRiskFunction(selectedLinkageCommand);
  const pointNames = useMemo(() => {
    const values = new Map<string, string>();
    for (const device of devices.data ?? []) {
      for (const point of numericProfilePoints(profileForDevice(device, profilesById))) {
        values.set(`${String(device.id)}:${point.pointId}`, point.name);
      }
    }
    return values;
  }, [devices.data, profilesById]);
  const rows = useFilteredRows(query.data ?? [], search, searchKeys);
  const columns: readonly TableColumn[] = [
    { key: 'name', label: '规则名称', width: '21%' },
    { key: 'condition', label: '监测条件', width: '31%', render: (row) => conditionText(row.condition as DataRow, deviceNames, pointNames) },
    { key: 'severity', label: '级别', width: '10%', render: (row) => <StatusText status={row.severity} /> },
    { key: 'status', label: '状态', width: '10%', render: (row) => <StatusText status={row.status} /> },
    { key: 'version', label: '版本', width: '7%', render: (row) => `V${formatValue(row.version)}` },
    { key: 'createdAt', label: '创建时间', width: '21%', render: (row) => formatDate(row.createdAt) },
  ];

  async function create() {
    if ([draft.threshold, draft.requiredSamples, draft.durationSeconds, draft.maximumSampleGapSeconds, draft.cooldownSeconds, draft.maximumTriggersPerHour, ...extraConditions.map((item) => item.threshold)].some((value) => !value.trim() || !Number.isFinite(Number(value)))) { setError('请填写有效的阈值、时间和采样次数。'); return; }
    if (!selectedSourceDevice || !selectedPoint) {
      setError('请选择监测设备和数值点位。');
      return;
    }
    if (draft.linkageDeviceId && !selectedLinkageCommand) {
      setError('请选择所选联动设备支持的命令。');
      return;
    }
    if (selectedLinkageCommand) {
      const validationErrors = validateSchemaValue(selectedLinkageCommand.inputSchema, linkageParameters);
      if (validationErrors.length) {
        setError(validationErrors.join(' '));
        return;
      }
    }
    if (highRiskLinkage && !linkageConfirmed) return;
    setSubmitting(true); setError(null);
    try {
      const linkage = selectedLinkageCommand ? {
        deviceId: draft.linkageDeviceId,
        commandType: selectedLinkageCommand.functionId,
        parameters: linkageParameters,
        maximumDepth: 3,
      } : null;
      const created = await platform.api.request<DataRow>('/api/v1/rules/', {
        method: 'POST', headers: {
          'Content-Type': 'application/json',
          ...(highRiskLinkage && selectedLinkageCommand ? { 'X-Control-Confirmation': selectedLinkageCommand.functionId } : {}),
        }, body: JSON.stringify({
          tenantId,
          sourceRuleId,
          name: draft.name.trim(),
          alarmType: sourceAlarmType || `${selectedPoint.pointId}.threshold`,
          severity: draft.severity,
          condition: {
            deviceId: selectedSourceDevice.id,
            pointId: selectedPoint.pointId,
            operator: draft.operator,
            threshold: Number(draft.threshold),
            requiredSamples: Number(draft.requiredSamples),
            durationSeconds: Number(draft.durationSeconds),
            recoveryThreshold: draft.recoveryThreshold.trim() ? Number(draft.recoveryThreshold) : null,
            maximumSampleGapSeconds: Number(draft.maximumSampleGapSeconds), matchMode: draft.matchMode,
            additionalConditions: extraConditions.map((item) => ({ ...item, threshold: Number(item.threshold) })),
          },
          cooldownSeconds: Number(draft.cooldownSeconds),
          maximumTriggersPerHour: Number(draft.maximumTriggersPerHour),
          linkage,
        }),
      });
      setCreateOpen(false); setSelected(created); query.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '规则创建失败'); }
    finally { setSubmitting(false); }
  }

  async function transition(action: 'publish' | 'rollback' | 'deprecate') {
    if (!selected) return;
    setSubmitting(true); setError(null);
    try {
      const updated = await platform.api.request<DataRow>(`/api/v1/rules/${encodeURIComponent(String(selected.id))}/${action}?tenantId=${encodeURIComponent(tenantId)}`, { method: 'POST' });
      setSelected(updated); query.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '规则操作失败'); }
    finally { setSubmitting(false); }
  }

  function selectSourceDevice(deviceId: string) {
    const device = devicesById.get(deviceId) ?? null;
    const firstPoint = numericProfilePoints(profileForDevice(device, profilesById))[0] ?? null;
    setExtraConditions([]);
    setDraft((current) => ({ ...current, sourceDeviceId: deviceId, pointId: firstPoint?.pointId ?? '', threshold: defaultThreshold(firstPoint) }));
    setError(null);
  }

  function selectSourcePoint(point: ProfilePointDefinition | null) {
    setDraft((current) => ({ ...current, pointId: point?.pointId ?? '', threshold: defaultThreshold(point) }));
    setError(null);
  }

  function selectLinkageDevice(deviceId: string) {
    const device = devicesById.get(deviceId) ?? null;
    const firstCommand = profileFunctions(profileForDevice(device, profilesById))[0] ?? null;
    setDraft((current) => ({ ...current, linkageDeviceId: deviceId, linkageCommandType: firstCommand?.functionId ?? '' }));
    setLinkageParameters(createSchemaDefaults(firstCommand?.inputSchema));
    setLinkageConfirmed(false);
    setError(null);
  }

  function selectLinkageCommand(item: ProfileFunctionDefinition | null) {
    setDraft((current) => ({ ...current, linkageCommandType: item?.functionId ?? '' }));
    setLinkageParameters(createSchemaDefaults(item?.inputSchema));
    setLinkageConfirmed(false);
    setError(null);
  }

  function openCreate() {
    setSourceRuleId(null); setSourceAlarmType('');
    const sourceDevice = sourceDevices[0] ?? null;
    const point = numericProfilePoints(profileForDevice(sourceDevice, profilesById))[0] ?? null;
    setDraft({ ...emptyDraft, sourceDeviceId: String(sourceDevice?.id ?? ''), pointId: point?.pointId ?? '', threshold: defaultThreshold(point) });
    setExtraConditions([]);
    setLinkageParameters({});
    setLinkageConfirmed(false);
    setError(null);
    setCreateOpen(true);
  }

  function openPreview() {
    if (!selected) return;
    const condition = selected.condition as DataRow;
    const clauses = (condition.additionalConditions as DataRow[] | undefined) ?? [];
    setPreviewValues(Object.fromEntries([condition, ...clauses].map((item) => [String(item.pointId), String(item.threshold)])));
    setPreviewResult(null); setError(null); setPreviewOpen(true);
  }
  function editRule() {
    if (!selected) return;
    const condition = selected.condition as DataRow;
    const linkage = selected.linkage as DataRow | null;
    setSourceRuleId(String(selected.id)); setSourceAlarmType(String(selected.alarmType));
    setDraft({ name: String(selected.name), sourceDeviceId: String(condition.deviceId), pointId: String(condition.pointId), severity: String(selected.severity), operator: String(condition.operator), threshold: String(condition.threshold), requiredSamples: String(condition.requiredSamples ?? 1), durationSeconds: String(condition.durationSeconds ?? 0), recoveryThreshold: condition.recoveryThreshold == null ? '' : String(condition.recoveryThreshold), maximumSampleGapSeconds: String(condition.maximumSampleGapSeconds ?? 300), matchMode: String(condition.matchMode ?? 'All'), cooldownSeconds: String(selected.cooldownSeconds), maximumTriggersPerHour: String(selected.maximumTriggersPerHour), linkageDeviceId: String(linkage?.deviceId ?? ''), linkageCommandType: String(linkage?.commandType ?? '') });
    setExtraConditions(((condition.additionalConditions as DataRow[] | undefined) ?? []).map((item) => ({ pointId: String(item.pointId), operator: String(item.operator), threshold: String(item.threshold) })));
    setLinkageParameters((linkage?.parameters as JsonObject | undefined) ?? {}); setLinkageConfirmed(false); setError(null); setSelected(null); setCreateOpen(true);
  }
  async function preview() {
    if (!selected || Object.values(previewValues).some((value) => !value.trim() || !Number.isFinite(Number(value)))) return;
    setSubmitting(true); setError(null); setPreviewResult(null);
    try { setPreviewResult(await platform.api.request(`/api/v1/rules/${String(selected.id)}/preview?tenantId=${encodeURIComponent(tenantId)}`, { method: 'POST', body: JSON.stringify({ values: Object.fromEntries(Object.entries(previewValues).map(([key, value]) => [key, Number(value)])) }) })); }
    catch (reason) { setError(reason instanceof Error ? reason.message : '试算失败'); }
    finally { setSubmitting(false); }
  }

  return <>
    <PageHeader title="自动化规则" description="设备数据触发告警、控制与防循环保护" actions={<Button onClick={openCreate} disabled={!sourceDevices.length}><Plus />新建规则</Button>} />
    <TableToolbar search={search} onSearch={setSearch} placeholder="搜索规则、级别或状态" />
    <LoadingTable loading={query.loading || devices.loading || profiles.loading} error={query.error ?? devices.error ?? profiles.error}><DataTable rows={rows} columns={columns} onRowClick={setSelected} empty="暂无自动化规则" /></LoadingTable>
    {!profiles.loading && !sourceDevices.length ? <Notice tone="warning">当前没有包含数值点位的活动设备，请先发布产品模型并接入设备。</Notice> : null}

    <Modal open={createOpen} title={sourceRuleId ? '编辑为新版本' : '新建规则'} description={sourceRuleId ? '保存为草稿；发布后接替该规则的现有版本。' : ''} onClose={() => setCreateOpen(false)} wide footer={<><Button variant="secondary" onClick={() => setCreateOpen(false)}>取消</Button><Button onClick={() => void create()} disabled={submitting || !draft.name.trim() || !selectedPoint || (highRiskLinkage && !linkageConfirmed)}>创建草稿</Button></>}>
      <SubmitForm onSubmit={create}>
        <FormField label="规则名称"><input required value={draft.name} onChange={(event) => setDraft({ ...draft, name: event.target.value })} placeholder="例如：机柜温度过高" /></FormField>
        <FormField label="告警级别"><select value={draft.severity} onChange={(event) => setDraft({ ...draft, severity: event.target.value })}><option value="Info">提示</option><option value="Warning">警告</option><option value="Critical">严重</option></select></FormField>
        <fieldset className="workflow-fieldset form-field--wide"><legend>触发条件</legend><div className="form-grid">
        <SearchableSelect label="监测设备" value={draft.sourceDeviceId} onChange={selectSourceDevice} options={sourceDevices.map((device) => ({ value: String(device.id), label: String(device.name), description: String(device.externalId) }))} />
        <SearchableSelect label="监测点位" value={draft.pointId} onChange={(value) => selectSourcePoint(sourcePoints.find((point) => point.pointId === value) ?? null)} options={sourcePoints.map((point) => ({ value: point.pointId, label: point.name, description: pointLabel(point) }))} />
        <FormField label="比较方式"><select value={draft.operator} onChange={(event) => setDraft({ ...draft, operator: event.target.value, recoveryThreshold: ['Equal', 'NotEqual'].includes(event.target.value) ? '' : draft.recoveryThreshold })}><option value="GreaterThan">大于</option><option value="GreaterThanOrEqual">大于等于</option><option value="LessThan">小于</option><option value="LessThanOrEqual">小于等于</option><option value="Equal">等于</option><option value="NotEqual">不等于</option></select></FormField>
        <FormField label={`阈值${selectedPoint?.unit ? `（${selectedPoint.unit}）` : ''}`} {...(selectedPoint?.minimum != null || selectedPoint?.maximum != null ? { hint: `模型范围 ${selectedPoint.minimum ?? '不限'} 至 ${selectedPoint.maximum ?? '不限'}` } : {})}><input type="number" step={selectedPoint?.dataType === 'Integer' ? 1 : 'any'} min={selectedPoint?.minimum ?? undefined} max={selectedPoint?.maximum ?? undefined} value={draft.threshold} onChange={(event) => setDraft({ ...draft, threshold: event.target.value })} /></FormField>
        {extraConditions.length > 0 ? <FormField label="条件关系"><select value={draft.matchMode} onChange={(event) => setDraft({ ...draft, matchMode: event.target.value })}><option value="All">全部满足（且）</option><option value="Any">任一满足（或）</option></select></FormField> : null}
        <div className="form-field--wide rule-conditions"><div className="section-heading-row">{extraConditions.length > 0 ? <strong>附加条件（同次上报）</strong> : <span />}<Button variant="secondary" size="small" disabled={extraConditions.length >= 7 || !sourcePoints.length} onClick={() => setExtraConditions((current) => [...current, { pointId: sourcePoints[0]?.pointId ?? '', operator: 'GreaterThan', threshold: '0' }])}><Plus />添加条件</Button></div>
          {extraConditions.map((item, index) => <div className="rule-condition-row" key={index}>
            <select aria-label={`附加条件 ${index + 1} 点位`} value={item.pointId} onChange={(event) => setExtraConditions((current) => current.map((value, position) => position === index ? { ...value, pointId: event.target.value } : value))}>{sourcePoints.map((point) => <option key={point.pointId} value={point.pointId}>{point.name}</option>)}</select>
            <select aria-label={`附加条件 ${index + 1} 比较`} value={item.operator} onChange={(event) => setExtraConditions((current) => current.map((value, position) => position === index ? { ...value, operator: event.target.value } : value))}>{Object.entries({ GreaterThan: '大于', GreaterThanOrEqual: '大于等于', LessThan: '小于', LessThanOrEqual: '小于等于', Equal: '等于', NotEqual: '不等于' }).map(([key, label]) => <option value={key} key={key}>{label}</option>)}</select>
            <input aria-label={`附加条件 ${index + 1} 阈值`} type="number" step="any" value={item.threshold} onChange={(event) => setExtraConditions((current) => current.map((value, position) => position === index ? { ...value, threshold: event.target.value } : value))} />
            <Button variant="ghost" size="icon" aria-label={`移除附加条件 ${index + 1}`} onClick={() => setExtraConditions((current) => current.filter((_, position) => position !== index))}><Trash2 /></Button>
          </div>)}
        </div>
        </div></fieldset>
        <details className="workflow-advanced form-field--wide"><summary>触发与恢复策略</summary><div className="form-grid">
        <FormField label="连续样本" hint="连续达到条件后触发，默认 1 次"><input type="number" min="1" max="10000" value={draft.requiredSamples} onChange={(event) => setDraft({ ...draft, requiredSamples: event.target.value })} /></FormField>
        <FormField label="持续时间（秒）"><input type="number" min="0" max="86400" step="1" value={draft.durationSeconds} onChange={(event) => setDraft({ ...draft, durationSeconds: event.target.value })} /></FormField>
        <FormField label="恢复阈值" hint="留空时按触发条件的反向边界恢复"><input type="number" step="any" disabled={['Equal', 'NotEqual'].includes(draft.operator)} value={draft.recoveryThreshold} onChange={(event) => setDraft({ ...draft, recoveryThreshold: event.target.value })} placeholder="可选" /></FormField>
        <FormField label="允许的采样间隔（秒）"><input type="number" min="1" max="86400" step="1" value={draft.maximumSampleGapSeconds} onChange={(event) => setDraft({ ...draft, maximumSampleGapSeconds: event.target.value })} /></FormField>
        <FormField label="冷却时间（秒）"><input type="number" min="0" max="86400" value={draft.cooldownSeconds} onChange={(event) => setDraft({ ...draft, cooldownSeconds: event.target.value })} /></FormField>
        <FormField label="每小时最多触发"><input type="number" min="1" max="100000" value={draft.maximumTriggersPerHour} onChange={(event) => setDraft({ ...draft, maximumTriggersPerHour: event.target.value })} /></FormField>
        </div></details>
        <fieldset className="workflow-fieldset form-field--wide"><legend>执行动作</legend><div className="form-grid">
        <SearchableSelect label="联动设备" value={draft.linkageDeviceId} onChange={selectLinkageDevice} options={[{ value: '', label: '不联动' }, ...activeDevices.filter((device) => profileFunctions(profileForDevice(device, profilesById)).length > 0).map((device) => ({ value: String(device.id), label: String(device.name), description: String(device.externalId) }))]} />
        <SearchableSelect label="联动功能" value={draft.linkageCommandType} disabled={!draft.linkageDeviceId} onChange={(value) => selectLinkageCommand(linkageCommands.find((item) => item.functionId === value) ?? null)} options={linkageCommands.map((item) => ({ value: item.functionId, label: item.name, description: item.functionId }))} />
        {selectedLinkageCommand ? <FormField label="执行策略" wide><div className="control-policy"><span data-risk={String(selectedLinkageCommand.riskLevel).toLocaleLowerCase()}>{commandRiskLabel(selectedLinkageCommand.riskLevel)}</span><small>命令参数由 {String(selectedLinkageProfile?.name)} V{String(selectedLinkageProfile?.version)} 提供</small></div></FormField> : null}
        {selectedLinkageCommand ? <div className="form-field--wide"><SchemaForm key={selectedLinkageCommand.functionId} schemaText={selectedLinkageCommand.inputSchema} value={linkageParameters} onChange={setLinkageParameters} emptyText="该联动功能无需参数。" /></div> : null}
        {highRiskLinkage ? <label className="confirmation-row form-field--wide control-confirmation"><input type="checkbox" checked={linkageConfirmed} onChange={(event) => setLinkageConfirmed(event.target.checked)} /><span>我确认规则触发时自动执行“{selectedLinkageCommand?.name}”</span></label> : null}
        </div></fieldset>
      </SubmitForm>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>

    <Modal open={Boolean(selected) && !previewOpen} title={String(selected?.name ?? '')} description={`${String(selected?.alarmType ?? '')} · V${String(selected?.version ?? '')}`} onClose={() => setSelected(null)} wide footer={<><Button variant="secondary" onClick={editRule}>编辑为新版本</Button><Button variant="secondary" onClick={openPreview}><FlaskConical />试算条件</Button>{selected?.status === 'Draft' ? <Button onClick={() => void transition('publish')} disabled={submitting}><Rocket />发布规则</Button> : null}{selected?.status === 'Published' ? <ConfirmAction title="停用规则" description="停用后不再触发新告警和联动，已有告警与记录保留。" confirmation={`确认停用“${String(selected.name)}”？`} confirmLabel="确认停用" disabled={submitting} onConfirm={() => transition('deprecate')}>停用规则</ConfirmAction> : null}{selected?.status === 'Deprecated' ? <Button variant="secondary" onClick={() => void transition('rollback')} disabled={submitting}><RotateCcw />恢复为新版本</Button> : null}</>}>
      {selected ? <dl className="definition-grid"><div><dt>状态</dt><dd><StatusText status={selected.status} /></dd></div><div><dt>级别</dt><dd>{formatValue(selected.severity)}</dd></div><div><dt>监测条件</dt><dd>{conditionText(selected.condition as DataRow, deviceNames, pointNames)}</dd></div><div><dt>持续时间</dt><dd>{formatValue((selected.condition as DataRow).durationSeconds ?? 0)} 秒</dd></div><div><dt>恢复阈值</dt><dd>{formatValue((selected.condition as DataRow).recoveryThreshold ?? '触发条件的反向边界')}</dd></div><div><dt>附加条件</dt><dd>{((selected.condition as DataRow).additionalConditions as DataRow[] | undefined)?.length ?? 0} 个 · {(selected.condition as DataRow).matchMode === 'Any' ? '任一满足' : '全部满足'}</dd></div><div><dt>冷却</dt><dd>{formatValue(selected.cooldownSeconds)} 秒</dd></div><div><dt>小时限频</dt><dd>{formatValue(selected.maximumTriggersPerHour)}</dd></div><div><dt>联动</dt><dd>{linkageText(selected.linkage as DataRow | undefined, deviceNames)}</dd></div></dl> : <EmptyState label="未选择规则" />}
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
    <Modal open={previewOpen} title="试算规则条件" onClose={() => setPreviewOpen(false)} footer={<><Button variant="secondary" onClick={() => setPreviewOpen(false)}>返回规则</Button><Button onClick={() => void preview()} disabled={submitting || Object.values(previewValues).some((value) => !value.trim() || !Number.isFinite(Number(value)))}>{submitting ? '试算中' : '试算'}</Button></>}>
      <div className="detail-stack"><Notice>仅计算条件，不产生告警或下发控制。</Notice><div className="form-grid">{Object.entries(previewValues).map(([key, value]) => <FormField label={pointNames.get(`${String((selected?.condition as DataRow | undefined)?.deviceId)}:${key}`) ?? key} key={key}><input type="number" step="any" value={value} onChange={(event) => setPreviewValues({ ...previewValues, [key]: event.target.value })} /></FormField>)}</div>
      {previewResult ? <Notice tone={previewResult.matches ? 'success' : 'info'}><strong>{previewResult.matches ? '条件满足' : previewResult.recovered ? '满足恢复条件' : '条件未满足，仍在恢复缓冲区'}</strong><div>实际触发还需连续 {String(previewResult.requiredSamples)} 次，持续 {String(previewResult.durationSeconds)} 秒。</div></Notice> : null}
      {error ? <Notice tone="danger">{error}</Notice> : null}</div>
    </Modal>

  </>;
}

function defaultThreshold(point: ProfilePointDefinition | null | undefined): string {
  if (typeof point?.minimum === 'number' && point.minimum > 0) return String(point.minimum);
  if (typeof point?.maximum === 'number' && point.maximum < 0) return String(point.maximum);
  return '0';
}

function conditionText(condition: DataRow | undefined, deviceNames: ReadonlyMap<string, string>, pointNames: ReadonlyMap<string, string>) {
  if (!condition) return '暂无';
  const symbols: Record<string, string> = { GreaterThan: '>', GreaterThanOrEqual: '≥', LessThan: '<', LessThanOrEqual: '≤', Equal: '=', NotEqual: '≠' };
  const deviceId = String(condition.deviceId ?? '');
  const pointId = String(condition.pointId ?? '');
  const device = deviceNames.get(deviceId) ?? (deviceId ? formatValue(deviceId) : '历史规则');
  const point = pointNames.get(`${deviceId}:${pointId}`) ?? formatValue(pointId);
  return `${device} · ${point} ${symbols[String(condition.operator)] ?? formatValue(condition.operator)} ${formatValue(condition.threshold)} · ${formatValue(condition.requiredSamples)} 次`;
}

function linkageText(linkage: DataRow | undefined, deviceNames: ReadonlyMap<string, string>) {
  if (!linkage) return '无';
  return `${deviceNames.get(String(linkage.deviceId)) ?? formatValue(linkage.deviceId)} · ${formatValue(linkage.commandType)}`;
}
