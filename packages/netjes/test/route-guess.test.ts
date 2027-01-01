import { expect, it } from 'vitest';
import { cases, guesses } from './fixtures/segments/cases.json';
import { guessSegments } from '../src/route-guess.ts';

for (const c of cases) it(c.name, () => {
  const files = [...c.files, ...(c.packages ?? []).flatMap(p => p.files.map(f => p.name + '/app/' + f))];
  const result = guessSegments(new URL(c.url, location.href), files, {
    ...c,
    mounts: c.mounts as Record<string, string> | undefined, mountFolders: c.mountFolders as Record<string, string> | undefined,
    placements: c.placements, placementFolders: c.placementFolders as Record<string, string> | undefined,
  });
  expect(result?.page).toBe(c.status === 200 ? c.page : undefined);
  if (c.packages && c.status === 200) expect(result?.segments.map(s => s.id)).toEqual(c.segments.map(s => s.id));
  if (c.packages && c.status === 200) expect([result?.mounts, result?.placements]).toEqual([c.mounts, c.placements]);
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

it('never takes a language out of an address, as the server does not', () => {
  const files = ['app/en/layout.tsx', 'app/en/store/page.tsx', 'app/store/page.tsx'];
  const page = (path: string) => guessSegments(new URL(path, location.href), files, {basePath:'/site'})?.page;
  expect(page('/site/en/store')).toBe('app/en/store/page.tsx');
  expect(page('/site/store')).toBe('app/store/page.tsx');
  expect(page('/site/nl/store')).toBeUndefined();
});

it('asks for a page at the address itself before the one below the default language', () => {
  const files = ['app/[[...rest]]/page.tsx', 'app/[lang]/store/page.tsx', 'app/[lang]/items/[id]/[...more]/page.tsx'];
  const page = (path: string) => guessSegments(new URL(path, location.href), files, {unprefixedLocales:['en','nl']})?.page;
  expect(page('/store')).toBe(files[0]);
  expect(page('/nl/store')).toBe(files[1]);
  expect(page('/items/1/a')).toBe(files[0]);
});

it('reads the language folder and a language in any case, and spells the language as configured', () => {
  const files = ['app/page.tsx', 'app/[Lang]/store/page.tsx', 'app/[Lang]/page.tsx', 'pkg/app/page.tsx'];
  const context = {mounts:{pkg:null}, mountFolders:{pkg:'[lang]/shop'}};
  const guess = (path: string, more: object) => guessSegments(new URL(path, location.href), files, {...context, ...more});
  const unprefixed = {localeParameter:'LANG', unprefixedLocales:['en','pt-BR']};
  expect(guess('/store', unprefixed)).toMatchObject({page:files[1], mounts:{pkg:'/shop'}});
  expect(guess('/PT-br/store', unprefixed)).toMatchObject({page:files[1], mounts:{pkg:'/pt-BR/shop'}});
  // A page outside the language folder has no address for a package below it.
  expect(guess('/', unprefixed)).toMatchObject({page:files[0], mounts:{pkg:null}});
  expect(guess('/PT-br/store', {locale:'en', localeAlternates:{en:'/en','pt-BR':'/pt-BR'}})).toMatchObject({page:files[1], mounts:{pkg:'/pt-BR/shop'}});
});

it("finds the app's page that replaces a package's, inside the package's folders", () => {
  const files = ['app/(team)/desk/page.tsx', 'app/(team)/desk/[id]/page.tsx', 'pkg/app/layout.tsx', 'pkg/app/loading.tsx',
    'pkg/app/page.tsx', 'pkg/app/[id]/page.tsx', 'pkg/app/people/page.tsx', 'other/app/page.tsx', 'twin/app/page.tsx'];
  const guess = (path: string) => guessSegments(new URL(path, location.href), files,
    {mounts:{pkg:'/desk', other:'/same', twin:'/same'}, mountFolders:{pkg:'(team)/desk', other:'same', twin:'same'}});
  for (const [path, page] of [['/desk', files[0]], ['/desk/7', files[1]], ['/desk/people', 'pkg/app/people/page.tsx']] as const) {
    expect(guess(path)?.page).toBe(page);
    expect(guess(path)?.segments.at(-1)).toMatchObject({layout:'pkg/app/layout.tsx', loading:'pkg/app/loading.tsx'});
  }
  // No app starts with two packages' pages at one address.
  expect(guess('/same')).toBeUndefined();
});

// RouteTableSourcesTests has the server's segments of the same files.
it('takes a route group called a star for a group like any other, in a folder of both prefixes too', () => {
  const files = ['app/(*)/layout.tsx', 'app/(*)/about/page.tsx', 'app/desk/work/(*)/layout.tsx', 'app/desk/work/(*)/own/page.tsx',
    'pkg/app/people/page.tsx', 'pkg/app/work/layout.tsx', 'pkg/app/work/(*)/history/page.tsx'];
  const layouts = (path: string) => guessSegments(new URL(path, location.href), files, {
    mounts:{pkg:'/desk'}, mountFolders:{}, placements:{pkg:{url:'/desk/work', paths:['/people'], except:[]}}, placementFolders:{},
  })?.segments.map(s => s.layout);
  expect(layouts('/about')).toEqual(['app/(*)/layout.tsx']);
  for (const path of ['/desk/work/history', '/desk/work/own']) expect(layouts(path)).toEqual(['pkg/app/work/layout.tsx', 'app/desk/work/(*)/layout.tsx']);
  expect(layouts('/desk/work/people')).toEqual([]);
});

it('declines an address with an empty segment or an escaped slash, which the server routes as it stands', () => {
  const files = ['app/a/b/page.tsx', 'app/a/[...rest]/page.tsx'];
  const page = (path: string) => guessSegments(new URL(path, location.href), files, {basePath:'/site'})?.page;
  expect(page('/site/a/b')).toBe(files[0]);
  expect(page('/site/a/b/')).toBe(files[0]);
  for (const path of ['/site/a//b', '/site//a/b', '/site/a/b//', '/site/a%2Fb', '/site/a%2fb/c']) expect(page(path)).toBeUndefined();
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
  const context = {unprefixedLocales:['en','nl'],basePath:'/base',mounts:{pkg:'/help'},mountFolders:{pkg:'[lang]/(site)/help'}};
  const url = new URL('/base/help',location.href);
  expect(guessSegments(url,files,context)?.segments[0]?.id).toBe('app/[lang]/(site)');
  expect(guessSegments(new URL('/base/help/photo',location.href),files,context)).toBeUndefined();
  expect(guessSegments(new URL('/base/help/@side',location.href),files,context)).toBeUndefined();
  expect(guessSegments(url,files,{...context,mountFolders:{pkg:'(other)/help'}})?.segments[0]?.id).not.toBe('app/[lang]/(site)');
});

it('finds the pages of a package at its second prefix, under its folders and with its URL for the destination', () => {
  const files = ['app/[lang]/(staff)/layout.tsx','pkg/app/loading.tsx','pkg/app/page.tsx','pkg/app/people/page.tsx','pkg/app/people/join/page.tsx'];
  const placement = {url:'/nl/office',paths:['/people'],except:['/people/join']};
  const context = {unprefixedLocales:['en','nl'],basePath:'/base',mounts:{pkg:'/nl/help'},mountFolders:{pkg:'[lang]/help'},
    placements:{pkg:placement},placementFolders:{pkg:'[lang]/(staff)/office'}};
  const guess = (path: string, more: object = {}) => guessSegments(new URL('/base' + path, location.href), files, {...context,...more});
  const people = guess('/office/people');
  expect(people?.page).toBe(files[3]);
  expect(people?.segments.map(s => s.id)).toEqual(['app/[lang]/(staff)','app/[lang]/(staff)/office']);
  expect(people?.mounts).toEqual({pkg:'/help'});
  expect(people?.placements).toEqual({pkg:{...placement,url:'/office'}});
  expect(guess('/nl/help/people/join')?.segments.map(s => s.id)).toEqual(['app/[lang]/help']);
  for (const path of ['/help/people','/office','/office/people/join']) expect(guess(path),path).toBeUndefined();
  // Another placement is another app, and folders nobody sent could hide a shared layout.
  expect(guess('/help/people',{placements:{pkg:{...placement,paths:['/people/join'],except:[]}}})?.page).toBe(files[3]);
  expect(guess('/office/people',{placementFolders:undefined})).toBeUndefined();
});

it('resolves a new tenant even when the previous page had no mount URL', () => {
  const files = ['pkg/app/page.tsx'];
  const context = {mounts:{pkg:null},mountFolders:{pkg:'[tenant]/(site)/help'}};
  expect(guessSegments(new URL('/new/help', location.href),files,context)?.mounts).toEqual({pkg:'/new/help'});
});

it('switches from a prefixed locale to the default inside a group', () => {
  const files = ['app/(site)/[lang]/layout.tsx','pkg/app/page.tsx'];
  const context = {unprefixedLocales:['en','nl'],mounts:{pkg:'/nl/help'},mountFolders:{pkg:'(site)/[lang]/help'}};
  const guess = guessSegments(new URL('/help',location.href), files, context);
  expect(guess?.segments[0]?.id).toBe('app/(site)/[lang]');
  expect(guess?.mounts).toEqual({pkg:'/help'});
});

it.each([true,false])('matches an unprefixed page with a competing localized root: %s', root => {
  const files = ['app/[culture]/(world)/layout.tsx','app/[culture]/(world)/store/page.tsx',
    ...(root ? ['app/[culture]/page.tsx','app/[culture]/loading.tsx'] : [])];
  const context = {localeParameter:'culture',unprefixedLocales:['en','nl']};
  expect(guessSegments(new URL('/store',location.href), files, context)?.page).toBe(files[1]);
  expect(guessSegments(new URL('/NL/store',location.href), files, context)?.page).toBe(files[1]);
});
