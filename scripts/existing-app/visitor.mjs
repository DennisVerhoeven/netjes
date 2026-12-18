import assert from 'node:assert/strict';
import { readFileSync, writeFileSync } from 'node:fs';

const [base, file, operation] = process.argv.slice(2);
const data = { 'X-Netjes-Data': '1' };
/** @param {Response} response */
function cookies(response) {
  return response.headers.getSetCookie().map(value => value.split(';')[0]).join('; ');
}

if (operation === 'login') {
  const login = await fetch(base + '/login', {
    method: 'POST', body: new URLSearchParams({ password: 'parcel' }), redirect: 'manual',
  });
  assert.equal(login.status, 302);
  writeFileSync(file, JSON.stringify({ cookie: cookies(login) }), { mode: 0o600 });
}
const visitor = JSON.parse(readFileSync(file, 'utf8'));
const headers = { cookie: visitor.cookie };
const account = base + '/account';
const document = await fetch(account, { headers, redirect: 'manual' });
assert.equal(document.status, 200);
const html = await document.text();
assert.ok(html.includes('Ada'));
if (operation === 'rendered') assert.match(html, /<h1[^>]*>Ada/);
if (operation === 'login' || operation === 'capture') {
  const response = await fetch(account, { headers: { ...headers, ...data } });
  const { antiforgery, version } = await response.json();
  assert.ok(antiforgery.requestToken);
  visitor.scripts = [...html.matchAll(/<script[^>]* src="([^"]+)"/g)].map(match => match[1]);
  assert.ok(visitor.scripts.length);
  visitor.cookie = [visitor.cookie, cookies(response)].filter(Boolean).join('; ');
  writeFileSync(file, JSON.stringify({ ...visitor, antiforgery, version }));
} else if (operation === 'posts') {
  const token = visitor.antiforgery;
  for (const scripts of [true, false]) {
    for (const note of ['   ', scripts ? 'Front door' : 'Back door']) {
      const body = new URLSearchParams({ note, __netjes_return: '/account' });
      if (!scripts) body.set(token.formFieldName, token.requestToken);
      const response = await fetch(base + '/_netjes/actions/account.save', {
        method: 'POST', body, redirect: 'manual',
        headers: scripts ? { ...headers, ...data, [token.headerName]: token.requestToken } : headers,
      });
      if (!note.trim()) {
        assert.equal(response.status, 422);
        assert.ok((await response.text()).includes('Enter a note'));
      } else {
        assert.equal(response.status, scripts ? 200 : 303);
        assert.ok((await (await fetch(account, { headers })).text()).includes(note));
      }
    }
  }
}

if (operation === 'swap') {
  const current = await (await fetch(account, { headers: { ...headers, ...data } })).json();
  assert.ok(current.version);
  assert.notEqual(current.version, visitor.version);
  assert.ok(html.includes(current.version));
  for (const script of visitor.scripts) {
    const response = await fetch(new URL(script, base));
    assert.equal(response.status, html.includes(script) ? 200 : 404, script);
  }
}
