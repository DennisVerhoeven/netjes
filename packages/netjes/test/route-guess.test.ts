import { expect, it } from 'vitest';
import { cases, guesses } from './fixtures/segments/cases.json';
import { guessSegments } from '../src/route-guess.ts';

for (const c of cases) it(c.name, () => {
  const files = [...c.files, ...(c.packages ?? []).flatMap(p => p.files.map(f => p.name + '/app/' + f))];
  const result = guessSegments(new URL(c.url, location.href), files, { ...c, mounts: c.mounts as Record<string, string> | undefined, mountFolders: c.mountFolders as Record<string, string> | undefined });
  expect(result?.page).toBe(c.status === 200 ? c.page : undefined);
  if (c.packages) expect(result?.segments.map(s => s.id)).toEqual(c.segments.map(s => s.id));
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
  const result = guessSegments(new URL(guess.url, location.href), guess.files, {
    ...guess, unprefixedLocales: guess.prefixDefaultLocale === false ? ['en','nl'] : undefined,
  });
  expect(result?.page ?? null).toBe(guess.page);
  if (guess.mounts) {
    expect(result?.mounts).toEqual(guess.mounts);
    expect(result?.segments[0]?.id).toBe('app/[culture]/(world)');
  }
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

it('declines package guesses from older documents without folder information', () => {
  const files = ['pkg/app/page.tsx'];
  const url = new URL('/help', location.href);
  expect(guessSegments(url, files, {mounts:{pkg:'/help'}})).toBeUndefined();
  expect(guessSegments(url, files, {mounts:{pkg:'/help'},mountFolders:{}})?.page).toBe(files[0]);
});

it('keeps the group for a mounted page under a base path and an unprefixed default locale', () => {
  const files = ['app/[lang]/(site)/layout.tsx','pkg/app/page.tsx','pkg/app/@side/page.tsx','pkg/app/@side/(.)photo/page.tsx'];
  const context = {unprefixedLocales:['en','nl'],basePath:'/base',locale:'en',mounts:{pkg:'/help'},mountFolders:{pkg:'[lang]/(site)/help'}};
  const url = new URL('/base/help',location.href);
  expect(guessSegments(url,files,context)?.segments[0]?.id).toBe('app/[lang]/(site)');
  expect(guessSegments(new URL('/base/help/photo',location.href),files,context)).toBeUndefined();
  expect(guessSegments(new URL('/base/help/@side',location.href),files,context)).toBeUndefined();
  expect(guessSegments(url,files,{...context,mountFolders:{pkg:'(other)/help'}})?.segments[0]?.id).not.toBe('app/[lang]/(site)');
});

it('resolves a new tenant even when the previous page had no mount URL', () => {
  const files = ['pkg/app/page.tsx'];
  const context = {mounts:{pkg:null},mountFolders:{pkg:'[tenant]/(site)/help'}};
  expect(guessSegments(new URL('/new/help', location.href),files,context)?.mounts).toEqual({pkg:'/new/help'});
});

it('switches from a prefixed locale to the default inside a group', () => {
  const files = ['app/(site)/[lang]/layout.tsx','pkg/app/page.tsx'];
  const context = {unprefixedLocales:['en','nl'],locale:'nl',localeAlternates:{nl:'/nl/about',en:'/about'},mounts:{pkg:'/nl/help'},mountFolders:{pkg:'(site)/[lang]/help'}};
  const guess = guessSegments(new URL('/help',location.href), files, context);
  expect(guess?.segments[0]?.id).toBe('app/(site)/[lang]');
  expect(guess?.mounts).toEqual({pkg:'/help'});
});

it.each([true,false])('matches an unprefixed page with a competing localized root: %s', root => {
  const files = ['app/[culture]/(world)/layout.tsx','app/[culture]/(world)/store/page.tsx',
    ...(root ? ['app/[culture]/page.tsx','app/[culture]/loading.tsx'] : [])];
  const context = {localeParameter:'culture',unprefixedLocales:['en','nl'],locale:'en'};
  expect(guessSegments(new URL('/store',location.href), files, context)?.page).toBe(files[1]);
  expect(guessSegments(new URL('/NL/store',location.href), files, context)?.page).toBe(files[1]);
});
