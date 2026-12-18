// LocalizedGuessTests supplies the actual document context and route winners in increasing complexity.
import { guessSegments } from '../../../src/route-guess.ts';
import { deepStrictEqual, strictEqual } from 'node:assert';
import { readFileSync } from 'node:fs';

Object.defineProperty(globalThis, 'location', {value:new URL('https://example.test')});
let checked = 0;
const missed = [];
for (const line of readFileSync(0,'utf8').trim().split('\n')) {
  const {shape,files,contexts,targets} = JSON.parse(line);
  for (const context of contexts) for (const {url,page,ids} of targets) {
    if (!context.mounts) delete context.mounts;
    if (context.basePath !== (url.startsWith('/base/') ? '/base' : '')) continue;
    const label = JSON.stringify({shape,from:context.path,url});
    const result = guessSegments(new URL(url,location.href),files,context);
    checked++;
    if (!result) { missed.push(label); continue; }
    deepStrictEqual([result.page,result.segments.map(s=>s.id)], [page,ids], label);
  }
}
strictEqual(checked, Number(process.argv[2]));
console.log({checked,missed:missed.length});
if (missed.length) throw Error(missed[0]);
