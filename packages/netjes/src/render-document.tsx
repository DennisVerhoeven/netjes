// renderDocument and inlineScriptHashes, which netjes/testing exports: a page's whole document, rendered from its
// props as the Node sidecar renders it for a crawler, and the hashes of the inline scripts in it. The server builds
// the payload the sidecar renders; documentPayload builds one here from the pages map and the test's options, by the
// server's rules for the route and the segments (RouteTable and PageRenderer in src/Netjes). The two are checked
// against the same cases, test/fixtures/segments/cases.json, so a change to either rule fails a suite until both agree.
import { htmlSafeJson } from './deferred.ts';
import type { DocumentHead, Params } from './payload.ts';
import { documentPayload } from './segments.ts';
export { documentPayload } from './segments.ts';

/** What {@link renderDocument} renders a page with: what the server would send with it. */
export type RenderDocumentOptions = {
  /** The page's props, as its C# loader sends them. A Promise anywhere in them is a `Page.Defer` value. */
  props?: Record<string, unknown>;
  /** The route values, as `useParams()` returns them: a string per segment, an array per catch-all. Default none. */
  params?: Params;
  /** The page's URL, its path and query. Default `/`. */
  url?: string;
  /**
   * The props of each layout's C# layout loader, by the layout's file, such as `app/blog/layout.tsx`. A Promise in
   * them is a `Page.Defer` value. A layout that is not named here gets none.
   */
  layouts?: Record<string, Record<string, unknown>>;
  /** What the server sends as the shared props (`UseSharedProps`). Default `null`. */
  shared?: unknown;
  /**
   * The page's status. Default 200, or the status the server gives the file: 404 for a not-found file, 403 for a
   * forbidden one, 401 for an unauthorized one and 500 for an error or global-error one.
   */
  status?: number;
  /** A Content-Security-Policy nonce, which goes on every script and stylesheet, as for a policy with `{nonce}`. */
  nonce?: string;
  /** The `lang` of `<html>`. Default `en`, as `NetjesOptions.Lang`. */
  lang?: string;
  /** What `usePublicConfig()` reads, as the `Netjes:PublicConfig` section. */
  publicConfig?: Record<string, unknown>;
  /**
   * The page packages the app mounts, by npm name, each at its prefix as `MapPagePackage` takes it:
   * `{ '@acme/help-center': '/(marketing)/help' }`. Their files in the pages map go into the app's folders under the
   * prefix, so an app page in a package's folder renders inside the package's layouts, and the payload's `mounts` gives
   * each one's URL for the page's `params`. A package that `netjes({ packages })` does not list has its pages in `app`.
   */
  mounts?: Record<string, string>;
  /**
   * The page files, keyed `/app/...` as `import.meta.glob` keys them, and a page package's `/<npm name>/<its pages
   * folder>/...`. Default: the app's and the listed packages', from the `netjes()` plugin.
   */
  modules?: Record<string, () => Promise<unknown>>;
  /** Stops the render, which then rejects with the signal's reason: for a page that waits on a Promise that never settles. */
  signal?: AbortSignal;
  /**
   * The links to the app's metadata files (`favicon.ico`, `icon*`, `apple-icon*`, the manifest) the server would send,
   * which the document writes in its head. Default none.
   */
  head?: DocumentHead;
  /** The server's `NetjesOptions.SiteUrl`, the base relative metadata URLs resolve against. Default none. */
  siteUrl?: string;
};

/** The options {@link documentPayload} reads, with any Promise in the props already a placeholder. */
type DocumentOptions = Omit<RenderDocumentOptions, 'modules' | 'signal'>;

function isThenable(value: unknown): value is PromiseLike<unknown> {
  if ((typeof value !== 'object' && typeof value !== 'function') || value === null) return false;
  return typeof (value as { then?: unknown }).then === 'function';
}

function isPlainObject(value: unknown): value is Record<string, unknown> {
  if (typeof value !== 'object' || value === null) return false;
  const prototype: unknown = Object.getPrototypeOf(value);
  return prototype === Object.prototype || prototype === null;
}

/** A JSON value with each Promise in it, at any depth, replaced by a `Page.Defer` placeholder; `values` keeps the Promises by id. */
function withPlaceholders(value: unknown, values: Map<string, PromiseLike<unknown>>): unknown {
  if (isThenable(value)) {
    const id = `d${values.size}`;
    values.set(id, value);
    // Read once the document renders; until then a rejection is not an unhandled one.
    Promise.resolve(value).catch(() => {});
    return { $netjes: 'deferred', id };
  }
  if (Array.isArray(value)) return value.map((item: unknown) => withPlaceholders(item, values));
  return isPlainObject(value) ? placeholdersIn(value, values) : value;
}

function placeholdersIn(props: Record<string, unknown>, values: Map<string, PromiseLike<unknown>>): Record<string, unknown> {
  // Keys are defined, not assigned, so a "__proto__" key stays a key.
  return Object.fromEntries(Object.entries(props).map(([key, item]) => [key, withPlaceholders(item, values)]));
}

async function text(stream: AsyncIterable<unknown>): Promise<string> {
  const decoder = new TextDecoder();
  let html = '';
  for await (const chunk of stream) {
    html += chunk instanceof Uint8Array ? decoder.decode(chunk, { stream: true }) : decoder.decode() + String(chunk);
  }
  return html + decoder.decode();
}

/**
 * Renders a page's whole document, from `<!DOCTYPE html>` to `</html>`, as the Node sidecar renders it for a crawler:
 * the page from `page`, a file of the pages map such as `app/blog/[slug]/page.tsx`, inside the layouts the server
 * would wrap it in, with the head, Netjes's inline scripts and the payload. It waits for every Suspense boundary, and
 * a Promise in the props or in a layout's props is a `Page.Defer` value: rendered in place once it resolves, left as its
 * Suspense fallback when it rejects. The build's stylesheets and scripts, development styles and an antiforgery token
 * are left out, and no C# runs: the props come from `options`. Runs in Vitest's node environment, with the `netjes()`
 * plugin, which provides the pages map, the app's folder and the query shell, also when `modules` is given.
 */
export async function renderDocument(page: string, options: RenderDocumentOptions = {}): Promise<string> {
  const { modules, signal, props, layouts, ...rest } = options;
  // Before the first await, so that a Promise that has failed already gets its handler before Node looks for one.
  const values = new Map<string, PromiseLike<unknown>>();
  const sent: DocumentOptions = {
    ...rest,
    props: placeholdersIn(props ?? {}, values),
    ...(layouts
      ? { layouts: Object.fromEntries(Object.entries(layouts).map(([file, layoutProps]) => [file, placeholdersIn(layoutProps, values)])) }
      : {}),
  };
  // A form's server action, the query client and the router's first URL take their browser path where these exist.
  if (typeof window !== 'undefined' || typeof document !== 'undefined') {
    throw new Error(
      'netjes: renderDocument renders a page as the Node sidecar does, without a DOM. ' +
        "Put '// @vitest-environment node' at the top of the test file.",
    );
  }
  signal?.throwIfAborted();
  const app = await import('virtual:netjes/pages');
  const pages = modules ?? app.pages;
  const payload = documentPayload(page, sent, Object.keys(pages), app.appDir, app.packages);
  // Loaded here, so that component tests, which import netjes/testing too, never load react-dom/server.
  const { createServerRenderer } = await import('./server-render.tsx');
  const stream = await createServerRenderer(pages).renderToStream(htmlSafeJson(payload), {
    waitForAll: true,
    deferred: (id) => values.get(id) ?? new Promise<never>(() => {}),
    ...(signal ? { signal } : {}),
  });
  return text(stream);
}

/** JavaScript MIME type essences: a script element whose type is one of them, in any case, runs as a classic script. */
const JAVASCRIPT_TYPES = new Set([
  'application/ecmascript',
  'application/javascript',
  'application/x-ecmascript',
  'application/x-javascript',
  'text/ecmascript',
  'text/javascript',
  'text/javascript1.0',
  'text/javascript1.1',
  'text/javascript1.2',
  'text/javascript1.3',
  'text/javascript1.4',
  'text/javascript1.5',
  'text/jscript',
  'text/livescript',
  'text/x-ecmascript',
  'text/x-javascript',
]);

/** The other script types whose inline text a browser checks against a policy's script sources. */
const OTHER_SCRIPT_TYPES = new Set(['module', 'importmap', 'speculationrules']);

/** A script element: its start tag's attributes (quoted values can hold a `>`) and its text, up to `</script`. */
const SCRIPT = /<script(?=[\s/>])((?:"[^"]*"|'[^']*'|[^'">])*)>([\s\S]*?)<\/script(?=[\s/>])[^>]*>/gi;
const ATTRIBUTE = /([^\s"'>/=]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'=<>`]+)))?/g;

const asciiLowerCase = (text: string) => text.replace(/[A-Z]/g, (letter) => letter.toLowerCase());

function attributesOf(source: string): Map<string, string> {
  const attributes = new Map<string, string>();
  for (const [, name = '', double, single, bare] of source.matchAll(ATTRIBUTE)) {
    const key = asciiLowerCase(name);
    // As in HTML, the first of two attributes with one name counts.
    if (!attributes.has(key)) attributes.set(key, double ?? single ?? bare ?? '');
  }
  return attributes;
}

/** Whether a browser runs an inline script element with these attributes, by HTML's rules for its type. */
function runs(attributes: Map<string, string>): boolean {
  const type = attributes.get('type');
  const language = attributes.get('language');
  const typeString =
    type === '' || (type === undefined && !language)
      ? 'text/javascript'
      : type === undefined
        ? `text/${language ?? ''}`
        : type.replace(/^[\t\n\f\r ]+|[\t\n\f\r ]+$/g, '');
  const kind = asciiLowerCase(typeString);
  if (JAVASCRIPT_TYPES.has(kind)) return !attributes.has('nomodule');
  return OTHER_SCRIPT_TYPES.has(kind);
}

async function hashSource(script: string): Promise<string> {
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(script)));
  let bytes = '';
  for (const byte of digest) bytes += String.fromCharCode(byte);
  return `'sha256-${btoa(bytes)}'`;
}

/**
 * The hash-sources, `'sha256-…'` in their quotes, of the inline scripts in `html` that a browser runs and checks
 * against a Content-Security-Policy's script sources: each script element without `src` whose type a browser runs
 * (none, a JavaScript type, `module`, `importmap` or `speculationrules`), with text. Each hash is listed once, in the
 * order of the first script with it. Data blocks such as the page payload (`application/json`) are left out.
 */
export async function inlineScriptHashes(html: string): Promise<string[]> {
  const scripts: string[] = [];
  for (const [, tag = '', body = ''] of html.matchAll(SCRIPT)) {
    const attributes = attributesOf(tag);
    if (attributes.has('src') || !runs(attributes)) continue;
    // The HTML parser turns each CR LF, and each CR on its own, into LF before the script sees its text.
    const script = body.replace(/\r\n?/g, '\n');
    // A browser checks an empty script against no policy, since it does not run it.
    if (script !== '') scripts.push(script);
  }
  return [...new Set(await Promise.all(scripts.map(hashSource)))];
}
