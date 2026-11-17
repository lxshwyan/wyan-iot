import { useEffect, useState } from 'react';
import { MapPin, Satellite } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { profilePoints } from './ProfileCapabilities';
import { ConfirmAction, FormField, LoadingTable, Notice } from './ProductUI';
import { PlaceSearch, type SelectedPlace } from './PlaceSearch';
import { SearchableSelect } from './SearchableSelect';

export function DeviceLocationEditor({ deviceId, picked, onPreview, onMapPicking, onSaved, onClose }: {
  deviceId: string; picked?: SelectedPlace | null; onPreview?: (point: SelectedPlace | null) => void;
  onMapPicking?: (enabled: boolean) => void; onSaved: () => void; onClose: () => void;
}) {
  const platform = usePlatform();
  const query = useApiQuery(async (signal) => {
    const [saved, device] = await Promise.all([
      platform.api.request<{ location: DataRow | null }>(`/api/v1/map/devices/${deviceId}?tenantId=${platform.tenantId}`, { signal }),
      platform.api.request<DataRow>(`/api/v1/devices/${deviceId}?tenantId=${platform.tenantId}`, { signal }),
    ]);
    const profile = await platform.api.request<DataRow>(`/api/v1/products/${String(device.productProfileId)}?tenantId=${platform.tenantId}`, { signal });
    return { ...saved, device, profile };
  }, [platform.api, platform.tenantId, deviceId]);
  const [draft, setDraft] = useState({ source: 'Fixed', longitude: null as number | null, latitude: null as number | null, label: '', longitudePointId: '', latitudePointId: '', maximumAgeSeconds: 300 });
  const [revision, setRevision] = useState(0); const [saving, setSaving] = useState(false); const [error, setError] = useState<string | null>(null);
  const canEdit = platform.can('devices.write', 'device') && Boolean(query.data) && query.data?.device.lifecycleStatus !== 'Decommissioned';
  useEffect(() => {
    if (!query.data) return;
    const row = query.data.location;
    const longitude = typeof row?.longitude === 'number' ? row.longitude : null;
    const latitude = typeof row?.latitude === 'number' ? row.latitude : null;
    const points = profilePoints(query.data.profile);
    const pointFor = (kind: 'longitude' | 'latitude') => {
      const matches = points.filter((point) => ['Decimal', 'Integer'].includes(String(point.dataType)) && (point.pointId.toLowerCase().split(/[._]/).at(-1) === kind || point.name.includes(kind === 'longitude' ? '经度' : '纬度')));
      return matches.length === 1 ? matches[0]!.pointId : '';
    };
    setDraft({ source: String(row?.source ?? 'Fixed'), longitude, latitude, label: String(row?.label ?? ''), longitudePointId: String(row?.longitudePointId ?? pointFor('longitude')), latitudePointId: String(row?.latitudePointId ?? pointFor('latitude')), maximumAgeSeconds: Number(row?.maximumAgeSeconds ?? 300) });
    setRevision(Number(row?.revision ?? 0));
    onPreview?.(longitude !== null && latitude !== null ? { longitude, latitude, name: String(row?.label ?? '') } : null);
    // The saved record initializes this device only; later map choices remain the user's draft.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [query.data]);
  useEffect(() => { if (picked) setDraft((current) => ({ ...current, source: 'Fixed', longitude: picked.longitude, latitude: picked.latitude, label: picked.name ?? '' })); }, [picked]);
  useEffect(() => { onMapPicking?.(canEdit && draft.source === 'Fixed'); return () => onMapPicking?.(false); }, [draft.source, canEdit, onMapPicking]);
  const points = profilePoints(query.data?.profile).filter((point) => ['Integer', 'Decimal'].includes(String(point.dataType)));
  const hasPoint = draft.longitude !== null && draft.latitude !== null;
  function choosePoint(point: SelectedPlace) {
    setDraft((current) => ({ ...current, source: 'Fixed', longitude: point.longitude, latitude: point.latitude, label: point.name ?? '' }));
    onPreview?.(point);
  }
  async function save() {
    setError(null); setSaving(true);
    try {
      if (draft.source === 'Fixed' && !hasPoint) throw new Error('请搜索地点或点击地图选点。');
      await platform.api.request(`/api/v1/map/devices/${deviceId}?tenantId=${platform.tenantId}`, { method: 'PUT', body: JSON.stringify({ ...draft, longitude: draft.source === 'Fixed' ? draft.longitude : null, latitude: draft.source === 'Fixed' ? draft.latitude : null, expectedRevision: revision }) });
      onSaved(); onClose();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '保存位置失败'); }
    finally { setSaving(false); }
  }
  async function remove() {
    setSaving(true); setError(null);
    try { await platform.api.request(`/api/v1/map/devices/${deviceId}?tenantId=${platform.tenantId}&expectedRevision=${revision}`, { method: 'DELETE' }); onSaved(); onClose(); }
    catch (reason) { setError(reason instanceof Error ? reason.message : '移除位置失败'); throw reason; }
    finally { setSaving(false); }
  }
  return <section className="location-editor">
    <header><strong>{String(query.data?.device.name ?? '设备位置')}</strong><a href={`#/devices?deviceId=${encodeURIComponent(deviceId)}`}>设备详情</a><Button variant="secondary" size="small" onClick={onClose}>关闭</Button></header>
    <LoadingTable loading={query.loading} error={query.error} onRetry={query.reload}>
      {error ? <Notice tone="danger">{error}</Notice> : null}
      <div className="location-source" role="group" aria-label="位置来源"><button type="button" aria-pressed={draft.source === 'Fixed'} disabled={!canEdit || saving} onClick={() => { setDraft({ ...draft, source: 'Fixed' }); if (hasPoint) onPreview?.({ longitude: draft.longitude!, latitude: draft.latitude!, name: draft.label }); }}><MapPin />地图选点</button><button type="button" aria-pressed={draft.source === 'Telemetry'} disabled={!canEdit || saving} onClick={() => { setDraft({ ...draft, source: 'Telemetry' }); onPreview?.(null); }}><Satellite />设备上报</button></div>
      {draft.source === 'Fixed' ? <>
        <PlaceSearch disabled={!canEdit || saving} onSelect={choosePoint} />
        {hasPoint ? <div className="location-selection"><MapPin /><span><strong>{draft.label || '已在地图选定'}</strong>{picked?.address ? <small>{picked.address}</small> : null}</span></div> : <div className="location-selection location-selection--empty"><MapPin /><span>在地图上选择安装位置</span></div>}
        {hasPoint ? <FormField label="位置名称"><input maxLength={500} disabled={!canEdit || saving} value={draft.label} onChange={(event) => setDraft({ ...draft, label: event.target.value })} placeholder="例如：1 号楼东门" /></FormField> : null}
      </> : <>
        {(['longitudePointId', 'latitudePointId'] as const).map((key) => <SearchableSelect key={key} label={key === 'longitudePointId' ? '经度属性' : '纬度属性'} disabled={!canEdit || saving} value={draft[key]} onChange={(value) => setDraft({ ...draft, [key]: value })} options={points.map((point) => ({ value: point.pointId, label: point.name, keywords: point.pointId }))} placeholder="选择设备属性" />)}
        <FormField label="位置有效期"><select disabled={!canEdit || saving} value={draft.maximumAgeSeconds} onChange={(event) => setDraft({ ...draft, maximumAgeSeconds: Number(event.target.value) })}>{[...new Set([60, 300, 900, 3600, 86400, draft.maximumAgeSeconds])].sort((a, b) => a - b).map((seconds) => <option key={seconds} value={seconds}>{seconds >= 86400 ? `${seconds / 86400} 天` : seconds >= 3600 ? `${seconds / 3600} 小时` : `${seconds / 60} 分钟`}</option>)}</select></FormField>
      </>}
      <div className="location-editor__actions"><Button disabled={!canEdit || saving || draft.source === 'Fixed' && !hasPoint || draft.source === 'Telemetry' && (!draft.longitudePointId || !draft.latitudePointId)} onClick={() => void save()}>{saving ? '保存中…' : '保存位置'}</Button>{revision > 0 ? <ConfirmAction title="移除设备位置" description="设备与历史数据会保留。" confirmation="确认从地图移除该设备的位置配置？" confirmLabel="移除位置" disabled={!canEdit || saving} onConfirm={remove}>移除位置</ConfirmAction> : null}</div>
    </LoadingTable>
  </section>;
}
