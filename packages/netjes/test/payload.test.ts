import { describe, expect, it } from 'vitest';
import { PayloadError, parseInitialPayload, parseLayout, parseNavigationPayload } from '../src/payload.ts';

const page = {
  kind: 'page',
  route: '/blog/[slug]',
  page: 'app/blog/[slug]/page.tsx',
  segments: [{ id: 'app', layout: 'app/layout.tsx' }],
  props: { title: 'Hello' },
  params: { slug: 'hello', rest: ['a', 'b'] },
  shared: { siteName: 'Demo' },
  status: 200,
  url: '/blog/hello',
  version: 'abc',
};

describe('parseNavigationPayload', () => {
  it('accepts a page payload', () => {
    expect(parseNavigationPayload(page)).toEqual(page);
  });

  it('accepts a redirect payload', () => {
    expect(parseNavigationPayload({ kind: 'redirect', location: '/login', version: 'abc' })).toEqual({
      kind: 'redirect',
      location: '/login',
      version: 'abc',
    });
  });

  it('keeps seeded queries, with null data', () => {
    const queries = [
      { key: ['likes', 'hello'], data: { likes: 3 }, updatedAt: 1_000 },
      { key: ['empty'], data: null, updatedAt: 2_000 },
    ];
    expect(parseNavigationPayload({ ...page, queries })).toEqual({ ...page, queries });
  });

  it('keeps the URL depth the server counted for a layout', () => {
    const parsed = parseNavigationPayload({ ...page, segments: [{ id: 'src/app/(docs)/docs/[...path]', layout: 'x.tsx', depth: 3 }] });

    expect(parsed.kind === 'page' && parsed.segments[0]?.depth).toBe(3);
  });

  it('keeps the params of slot pages and intercepting pages', () => {
    const parsed = parseNavigationPayload({
      ...page,
      segments: [{ id: 'app', slots: { crumbs: 'app/@crumbs/[...slug]/page.tsx' }, slotParams: { crumbs: { slug: ['a', 'b'] } } }],
      intercepts: [{ segment: 'app', slot: 'modal', page: 'app/@modal/(.)p/[photoId]/page.tsx', params: { photoId: '7' } }],
    });

    expect(parsed.kind === 'page' && parsed.segments[0]?.slotParams).toEqual({ crumbs: { slug: ['a', 'b'] } });
    expect(parsed.kind === 'page' && parsed.intercepts?.[0]?.params).toEqual({ photoId: '7' });
  });

  it("keeps each mounted page package's URL, and null for one this page has no value for", () => {
    const mounts = { '@acme/help-center': '/acme/help', '@acme/status': null, '@acme/root': '/' };
    expect(parseNavigationPayload({ ...page, mounts })).toEqual({ ...page, mounts });
    expect(parseNavigationPayload(page)).not.toHaveProperty('mounts');
  });

  // (security) The mounted components put a mount's URL in front of their hrefs: one that names another host, a
  // scheme or a dot segment would take every link of the package there.
  it.each([
    ['//evil.example'],
    ['/\\evil.example'],
    ['https://evil.example'],
    ['javascript:alert(1)'],
    ['help'],
    [''],
    ['/help/'],
    ['/help?x'],
    ['/help#x'],
    ['/help/../admin'],
    ['/./help'],
    ['/a//help'],
    ['/%2e%2e/help'],
    ['/%2E/help'],
    ['/.%2e/help'],
    ['/\thelp'],
    [42],
  ])('rejects the mount URL %j', (url) => {
    expect(() => parseNavigationPayload({ ...page, mounts: { '@acme/help-center': url } })).toThrow(PayloadError);
  });

  it('keeps the second prefix of a package that has one, and its paths', () => {
    const placements = {
      '@acme/help-center': { url: '/acme/office', paths: ['/people', '/settings'], except: ['/people/join'] },
      '@acme/status': { url: null, paths: ['/log'], except: [] },
    };
    expect(parseNavigationPayload({ ...page, placements })).toEqual({ ...page, placements });
    expect(parseNavigationPayload(page)).not.toHaveProperty('placements');
    const layout = { page: 'app/page.tsx', version: '1', segments: [], params: {} };
    expect(parseLayout({ ...layout, placements }).context).toEqual({ placements });
    expect(parseLayout(layout).context).toEqual({});
  });

  // (security) As a mount's URL.
  it.each([
    [['/office']],
    [{ help: '/office' }],
    [{ help: { url: '//evil.example', paths: ['/people'], except: [] } }],
    [{ help: { url: 'javascript:alert(1)', paths: ['/people'], except: [] } }],
    [{ help: { url: '/%2e%2e/office', paths: ['/people'], except: [] } }],
    [{ help: { paths: ['/people'], except: [] } }],
    [{ help: { url: '/office', except: [] } }],
    [{ help: { url: '/office', paths: '/people', except: [] } }],
    [{ help: { url: '/office', paths: ['people'], except: [] } }],
    [{ help: { url: '/office', paths: ['/people/'], except: [] } }],
    [{ help: { url: '/office', paths: ['/people'], except: [3] } }],
    [{ help: { url: '/office', paths: ['/people'] } }],
  ])('rejects the placements %j', (placements) => {
    expect(() => parseNavigationPayload({ ...page, placements })).toThrow(PayloadError);
  });

  it("keeps the page loader's lang and each layout loader's", () => {
    const parsed = parseNavigationPayload({ ...page, lang: 'nl', segments: [{ id: 'app', layout: 'app/layout.tsx', lang: 'en-GB' }] });

    expect(parsed.kind === 'page' && parsed.lang).toBe('nl');
    expect(parsed.kind === 'page' && parsed.segments[0]?.lang).toBe('en-GB');
    const plain = parseNavigationPayload(page);
    expect(plain).not.toHaveProperty('lang');
    expect(plain).not.toHaveProperty('segments.0.lang');
  });

  // (security) The router writes it on <html>: only the shape of a language tag gets there.
  it.each([[''], ['n'], ['nl_NL'], ['nl-'], ['-nl'], ['nl\n'], ['nl" onmouseover="x'], ['nl><script>'], ['toolongtag'], ['ｎｌ'], [42]])(
    'rejects the lang %j, on the page and on a segment',
    (lang) => {
      expect(() => parseNavigationPayload({ ...page, lang })).toThrow(PayloadError);
      expect(() => parseNavigationPayload({ ...page, segments: [{ id: 'app', lang }] })).toThrow(PayloadError);
    },
  );

  it('rejects mounts that are not an object', () => {
    expect(() => parseNavigationPayload({ ...page, mounts: ['/help'] })).toThrow(PayloadError);
  });

  it('keeps the localeAlternates map', () => {
    const localeAlternates = { en: '/', 'nl-BE': '/nl-BE/caf%C3%A9', 'x-default': '/' };
    expect(parseNavigationPayload({ ...page, localeAlternates })).toEqual({ ...page, localeAlternates });
  });

  it.each([
    ['', '/nl/help'],
    ['nl_NL', '/nl/help'],
    ['nl" onmouseover="x', '/nl/help'],
    ['nl', '//evil.example'],
    ['nl', '/\\evil.example'],
    ['nl', 'https://evil.example'],
    ['nl', '/nl/help?view=all'],
    ['nl', '/nl/help#section'],
    ['nl', '/nl/../help'],
    ['nl', '/nl/%2e%2E/help'],
    ['nl', '/nl/%2E/help'],
    ['nl', '/nl/.%2e/help'],
    ['nl', '/nl/%2E./help'],
    ['x-default', 42],
  ])('rejects the localeAlternates entry %j with path %j', (locale, path) => {
    expect(() => parseNavigationPayload({ ...page, localeAlternates: { [locale]: path } })).toThrow(PayloadError);
  });

  it('accepts built-in special pages without a page module', () => {
    expect(parseNavigationPayload({ ...page, route: null, page: null, status: 404 }).kind).toBe('page');
  });

  it.each([
    ['not an object', 'nope'],
    ['unknown kind', { ...page, kind: 'other' }],
    ['segments not objects', { ...page, segments: ['app/layout.tsx'] }],
    ['a segment without an id', { ...page, segments: [{ layout: 'app/layout.tsx' }] }],
    ['a segment file not a string', { ...page, segments: [{ id: 'app', loading: 1 }] }],
    ['a segment depth not a number', { ...page, segments: [{ id: 'app', depth: '1' }] }],
    ['missing status', { ...page, status: undefined }],
    ['params with numbers', { ...page, params: { id: 1 } }],
    ['redirect without location', { kind: 'redirect', version: 'abc' }],
    ['queries not an array', { ...page, queries: {} }],
    ['a query without a key', { ...page, queries: [{ data: 1, updatedAt: 1 }] }],
    ['a query with an empty key', { ...page, queries: [{ key: [], data: 1, updatedAt: 1 }] }],
    ['a query without updatedAt', { ...page, queries: [{ key: ['a'], data: 1 }] }],
  ])('rejects %s', (_, value) => {
    expect(() => parseNavigationPayload(value)).toThrow(PayloadError);
  });
});

describe('parseInitialPayload', () => {
  const document = {
    lang: 'en',
    assets: { stylesheets: ['/a.css'], modulePreloads: [], scripts: ['/entry.js'] },
    errorPage: { page: 'app/error.tsx', segments: [] },
  };

  it('reads the unprefixed language and its supported prefixes once', () => {
    const unprefixedLocales = ['en','nl'];
    expect(parseInitialPayload({...page,document:{...document,unprefixedLocales}}).document.unprefixedLocales).toEqual(unprefixedLocales);
    expect(() => parseInitialPayload({...page,document:{...document,unprefixedLocales:[1]}})).toThrow(PayloadError);
  });

  it('reads the configured locale parameter only from the document', () => {
    expect(parseInitialPayload({...page,document:{...document,localeParameter:'culture'}}).document.localeParameter).toBe('culture');
    expect(() => parseInitialPayload({...page,document:{...document,localeParameter:3}})).toThrow(PayloadError);
  });

  it('reads mount folders only from a document map of strings', () => {
    const mountFolders = {help:'(site)/help'};
    expect(parseInitialPayload({...page,document:{...document,mountFolders}}).document.mountFolders).toEqual(mountFolders);
    expect(() => parseInitialPayload({...page,document:{...document,mountFolders:{help:3}}})).toThrow(PayloadError);
    expect(parseInitialPayload({...page,document:{...document,placementFolders:mountFolders}}).document.placementFolders).toEqual(mountFolders);
    expect(() => parseInitialPayload({...page,document:{...document,placementFolders:{help:3}}})).toThrow(PayloadError);
  });

  it('requires the document section', () => {
    expect(() => parseInitialPayload(page)).toThrow(PayloadError);
    expect(parseInitialPayload({ ...page, document }).document.assets.scripts).toEqual(['/entry.js']);
  });

  it('keeps optional dev styles', () => {
    const parsed = parseInitialPayload({ ...page, document: { ...document, devStyles: [{ id: '/x.css', css: 'a{}' }] } });
    expect(parsed.document.devStyles).toEqual([{ id: '/x.css', css: 'a{}' }]);
  });

  it('keeps the image optimizer config', () => {
    const parsed = parseInitialPayload({ ...page, document: { ...document, images: { path: '/_img', widths: [320, 640] } } });
    expect(parsed.document.images).toEqual({ path: '/_img', widths: [320, 640] });
  });

  it('keeps the public config', () => {
    const parsed = parseInitialPayload({ ...page, document: { ...document, publicConfig: { apiUrl: 'https://x' } } });
    expect(parsed.document.publicConfig).toEqual({ apiUrl: 'https://x' });
  });

  it('keeps the mark of a document the server sent for the browser to render', () => {
    expect(parseInitialPayload({ ...page, document: { ...document, clientRender: true } }).document.clientRender).toBe(true);
    expect(parseInitialPayload({ ...page, document: { ...document, clientRender: false } }).document).not.toHaveProperty('clientRender');
    expect(parseInitialPayload({ ...page, document }).document).not.toHaveProperty('clientRender');
  });

  it('rejects a client-render mark that is not a boolean', () => {
    expect(() => parseInitialPayload({ ...page, document: { ...document, clientRender: 'yes' } })).toThrow(PayloadError);
  });

  it('rejects an image config with non-numeric widths', () => {
    expect(() => parseInitialPayload({ ...page, document: { ...document, images: { path: '/_img', widths: ['320'] } } })).toThrow(PayloadError);
  });
});
