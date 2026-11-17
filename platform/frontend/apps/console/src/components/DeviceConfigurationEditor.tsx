import { DeviceParameterForm } from './DeviceParameterForm';
import { SearchableSelect } from './SearchableSelect';
import { useState } from 'react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { FormField, LoadingTable, Modal, Notice } from './ProductUI';
import { SchemaForm, createSchemaDefaults, validateSchemaValue, type JsonObject } from './SchemaForm';

export function DeviceConfigurationEditor({ device, profile, onClose, onSaved }: {
  device: DataRow; profile: DataRow; onClose: () => void; onSaved: (device: DataRow) => void;
}) {
  const platform = usePlatform();
  const profiles = useApiQuery<DataRow[]>((signal) => platform.api.requestAll(`/api/v1/products/?tenantId=${platform.tenantId}`, { signal }), [platform.api, platform.tenantId]);
  const [profileId, setProfileId] = useState(String(device.productProfileId));
  const [name, setName] = useState(String(device.name));
  const [transport, setTransport] = useState<JsonObject>(() => JSON.parse(String(device.transportConfig ?? '{}')) as JsonObject);
  const [configuration, setConfiguration] = useState<JsonObject>(() => JSON.parse(String(device.deviceConfig ?? '{}')) as JsonObject);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const target = profiles.data?.find((item) => item.id === profileId) ?? (profileId === profile.id ? profile : null);
  function selectProfile(next: string) {
    setProfileId(next);
    const model = profiles.data?.find((item) => item.id === next);
    if (next === device.productProfileId) {
      setTransport(JSON.parse(String(device.transportConfig ?? '{}')) as JsonObject);
      setConfiguration(JSON.parse(String(device.deviceConfig ?? '{}')) as JsonObject);
    } else { setTransport(createSchemaDefaults(model?.transportConfigSchema)); setConfiguration(createSchemaDefaults(model?.deviceConfigSchema)); }
  }
  async function save() {
    setSaving(true); setError(null);
    try {
      if (!target || !name.trim()) throw new Error('请填写设备名称并选择产品版本。');
      const issues = [...validateSchemaValue(target.transportConfigSchema, transport), ...validateSchemaValue(target.deviceConfigSchema, configuration)];
      if (issues.length) throw new Error(issues.join(' '));
      const saved = await platform.api.request<DataRow>(`/api/v1/devices/${String(device.id)}/configuration?tenantId=${platform.tenantId}`, { method: 'PUT', body: JSON.stringify({ expectedRevision: device.revision, productProfileId: profileId, name: name.trim(), transportConfig: JSON.stringify(transport), deviceConfig: JSON.stringify(configuration) }) });
      onSaved(saved); onClose();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '保存设备配置失败'); }
    finally { setSaving(false); }
  }
  return <Modal open title="编辑设备配置" description="" wide onClose={onClose} footer={<><Button variant="secondary" disabled={saving} onClick={onClose}>取消</Button><Button disabled={saving || !target || !name.trim() || !platform.can('devices.write', 'device')} onClick={() => void save()}>{saving ? '保存中…' : '保存配置'}</Button></>}>
    {error ? <Notice tone="danger">{error}</Notice> : null}
    <FormField label="设备名称"><input maxLength={128} value={name} onChange={(event) => setName(event.target.value)} /></FormField>
    <LoadingTable loading={profiles.loading} error={profiles.error} onRetry={profiles.reload}>
      <SearchableSelect label="产品与物模型版本" value={profileId} onChange={selectProfile} options={[{ value: String(profile.id), label: `${String(profile.name)} · V${String(profile.version)}（当前）` }, ...(profiles.data ?? []).filter((item) => item.status === 'Published' && item.id !== profile.id).map((item) => ({ value: String(item.id), label: `${String(item.name)} · V${String(item.version)}` }))]} />
      {profileId !== device.productProfileId ? <Notice>已切换到新版本的配置表单，请核对现场连接参数。保存时一起更新产品绑定与配置。</Notice> : null}
      <section className="schema-config-section"><header><strong>传输连接</strong></header><SchemaForm schemaText={target?.transportConfigSchema} value={transport} onChange={setTransport} emptyText="该产品不需要额外传输配置。" /></section>
      <section className="schema-config-section"><header><strong>设备参数</strong></header><DeviceParameterForm profile={target} value={configuration} onChange={setConfiguration} emptyText="该产品不需要额外设备配置。" /></section>
    </LoadingTable>
  </Modal>;
}
