// LocalizedGuessTests supplies the actual document context and route winners in increasing complexity.
import { guessSegments } from '../../../src/route-guess.ts';
import { deepStrictEqual, strictEqual } from 'node:assert';
import { readFileSync } from 'node:fs';

Object.defineProperty(globalThis, 'location', {value:new URL('https://example.test')});
let checked = 0;
const missed = [];
for (const line of readFileSync(0,'utf8').trim().split('\n')) {
  const {shape,files,contexts,targets} = JSON.parse(line);
  for (const context of contexts) for (const {url,page,ids,mounts} of targets) {
    for (const key of Object.keys(context)) if (context[key] === null) delete context[key];
    if (context.basePath !== (url.startsWith('/base/') ? '/base' : '')) continue;
    const label = JSON.stringify({shape,from:context.path,url});
    const result = guessSegments(new URL(url,location.href),files,context);
    checked++;
    if (!result) { missed.push(label); continue; }
    deepStrictEqual([result.page,result.segments.map(s=>s.id)], [page,ids], label);
    // Without the list of languages the browser can't respell one that the address has in another case.
    const spelled = (/** @type {Record<string, string | null> | undefined} */ value) => context.unprefixedLocales ? value : Object.fromEntries(
      Object.entries(value ?? {}).map(([name, mount]) => [name, mount && mount.replace(/^\/(en|nl)(?=\/|$)/i, language => language.toLowerCase())]));
    if (mounts) deepStrictEqual(spelled(result.mounts), spelled(mounts), label);
  }
}
strictEqual(checked, Number(process.argv[2]));
console.log({checked,missed:missed.length});
if (missed.length) throw Error(missed[0]);
