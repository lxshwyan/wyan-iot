import type { DataRow } from '../app/PlatformContext';
import { profilePoints } from './ProfileCapabilities';
import { SearchableSelect } from './SearchableSelect';
import { FormField } from './ProductUI';

export function DashboardBindingEditor({ title, type, configuration, devices, profiles, onTitle, onChange }: {
  title: string; type: string; configuration: Record<string, unknown>;
  devices: DataRow[]; profiles: DataRow[];
  onTitle: (title: string) => void; onChange: (configuration: Record<string, unknown>) => void;
}) {
  const device = devices.find((item) => item.id === configuration.deviceId);
  const points = profilePoints(profiles.find((item) => item.id === device?.productProfileId))
    .filter((point) => type !== 'telemetry-trend' || ['Integer', 'Decimal'].includes(String(point.dataType)));
  return <div className="dashboard-widget-binding">
    <FormField label="组件标题"><input maxLength={128} value={title} onChange={(event) => onTitle(event.target.value)} /></FormField>
    <SearchableSelect label="绑定设备" value={String(configuration.deviceId ?? '')} onChange={(value) => onChange({ ...configuration, deviceId: value, pointId: '' })} options={devices.map((item) => ({ value: String(item.id), label: String(item.name), description: String(item.externalId) }))} />
    {type !== 'device-control' ? <SearchableSelect label="绑定点位" value={String(configuration.pointId ?? '')} onChange={(value) => onChange({ ...configuration, pointId: value })} options={points.map((point) => ({ value: point.pointId, label: point.name, description: `${point.pointId}${point.unit ? ' · ' + point.unit : ''}` }))} /> : null}
    <label className="schema-checkbox"><input type="checkbox" checked={configuration.deviceAlias === 'primary'} onChange={event => {
      const next = { ...configuration }; if (event.target.checked) next.deviceAlias = 'primary'; else delete next.deviceAlias; onChange(next);
    }} /><span>跟随查看时选择的设备</span></label>
    {type === 'telemetry-trend' ? <FormField label="趋势范围"><select value={String(configuration.timePreset ?? '24h')} onChange={(event) => onChange({ ...configuration, timePreset: event.target.value })}><option value="1h">最近 1 小时</option><option value="6h">最近 6 小时</option><option value="24h">最近 24 小时</option><option value="7d">最近 7 天</option></select></FormField> : null}
  </div>;
}
