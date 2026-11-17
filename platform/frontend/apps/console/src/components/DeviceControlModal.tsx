import { useEffect, useMemo, useState } from 'react';
import { Play, RotateCcw } from 'lucide-react';
import { Button, Card } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { FormField, Modal, Notice, StatusText, SubmitForm, formatDate, formatValue } from './ProductUI';
import { SchemaForm, createSchemaDefaults, validateSchemaValue, type JsonObject } from './SchemaForm';
import {
  commandRiskLabel,
  isHighRiskFunction,
  profileFunctions,
} from './ProfileCapabilities';

const terminalStatuses = new Set(['Succeeded', 'Rejected', 'Failed', 'TimedOut', 'Expired', 'Cancelled']);

export function DeviceControlModal({ device, profile, onClose, onCompleted }: {
  device: DataRow | null;
  profile: DataRow | null;
  onClose: () => void;
  onCompleted?: () => void;
}) {
  const platform = usePlatform();
  const functions = useMemo(() => profileFunctions(profile), [profile]);
  const [commandType, setCommandType] = useState('');
  const [parameters, setParameters] = useState<JsonObject>({});
  const [confirmed, setConfirmed] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [result, setResult] = useState<DataRow | null>(null);
  const [error, setError] = useState<string | null>(null);
  const selectedFunction = functions.find((item) => item.functionId === commandType) ?? functions[0] ?? null;
  const highRisk = isHighRiskFunction(selectedFunction);
  const running = Boolean(result && !terminalStatuses.has(String(result.status)));

  useEffect(() => {
    const first = functions[0]?.functionId ?? '';
    setCommandType(first);
    setResult(null);
    setError(null);
    setConfirmed(false);
  }, [device?.id, profile?.id]);

  useEffect(() => {
    setParameters(createSchemaDefaults(selectedFunction?.inputSchema));
    setConfirmed(false);
    setResult(null);
    setError(null);
  }, [commandType, selectedFunction?.inputSchema]);

  useEffect(() => {
    if (!device || !result || terminalStatuses.has(String(result.status))) return undefined;
    let disposed = false;
    const timer = window.setTimeout(async () => {
      try {
        const updated = await platform.api.request<DataRow>(`/api/v1/commands/${encodeURIComponent(String(result.id))}?tenantId=${encodeURIComponent(platform.tenantId)}`);
        if (disposed) return;
        setResult(updated);
        if (terminalStatuses.has(String(updated.status))) onCompleted?.();
      } catch (reason) {
        if (!disposed) setError(reason instanceof Error ? reason.message : '控制结果查询失败');
      }
    }, 1_000);
    return () => { disposed = true; window.clearTimeout(timer); };
  }, [device, onCompleted, platform.api, platform.tenantId, result]);

  async function submit() {
    if (!device || !selectedFunction || (highRisk && !confirmed)) return;
    const validationErrors = validateSchemaValue(selectedFunction.inputSchema, parameters);
    if (validationErrors.length) {
      setError(validationErrors.join(' '));
      return;
    }
    setSubmitting(true);
    setError(null);
    try {
      const submitted = await platform.api.request<DataRow>('/api/v1/commands/', {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          'Idempotency-Key': `console-device-${crypto.randomUUID()}`,
          ...(highRisk ? { 'X-Control-Confirmation': selectedFunction.functionId } : {}),
        },
        body: JSON.stringify({
          tenantId: platform.tenantId,
          deviceId: device.id,
          commandType: selectedFunction.functionId,
          parameters,
        }),
      });
      setResult(submitted);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '控制功能提交失败');
    } finally {
      setSubmitting(false);
    }
  }

  function reset() {
    setParameters(createSchemaDefaults(selectedFunction?.inputSchema));
    setConfirmed(false);
    setResult(null);
    setError(null);
  }

  return (
    <Modal
      open={Boolean(device)}
      title={device ? `${String(device.name)} · 设备控制` : '设备控制'}
      description={device ? `${String(device.externalId)} · 功能由产品物模型提供` : ''}
      onClose={onClose}
      wide
      footer={<>
        <Button variant="secondary" onClick={onClose}>关闭</Button>
        {result && terminalStatuses.has(String(result.status)) ? <Button variant="secondary" onClick={reset}><RotateCcw />再次执行</Button> : null}
        <Button onClick={() => void submit()} disabled={submitting || running || !selectedFunction || (highRisk && !confirmed)}>
          <Play />{submitting ? '提交中' : running ? '执行中' : selectedFunction ? `执行${selectedFunction.name}` : '无可用功能'}
        </Button>
      </>}
    >
      {functions.length ? <div className="detail-stack">
        <SubmitForm onSubmit={submit}>
          <FormField label="控制功能" wide={functions.length === 1}>
            <select value={selectedFunction?.functionId ?? ''} onChange={(event) => setCommandType(event.target.value)} disabled={running}>
              {functions.map((item) => <option key={item.functionId} value={item.functionId}>{item.name} · {item.functionId}</option>)}
            </select>
          </FormField>
          {selectedFunction ? <FormField label="执行策略" wide>
            <div className="control-policy">
              <span data-risk={String(selectedFunction.riskLevel).toLocaleLowerCase()}>{commandRiskLabel(selectedFunction.riskLevel)}</span>
              <small>{successCriterionLabel(selectedFunction.successCriterion)} · 超时 {formatValue(selectedFunction.timeoutMilliseconds)} ms</small>
            </div>
          </FormField> : null}
          <div className="form-field--wide">
            <SchemaForm
              key={selectedFunction?.functionId}
              schemaText={selectedFunction?.inputSchema}
              value={parameters}
              onChange={setParameters}
              emptyText="该控制功能无需参数。"
            />
          </div>
          {selectedFunction?.readbackExpression ? <div className="form-field--wide control-readback"><span>成功确认</span><code>{String(selectedFunction.readbackExpression)}</code></div> : null}
          {highRisk ? <label className="confirmation-row form-field--wide control-confirmation"><input type="checkbox" checked={confirmed} disabled={running} onChange={(event) => setConfirmed(event.target.checked)} /><span>我确认对“{String(device?.name)}”执行“{selectedFunction?.name}”</span></label> : null}
        </SubmitForm>

        {result ? <Card title="执行回执" description={String(result.id)} actions={<StatusText status={result.status} />}>
          <dl className="definition-grid control-result-grid">
            <div><dt>执行状态</dt><dd><StatusText status={result.status} /></dd></div>
            <div><dt>结果码</dt><dd>{formatValue(result.resultCode)}</dd></div>
            <div><dt>结果说明</dt><dd>{formatValue(result.resultMessage)}</dd></div>
            <div><dt>尝试次数</dt><dd>{formatValue(result.attemptCount)} / {formatValue(result.maxAttempts)}</dd></div>
            <div><dt>关联 ID</dt><dd className="mono-value">{formatValue(result.correlationId)}</dd></div>
            <div><dt>完成时间</dt><dd>{formatDate(result.completedAt)}</dd></div>
          </dl>
          <pre className="json-viewer json-viewer--small">{JSON.stringify(result.output ?? {}, null, 2)}</pre>
        </Card> : null}
        {error ? <Notice tone="danger">{error}</Notice> : null}
      </div> : <Notice tone="warning">该设备绑定的产品物模型没有定义控制功能。</Notice>}
    </Modal>
  );
}

function successCriterionLabel(value: unknown): string {
  return ({ Accepted: '平台受理', DeviceAcknowledged: '设备确认', StateConfirmed: '状态回读确认' } as Record<string, string>)[String(value)] ?? formatValue(value);
}
