// PlacementComparisonTests gives each app on a line of its own: its files, its mount, and the payloads its server sent.
// This writes what the browser makes of them, in the same rows as the server's answers: the page that is still loading, the
// document renderDocument builds, and the package's links on the page.
import { writeFileSync } from 'node:fs';
import { createElement as h } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { text } from 'node:stream/consumers';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';

const here = (/** @type {string} */ path) => fileURLToPath(new URL(path, import.meta.url));
const apps = (await text(process.stdin)).trim().split('\n');
Object.defineProperty(globalThis, 'location', { value: new URL('https://example.test') });
const vite = await createServer({
  configFile: false,
  root: here('../../..'),
  appType: 'custom',
  logLevel: 'error',
  server: { middlewareMode: true, hmr: false, watch: null, ws: false },
  optimizeDeps: { noDiscovery: true },
  resolve: {
    alias: {
      'virtual:netjes/pages': here('../../stub-pages.ts'),
      'virtual:netjes/query': here('../../stub-query.ts'),
      'virtual:netjes/metadata-images': here('../../stub-metadata-images.ts'),
    },
  },
});
/** @param {string} file */
const load = (file) => vite.ssrLoadModule(`/src/${file}`);
const { createModuleLoader } = await load('modules.ts');
const { mounted } = await load('mounted.tsx');
const { parseInitialPayload, parseNavigationPayload } = await load('payload.ts');
const { RouterProvider } = await load('router.tsx');
const { documentPayload } = await load('segments.ts');

/** @param {any} segment */
const outline = ({ id, layout, loading }) => ({ id, layout: layout ?? null, loading: loading ?? null });
/** @param {any} segment */
const whole = (segment) => ({ ...outline(segment), template: segment.template ?? null, error: segment.error ?? null, depth: segment.depth ?? null });
/** @param {string} html */
const attribute = (html) => html.match(/ (?:href|action|formaction)="([^"]*)"/i)?.[1]
  ?.replace(/&#x27;/g, "'").replace(/&quot;/g, '"').replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&amp;/g, '&') ?? null;

const rows = [];
for (const line of apps) {
  const { app, name, mount, placement, files, sources, targets, paths } = JSON.parse(line);
  const modules = Object.fromEntries(files.map((/** @type {string} */ file) => [`/${file}`, async () => ({ default: () => null })]));
  for (const source of sources) {
    const from = parseInitialPayload(source);
    const { unprefixedLocales, localeParameter, mountFolders, placementFolders } = from.document;
    const loader = createModuleLoader(modules, { packages: [{ name, pages: 'app' }], unprefixedLocales, localeParameter, mountFolders, placementFolders });
    for (const { url } of targets) {
      const guess = loader.guess(new URL(url, location.href), from);
      rows.push({ kind: 'pending', app, from: from.url, url, page: guess?.page ?? null, segments: guess?.segments.map(outline) ?? null,
        mounts: guess?.mounts ?? null, placements: guess?.placements ?? null });
    }
  }
  const { Link, Form, SubmitButton, useHref, usePathname } = mounted(name);
  for (const { url, document, data, links } of targets) {
    if (document) {
      const sent = parseInitialPayload(document);
      const built = documentPayload(sent.page, { params: sent.params, url: url.slice((sent.basePath ?? '').length) || '/', mounts: { [name]: mount }, placements: { [name]: placement } },
        files, 'app', [{ name, pages: 'app' }]);
      rows.push({ kind: 'document', app, url, route: built.route, segments: built.segments.map(whole), mounts: built.mounts, placements: built.placements,
        mountFolders: built.document.mountFolders, placementFolders: built.document.placementFolders });
    }
    if (!links) continue;
    const payload = parseNavigationPayload(data);
    /** @type {string | null} */
    let pathname = null;
    const Probe = () => {
      pathname = usePathname();
      return h('div', null, paths.map((/** @type {string} */ path) => {
        let href;
        try {
          href = useHref(path);
        } catch (error) {
          if (!/has none for it/.test(String(error))) throw error;
          return h('p', { key: path });
        }
        const button = h(SubmitButton, { formAction: path }, 'x');
        return h('p', { key: path }, [h('a', { href }, 'x'), h(Link, { href: path }, 'x'), h(Form, { method: 'post', action: path }), button].map((element, i) => h('i', { key: i }, element)));
      }));
    };
    const html = renderToStaticMarkup(h(RouterProvider, { loader: createModuleLoader(modules), initial: payload, initialModules: { page: Probe, segments: [] }, errorPage: null }));
    const found = html.split('<p>').slice(1);
    rows.push({ kind: 'links', app, url, pathname: payload.page?.startsWith(`${name}/`) ? pathname : null,
      links: Object.fromEntries(paths.map((/** @type {string} */ path, /** @type {number} */ i) => {
        // A plain href, a link, a form and a button: all to one address.
        const hrefs = [...new Set((found[i] ?? '').split('<i>').slice(1).map(attribute))];
        return [path, hrefs.length > 1 ? hrefs : (hrefs[0] ?? null)];
      })) });
  }
}
await vite.close();
writeFileSync(process.argv[2] ?? '', JSON.stringify({ rows }));
