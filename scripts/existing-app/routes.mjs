import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const report = JSON.parse(readFileSync(0, 'utf8'));
assert.deepEqual(report.warnings, []);
for (const path of ['/', '/account']) {
  assert.ok(report.routes.some(/** @param {{pattern: string}} route */ route => route.pattern === path), path);
}
for (const path of ['/api/parcels/{id}', '/track.aspx', '/login']) {
  assert.ok(report.endpoints.some(/** @param {{route: string}} item */ item => item.route === path), path);
}
