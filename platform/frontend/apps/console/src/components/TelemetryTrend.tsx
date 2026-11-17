import { useId, useMemo, useState } from 'react';
import { Card } from '@iot-platform/ui';
import type { DataRow } from '../app/PlatformContext';
import { EmptyState, formatDate } from './ProductUI';
import { nearestTrendIndex, reduceTrend, trendSamples } from './telemetry-trend';

interface Point { pointId: string; name: string; unit?: string | null; }
const number = (value: number) => new Intl.NumberFormat('zh-CN', { maximumFractionDigits: 3 }).format(value);

export function TelemetryTrend({ rows, points, pointId = '', aggregate = false, title: providedTitle }: { title?: string; rows: DataRow[]; points: readonly Point[]; pointId?: string; aggregate?: boolean }) {
  const id = useId();
  const [chosen, setChosen] = useState('');
  const choices = useMemo(() => points.filter((point) => rows.some((row) => (!row.pointId || row.pointId === point.pointId) && typeof (aggregate ? row.average : row.value) === 'number')), [points, rows, aggregate]);
  const selected = choices.find((point) => point.pointId === (pointId || chosen)) ?? choices[0];
  const samples = useMemo(() => trendSamples(rows, selected?.pointId ?? pointId, aggregate), [rows, selected?.pointId, pointId, aggregate]);
  const numeric = useMemo(() => samples.filter((sample) => sample.value !== null), [samples]);
  const reduced = useMemo(() => reduceTrend(samples), [samples]);
  const [minimum, maximum] = useMemo(() => numeric.reduce<[number, number]>(([low, high], sample) => [Math.min(low, sample.value!), Math.max(high, sample.value!)], [Infinity, -Infinity]), [numeric]);
  const [hovered, setHovered] = useState<number | null>(null);
  if (!numeric.length) return <EmptyState label="暂无可绘制的数值数据" />;
  const span = Math.max(maximum - minimum, Math.abs(maximum) * .05, 1);
  const low = minimum - span * .1; const high = maximum + span * .1;
  const start = samples[0]!.time; const end = samples[samples.length - 1]!.time;
  const x = (time: number) => 68 + (time - start) / Math.max(1, end - start) * 800;
  const y = (value: number) => 225 - (value - low) / (high - low) * 195;
  const segments: string[] = []; let segment = '';
  for (const sample of reduced) {
    if (sample.value === null) { if (segment) segments.push(segment); segment = ''; }
    else segment += `${segment ? ' L' : 'M'}${x(sample.time).toFixed(2)},${y(sample.value).toFixed(2)}`;
  }
  if (segment) segments.push(segment);
  const active = hovered === null ? numeric[numeric.length - 1]! : numeric[Math.min(hovered, numeric.length - 1)]!;
  const title = providedTitle ?? `${selected?.name ?? pointId} ${aggregate ? '平均值趋势' : '历史趋势'}`;
  return <Card className="telemetry-trend" title={title} actions={!pointId && choices.length > 1 ? <select aria-label="趋势点位" value={selected?.pointId} onChange={(event) => { setChosen(event.target.value); setHovered(null); }}>{choices.map((point) => <option key={point.pointId} value={point.pointId}>{point.name}</option>)}</select> : undefined}>
    <div className="telemetry-trend__summary"><strong>{number(active.value!)} {selected?.unit}</strong><time>{formatDate(new Date(active.time).toISOString())}</time><span>最低 {number(minimum)} · 最高 {number(maximum)} · {numeric.length.toLocaleString()} 个有效样本</span></div>
    <svg viewBox="0 0 900 270" role="img" aria-labelledby={id} onPointerMove={(event) => { const rect = event.currentTarget.getBoundingClientRect(); const time = start + Math.max(0, Math.min(1, ((event.clientX - rect.left) / rect.width * 900 - 68) / 800)) * (end - start); setHovered(nearestTrendIndex(numeric, time)); }} onPointerLeave={() => setHovered(null)}>
      <title id={id}>{title}，最低 {number(minimum)}，最高 {number(maximum)}{selected?.unit ?? ''}。异常质量数据在曲线中断开；所有样本可在下方表格查看。</title>
      {[0, 1, 2, 3, 4].map((tick) => { const value = low + (high - low) * tick / 4; return <g key={tick}><line x1="68" x2="868" y1={y(value)} y2={y(value)} className="telemetry-trend__grid" /><text x="58" y={y(value) + 4} textAnchor="end">{number(value)}</text></g>; })}
      {segments.map((path, index) => <path key={index} d={path} className="telemetry-trend__line" />)}
      <circle cx={x(active.time)} cy={y(active.value!)} r="4" className="telemetry-trend__point" />
      <text x="68" y="253">{new Date(start).toLocaleString('zh-CN', { month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit' })}</text>
      <text x="868" y="253" textAnchor="end">{new Date(end).toLocaleString('zh-CN', { month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit' })}</text>
    </svg>
  </Card>;
}
