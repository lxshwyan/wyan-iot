import type { DataRow } from '../app/PlatformContext';

export interface TrendSample { time: number; value: number | null; }

export function trendSamples(rows: readonly DataRow[], pointId: string, aggregate = false): TrendSample[] {
  return rows.filter((row) => !row.pointId || String(row.pointId) === pointId).flatMap((row) => {
    const time = Date.parse(String(aggregate ? row.bucketStart : row.observedAt));
    const value = aggregate ? row.average : row.value;
    if (!Number.isFinite(time)) return [];
    return [{ time, value: typeof value === 'number' && Number.isFinite(value) && !['Bad', 'Offline'].includes(String(row.quality)) ? value : null }];
  }).sort((left, right) => left.time - right.time);
}

/** Keep bucket extrema and invalid samples, so peaks and data gaps stay visible. */
export function reduceTrend(samples: readonly TrendSample[], maximum = 1200): TrendSample[] {
  if (samples.length <= maximum) return [...samples];
  const size = Math.ceil(samples.length / Math.max(1, Math.floor(maximum / 4)));
  const output: TrendSample[] = [];
  for (let offset = 0; offset < samples.length; offset += size) {
    const bucket = samples.slice(offset, offset + size);
    let minimum = 0; let maximumIndex = 0;
    for (let index = 1; index < bucket.length; index++) {
      if ((bucket[index]?.value ?? Infinity) < (bucket[minimum]?.value ?? Infinity)) minimum = index;
      if ((bucket[index]?.value ?? -Infinity) > (bucket[maximumIndex]?.value ?? -Infinity)) maximumIndex = index;
    }
    const indices = new Set([0, minimum, maximumIndex, bucket.length - 1]);
    for (let index = 0; index < bucket.length; index++) if (bucket[index]?.value === null && (index === 0 || bucket[index - 1]?.value !== null)) indices.add(index);
    output.push(...[...indices].sort((a, b) => a - b).map((index) => bucket[index]!));
  }
  return output;
}

export function nearestTrendIndex(samples: readonly TrendSample[], time: number): number {
  if (samples.length < 2) return 0;
  let low = 0; let high = samples.length - 1;
  while (low < high) { const middle = Math.floor((low + high) / 2); if (samples[middle]!.time < time) low = middle + 1; else high = middle; }
  return low > 0 && Math.abs(samples[low - 1]!.time - time) <= Math.abs(samples[low]!.time - time) ? low - 1 : low;
}
