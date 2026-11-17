export interface MapOverlay { type: 'FeatureCollection'; features: Array<{ type: 'Feature'; properties: { kind: string }; geometry: { type: 'LineString'; coordinates: number[][] } | { type: 'Polygon'; coordinates: number[][][] } }>; }
export function circleOverlay(longitude: number, latitude: number, radiusMeters: number): MapOverlay {
  const radius = radiusMeters / 6371008.8; const lat = latitude * Math.PI / 180; const lng = longitude * Math.PI / 180;
  const ring = Array.from({ length: 65 }, (_, i) => { const bearing = i * Math.PI * 2 / 64; const y = Math.asin(Math.sin(lat) * Math.cos(radius) + Math.cos(lat) * Math.sin(radius) * Math.cos(bearing)); const x = lng + Math.atan2(Math.sin(bearing) * Math.sin(radius) * Math.cos(lat), Math.cos(radius) - Math.sin(lat) * Math.sin(y)); return [x * 180 / Math.PI, y * 180 / Math.PI]; });
  return { type: 'FeatureCollection', features: [{ type: 'Feature', properties: { kind: 'fence' }, geometry: { type: 'Polygon', coordinates: [ring] } }] };
}
export function trajectoryOverlay(rows: Array<{ longitude: number; latitude: number; observedAt: string; source: string }>, maximumGapSeconds: number): MapOverlay {
  const segments: number[][][] = []; let segment: number[][] = []; let previous = -Infinity;
  for (const row of rows) { const at = new Date(row.observedAt).getTime(); if (row.source === 'Fixed' || at - previous > maximumGapSeconds * 1000 || at < previous || segment.length > 0 && Math.abs(row.longitude - segment[segment.length - 1]![0]!) > 180) { if (segment.length > 1) segments.push(segment); segment = []; } segment.push([row.longitude, row.latitude]); previous = at; }
  if (segment.length > 1) segments.push(segment);
  return { type: 'FeatureCollection', features: segments.map(coordinates => ({ type: 'Feature', properties: { kind: 'track' }, geometry: { type: 'LineString', coordinates } })) };
}
