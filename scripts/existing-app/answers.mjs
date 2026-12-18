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
console.log(JSON.stringify(answers, null, 2));
