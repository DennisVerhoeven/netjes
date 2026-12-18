import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';

const [base, file, before] = process.argv.slice(2);
const { cookie } = JSON.parse(readFileSync(file, 'utf8'));
const expected = JSON.parse(readFileSync(before, 'utf8'));
const signal = AbortSignal.timeout(15000);
const health = await fetch(base + '/health', { signal });
assert.equal(health.status, 503);
assert.equal(await health.text(), 'Unhealthy');
await Promise.all(['/account', '/api/me', '/api/parcels/1', '/track.aspx?id=1', '/login'].map(async path => {
  const response = await fetch(base + path, { headers: { cookie }, redirect: 'manual', signal });
  assert.equal(response.status, 200);
  if (path !== '/account') assert.equal(await response.text(), expected['in ' + path].body);
}));
