import { describe, expect, it } from 'vitest';
import { nearestTrendIndex, reduceTrend, trendSamples } from './telemetry-trend';
describe('telemetry trend data', () => {
  it('orders samples and keeps invalid quality as a gap instead of a zero', () => {
    expect(trendSamples([
      { pointId: 't', value: 29, quality: 'Good', observedAt: '2026-11-02T02:00:00Z' },
      { pointId: 't', value: 99, quality: 'Bad', observedAt: '2026-11-02T01:00:00Z' },
      { pointId: 'h', value: 50, quality: 'Good', observedAt: '2026-11-02T00:00:00Z' },
    ], 't').map((sample) => sample.value)).toEqual([null, 29]);
  });
  it('preserves separate quality gaps inside the same reduction bucket', () => {
    const samples = Array.from({ length: 20_000 }, (_, time) => ({ time, value: time === 5 || time === 9 ? null : 1 }));
    const reduced = reduceTrend(samples);
    expect(reduced).toContainEqual({ time: 5, value: null });
    expect(reduced).toContainEqual({ time: 9, value: null });
    expect(nearestTrendIndex([{ time: 10, value: 1 }, { time: 20, value: 2 }], 19)).toBe(1);
    expect(nearestTrendIndex([{ time: 10, value: 1 }, { time: 20, value: 2 }], -100)).toBe(0);
  });
  it('preserves a short spike and a data gap when reducing a long series', () => {
    const samples = Array.from({ length: 20_000 }, (_, time) => ({ time, value: time === 7312 ? 100 : time === 12562 ? null : 1 }));
    const reduced = reduceTrend(samples);
    expect(reduced.length).toBeLessThan(1600);
    expect(reduced).toContainEqual({ time: 7312, value: 100 });
    expect(reduced).toContainEqual({ time: 12562, value: null });
    expect(reduced[0]?.time).toBe(0);
    expect(reduced.at(-1)?.time).toBe(19_999);
  });
});
