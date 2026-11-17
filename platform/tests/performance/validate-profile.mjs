import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

const profileUrl = new URL('./reference-workload.json', import.meta.url);
const profile = JSON.parse(await readFile(profileUrl, 'utf8'));

assert.equal(profile.devices, 10_000);
assert.ok(profile.simultaneouslyOnline <= profile.devices);
assert.ok(profile.pointsPerDevice > 0);
assert.ok(profile.reportIntervalSeconds > 0);
assert.ok(profile.burstMultiplier >= 1);

const average = profile.devices * profile.pointsPerDevice / profile.reportIntervalSeconds;
const burst = average * profile.burstMultiplier;

assert.equal(average, profile.expectedAveragePointsPerSecond);
assert.equal(burst, profile.expectedBurstPointsPerSecond);

console.log(`Validated ${profile.name}: ${average} points/s average, ${burst} points/s burst.`);
