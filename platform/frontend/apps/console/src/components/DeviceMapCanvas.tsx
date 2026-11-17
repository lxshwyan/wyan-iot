import { useEffect, useMemo, useRef, useState } from 'react';
import { Map as LibreMap, Marker, NavigationControl, LngLatBounds, setWorkerUrl, type GeoJSONSource } from 'maplibre-gl';
import workerUrl from 'maplibre-gl/dist/maplibre-gl-worker.mjs?worker&url';
import 'maplibre-gl/dist/maplibre-gl.css';
import { Button } from '@iot-platform/ui';
import type { DataRow } from '../app/PlatformContext';
import { Notice } from './ProductUI';
import { mapFeatures } from './map-data';
import type { MapOverlay } from './map-overlays';
import type { SelectedPlace } from './PlaceSearch';

setWorkerUrl(workerUrl);

export function DeviceMapCanvas({ rows, styleUrl, onPick, onCoordinatePick, selection, overlay }: {
  rows: DataRow[]; styleUrl: string; onPick?: (id: string) => void;
  onCoordinatePick?: (longitude: number, latitude: number) => void;
  selection?: SelectedPlace | null; overlay?: MapOverlay;
}) {
  const container = useRef<HTMLDivElement>(null);
  const map = useRef<LibreMap | null>(null);
  const callbacks = useRef({ onPick, onCoordinatePick });
  callbacks.current = { onPick, onCoordinatePick };
  const data = useMemo(() => mapFeatures(rows), [rows]);
  const overlayRef = useRef(overlay); overlayRef.current = overlay;
  const latest = useRef(data); latest.current = data;
  const fitted = useRef(false);
  const [ready, setReady] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    if (!container.current) return;
    setReady(false); setError(null); fitted.current = false;
    let instance: LibreMap;
    let active = true;
    try {
      const initial = latest.current.features;
      const bounds = initial.length ? initial.reduce((value, feature) => value.extend(feature.geometry.coordinates as [number, number]), new LngLatBounds()) : undefined;
      instance = new LibreMap({ container: container.current, style: styleUrl, center: [105, 35], zoom: 3, ...(bounds ? { bounds, fitBoundsOptions: { padding: 70, maxZoom: 15 } } : {}), maxPitch: 0, dragRotate: false, touchPitch: false, attributionControl: { compact: false } });
      fitted.current = Boolean(bounds);
      map.current = instance;
      instance.touchZoomRotate.disableRotation();
      instance.addControl(new NavigationControl({ visualizePitch: false, showCompass: false }), 'top-right');
    } catch {
      setError('浏览器无法创建地图，请启用 WebGL 或使用下方设备位置表。');
      return;
    }
    const timeout = window.setTimeout(() => { if (active && !instance.isStyleLoaded()) setError('地图连接超时，请重试或切换地图服务。设备位置表仍可使用。'); }, 20_000);
    instance.on('error', () => { if (active) setError('地图资源加载失败，请检查网络或地图服务地址。'); });
    instance.on('load', () => {
      if (!active) return;
      window.clearTimeout(timeout);
      instance.addSource('devices', { type: 'geojson', data: latest.current, cluster: true, clusterRadius: 45, clusterMaxZoom: 15 });
      instance.addLayer({ id: 'device-clusters', type: 'circle', source: 'devices', filter: ['has', 'point_count'], paint: { 'circle-color': '#0052d9', 'circle-radius': ['step', ['get', 'point_count'], 18, 100, 24, 1000, 30], 'circle-stroke-color': '#ffffff', 'circle-stroke-width': 2 } });
      instance.addLayer({ id: 'device-cluster-count', type: 'symbol', source: 'devices', filter: ['has', 'point_count'], layout: { 'text-field': '{point_count_abbreviated}', 'text-size': 12, 'text-font': ['Noto Sans Regular'] }, paint: { 'text-color': '#ffffff' } });
      instance.addLayer({ id: 'device-points', type: 'circle', source: 'devices', filter: ['!', ['has', 'point_count']], paint: { 'circle-radius': 7, 'circle-stroke-width': 2, 'circle-stroke-color': '#ffffff', 'circle-color': ['case', ['==', ['get', 'status'], 'Stale'], '#8b6914', ['==', ['get', 'connectivity'], 'Online'], '#00875a', ['==', ['get', 'connectivity'], 'Offline'], '#c9353f', '#0052d9'] } });
      instance.addSource('map-overlay', { type: 'geojson', data: overlayRef.current ?? { type: 'FeatureCollection', features: [] } });
      instance.addLayer({ id: 'overlay-fill', type: 'fill', source: 'map-overlay', filter: ['==', ['geometry-type'], 'Polygon'], paint: { 'fill-color': '#6d63d8', 'fill-opacity': .12 } });
      instance.addLayer({ id: 'overlay-line', type: 'line', source: 'map-overlay', paint: { 'line-color': '#6d63d8', 'line-width': 3 } });
      setReady(true); setError(null);
    });
    instance.on('click', async (event) => {
      if (callbacks.current.onCoordinatePick) { callbacks.current.onCoordinatePick(Number(event.lngLat.lng.toFixed(6)), Number(event.lngLat.lat.toFixed(6))); return; }
      if (!instance.getLayer('device-points')) return;
      const features = instance.queryRenderedFeatures(event.point, { layers: ['device-points', 'device-clusters'] });
      const first = features[0];
      if (first?.properties?.cluster_id !== undefined && first.geometry.type === 'Point') {
        try {
          const zoom = await (instance.getSource('devices') as GeoJSONSource).getClusterExpansionZoom(Number(first.properties.cluster_id));
          if (active) instance.easeTo({ center: first.geometry.coordinates as [number, number], zoom, duration: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 0 : 300 });
        } catch { if (active) setError('设备聚合未完成，请稍后重试。'); }
      } else if (first?.properties?.deviceId) callbacks.current.onPick?.(String(first.properties.deviceId));
    });
    const observer = new ResizeObserver(() => instance.resize()); observer.observe(container.current);
    return () => { active = false; window.clearTimeout(timeout); observer.disconnect(); instance.remove(); map.current = null; };
  }, [styleUrl, attempt]);

  function fit() {
    if (!map.current) return;
    const bounds = new LngLatBounds();
    data.features.forEach((feature) => bounds.extend(feature.geometry.coordinates as [number, number]));
    for (const feature of overlay?.features ?? []) { const coordinates = feature.geometry.type === 'Polygon' ? feature.geometry.coordinates.flat() : feature.geometry.coordinates; coordinates.forEach(coordinate => bounds.extend(coordinate as [number, number])); }
    if (bounds.isEmpty()) return;
    map.current.fitBounds(bounds, { padding: 70, maxZoom: 15, duration: 0 });
  }
  useEffect(() => {
    if (!ready || !map.current) return;
    (map.current.getSource('devices') as GeoJSONSource | undefined)?.setData(data);
    if (!fitted.current && data.features.length) { fit(); fitted.current = true; }
    // Only initial/first nonempty data fits automatically; live updates preserve the user's viewport.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [data, ready]);
  useEffect(() => {
    if (!ready || !map.current || !selection) return;
    const marker = new Marker({ color: '#c9353f' }).setLngLat([selection.longitude, selection.latitude]).addTo(map.current);
    marker.getElement().setAttribute('aria-label', '待保存的位置');
    map.current.easeTo({ center: [selection.longitude, selection.latitude], zoom: Math.max(15, map.current.getZoom()), duration: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 0 : 300 });
    return () => { marker.remove(); };
  }, [ready, selection]);
  useEffect(() => { if (ready && map.current) (map.current.getSource('map-overlay') as GeoJSONSource | undefined)?.setData(overlay ?? { type: 'FeatureCollection', features: [] }); if (ready && !data.features.length && overlay?.features.some(feature => feature.geometry.type === 'Polygon')) fit(); }, [ready, overlay]);
  return <div className="device-map" data-picking={Boolean(onCoordinatePick)}>
    <div ref={container} className="device-map__canvas" role="region" aria-label="设备二维地图，可使用下方位置表访问设备" />
    <div className="device-map__tools"><Button size="small" variant="secondary" disabled={!ready || !data.features.length && !overlay?.features.length} onClick={fit}>{overlay?.features.some(feature => feature.geometry.type === 'Polygon') ? '适配围栏范围' : overlay?.features.length ? '查看全部轨迹' : '查看全部位置'}</Button></div>
    {error ? <div className="device-map__notice"><Notice tone="danger">{error}<Button size="small" variant="secondary" onClick={() => setAttempt((value) => value + 1)}>重新加载地图</Button></Notice></div> : !ready ? <div className="device-map__loading" role="status">正在加载地图…</div> : null}
  </div>;
}
