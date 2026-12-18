import { expect, it } from 'vitest';
import { cases, guesses } from './fixtures/segments/cases.json';
import { guessSegments } from '../src/route-guess.ts';

for (const c of cases) it(c.name, () => {
  const files = [...c.files, ...(c.packages ?? []).flatMap(p => p.files.map(f => p.name + '/app/' + f))];
  const result = guessSegments(new URL(c.url, location.href), files, { ...c, mounts: c.mounts });
  expect(result?.page).toBe(c.status === 200 ? c.page : undefined);
  if (result) expect(result.segments.map(s => s.loading).filter(Boolean)).toEqual(c.segments.flatMap(s => 'loading' in s ? [s.loading] : []));
});

it('declines ambiguous routes, slots, interceptions, missing mounts and other apps', () => {
  const url = new URL('/x', location.href);
  for (const files of [['app/[a]/page.tsx','app/[b]/page.tsx'], ['app/@modal/x/page.tsx'], ['app/(.)x/page.tsx'], ['pkg/app/x/page.tsx']])
    expect(guessSegments(url, files, { mounts: { pkg: null } })).toBeUndefined();
  expect(guessSegments(url, ['app/x/page.tsx'], { basePath:'/app' })).toBeUndefined();
  expect(guessSegments(new URL('/else/x', location.href), ['app/e/x/page.tsx'], {basePath:'/app'})).toBeUndefined();
  expect(guessSegments(new URL('https://outside.test/x'), ['app/x/page.tsx'], {})).toBeUndefined();
});

it('matches a default locale without a prefix and an alternate under a base path', () => {
  const files = ['app/x/page.tsx'];
  for (const path of ['/site/x','/site/nl/x'])
    expect(guessSegments(new URL(path, location.href), files, {basePath:'/site',locale:'en',localeAlternates:{en:'/x',nl:'/nl/x'}})?.page).toBe(files[0]);
});

for (const guess of guesses) it(`matches the endpoint for ${guess.url}`, () => {
  expect(guessSegments(new URL(guess.url, location.href), guess.files, guess)?.page ?? null).toBe(guess.page);
});

it('indexes a build once and keeps literal names ahead of dynamic folders', () => {
  const files = ['app/[id]/page.tsx', 'app/docs/page.tsx'];
  const first = guessSegments(new URL('/docs', location.href), files, {});
  expect(first?.page).toBe('app/docs/page.tsx');
  expect(guessSegments(new URL('/docs', location.href), files, {})).toBe(first);
});

it.each(['@stats','(.)photo','_private'])('never routes %s directly', folder => {
  expect(guessSegments(new URL('/'+folder, location.href), ['app/'+folder+'/page.tsx'], {})).toBeUndefined();
});
