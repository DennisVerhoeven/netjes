import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';

const base = process.argv[2];
let cookie = '';
const answers = {};
/** @param {string} path */
async function record(path) {
  const login = path === 'POST /login';
  if (login) path = '/login';
  const response = await fetch(base + path, {
    redirect: 'manual', headers: { cookie },
    ...(login ? { method: 'POST', body: new URLSearchParams({ password: 'parcel' }) } : {}),
  });
  const cookies = response.headers.getSetCookie();
  Object.assign(answers, { [(cookie ? 'in ' : 'out ') + (login ? 'POST ' : '') + path]: {
    status: response.status, type: response.headers.get('content-type'),
    body: await response.text(), location: response.headers.get('location'),
    cookies: cookies.map(value => value.split('=')[0]),
    sniff: response.headers.get('x-content-type-options'),
  } });
  if (login) {
    cookie = cookies[0].split(';')[0];
    assert.match(cookie, /^\.AspNetCore\.Depot=/);
  }
}
const paths = JSON.parse(readFileSync('old-addresses.json', 'utf8'));
for (const path of paths) await record(path);
await record('POST /login');
for (const path of paths) await record(path);
const baseline = process.argv[3];
if (!baseline) {
  console.log(JSON.stringify(answers, null, 2));
} else {
  const expected = JSON.parse(readFileSync(baseline, 'utf8'));
  const changes = JSON.parse(readFileSync(new URL(
    '../../tests/fixtures/existing-app-netjes/expected-changes.json', import.meta.url), 'utf8'));
  assert.deepEqual(Object.keys(changes), ['sniff', 'notFound']);
  for (const key of Object.keys(expected)) {
    assert.equal(expected[key].sniff, null);
    expected[key].sniff = changes.sniff;
  }
  for (const state of ['in', 'out']) {
    const key = state + ' ' + changes.notFound;
    const actual = Reflect.get(answers, key);
    assert.equal(expected[key].body, '');
    assert.equal(expected[key].type, null);
    assert.deepEqual(expected[key].cookies, []);
    assert.match(actual.body, /"status":404/);
    assert.equal(actual.cookies.length, 1);
    assert.match(actual.cookies[0], /^\.AspNetCore\.Antiforgery\./);
    Object.assign(expected[key], { body: actual.body, cookies: actual.cookies, type: 'text/html; charset=utf-8' });
  }
  assert.deepEqual(answers, expected);
}
