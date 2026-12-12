// @ts-check
// The Netjes sidecar: renders pages for the .NET server over loopback HTTP. Started and supervised by NodeSidecar.cs.
//   development: hosts the Vite dev server (HMR for the browser) and renders with fresh modules on every request.
//   production:  renders with the prebuilt dist/server/server-entry.js.
// Protocol: POST /render with the HTML-safe page payload JSON as body -> 200 text/html, streamed from the moment the
// shell is ready (or once everything is, with X-Netjes-Wait-All: 1), or 500 {"error":{message,stack}} in plain text
// (no terminal colours) if the shell fails. GET /health -> 200 at once, without a body read. In production the parent
// pings a process that has answered no render for a while; any answer will do, and a process that sends nothing back
// within the render timeout (at least 5 s) is killed and restarted. Every request must carry the X-Netjes-Token the
// parent passed in NETJES_TOKEN. Renders are aborted when the caller disconnects, when the shell is not ready after
// NETJES_RENDER_TIMEOUT_MS, or when the whole stream takes longer than NETJES_STREAM_TIMEOUT_MS. Reads lines on stdin:
// `stopping`, which the parent sends in development once the app begins to stop, makes the Vite dev server let go of
// its port and end its connections, while renders go on. Exits when stdin closes (or on SIGTERM or SIGINT), after
// letting go of the Vite port first.
// Startup: prints NETJES_READY {"port","viteOrigin"} on stdout once it listens. A Vite port that is taken is tried
// again for up to VITE_PORT_WAIT_MS, after a line on stdout that says so. When the Vite dev server does not start, it
// prints NETJES_FAILED and exits with code 1: {"reason":"vite-port-in-use","port"} when its port is still taken, and
// {"reason":"vite-failed","message","code"} for anything else, such as an error in vite.config or a package it imports
// that is not installed (message in plain text; code is the error's when it has one, such as ERR_MODULE_NOT_FOUND, or
// MODULE_NOT_FOUND from a CommonJS config).
import { readFileSync } from 'node:fs';
import http from 'node:http';
import { createRequire } from 'node:module';
import path from 'node:path';
import { createInterface } from 'node:readline';
import { pipeline } from 'node:stream/promises';
import { setTimeout as sleep } from 'node:timers/promises';
import { pathToFileURL } from 'node:url';

const mode = process.env.NETJES_MODE === 'development' ? 'development' : 'production';
const root = process.env.NETJES_ROOT ?? process.cwd();
const token = process.env.NETJES_TOKEN ?? '';
// Without a token the guard below would accept a request that sends an empty X-Netjes-Token header.
if (!token) throw new Error('NETJES_TOKEN is required: the sidecar is started by Netjes, which sets it');
// Page code runs in this process; it has no business knowing the token.
delete process.env.NETJES_TOKEN;
const renderTimeoutMs = Number(process.env.NETJES_RENDER_TIMEOUT_MS ?? 15_000);
const streamTimeoutMs = Number(process.env.NETJES_STREAM_TIMEOUT_MS ?? 60_000);
const vitePort = Number(process.env.NETJES_VITE_PORT ?? 5173);
// How long the Vite dev server waits for its port when something has it, and how often it tries the port meanwhile.
// dotnet watch starts an app again while the process of the one before may still have the port: that process lets go
// of it as soon as it hears that its app is stopping, or when its stdin closes (below). A port that something else
// keeps is reported once the wait is over.
const VITE_PORT_WAIT_MS = 5_000;
const VITE_PORT_RETRY_MS = 100;
const MAX_BODY_BYTES = 16 * 1024 * 1024;
const CSS_FILE = /\.(css|less|sass|scss|styl|stylus|pcss|postcss|sss)$/;
// Terminal escape sequences (ECMA-48): CSI, as ESC [ or its one-character form (colours, as in Vite's code frames, which
// it colours in a pipe too), strings such as OSC (links), and the other escapes (a cursor save, say). An error page
// shows them as text, and a log file keeps them as such. Not Node's stripVTControlCharacters, which after ESC 7 (that
// cursor save) can take the next letter too. NodeSidecar.cs strips this process's output with the same pattern.
const TERMINAL_ESCAPES = /(?:\u001b\[|\u009b)[0-?]*[ -/]*[@-~]|\u001b[\]PX^_][^\u0007\u001b]*(?:\u0007|\u001b\\)|\u001b[ -/]*[0-~]/g;

/** @param {string} text */
const plainText = (text) => text.replace(TERMINAL_ESCAPES, '');

/** @typedef {{ signal: AbortSignal, waitForAll?: boolean, deferred?: (id: string) => PromiseLike<unknown> }} RenderOptions */
/**
 * The netjes plugin's development API (vite/plugin.mjs).
 * @typedef {{ rescanPages(): void, pageUrl(id: string): string | null, unlistedPackage(id: string): string | null }} NetjesDevApi
 */
/** @type {(data: string, options: RenderOptions) => Promise<string>} */
let render;
/** @type {((data: string, options: RenderOptions) => Promise<import('node:stream').Readable>) | undefined} */
let renderToStream;
/** @type {typeof import('../src/server-entry.tsx').renderMetadataImage} */
let renderMetadataImage;
let imageRendering = false;
/** @type {import('vite').ViteDevServer | undefined} */
let vite;
/**
 * The connections to the Vite dev server (a browser's requests, its HMR socket), which releaseVitePort ends.
 * @type {Set<import('node:net').Socket>}
 */
const viteSockets = new Set();

/**
 * Says why the Vite dev server did not start, for .NET to report in a line of its own (Node's report of an uncaught
 * error would bury it under its stack trace), and exits.
 * @param {Record<string, unknown>} failed
 * @returns {Promise<never>}
 */
async function failStartup(failed) {
  await new Promise((resolve) => process.stdout.write(`NETJES_FAILED ${JSON.stringify(failed)}\n`, resolve));
  process.exit(1);
}

/** @param {unknown} error */
const viteFailed = (error) =>
  failStartup({
    reason: 'vite-failed',
    message: plainText(error instanceof Error ? error.message : String(error)),
    code: error instanceof Error && 'code' in error && typeof error.code === 'string' ? error.code : undefined,
  });

/** @returns {Promise<typeof import('vite')>} */
async function loadVite() {
  let entry;
  try {
    entry = createRequire(path.join(root, 'package.json')).resolve('vite');
  } catch (error) {
    if (!(error instanceof Error && 'code' in error && error.code === 'MODULE_NOT_FOUND')) throw error;
    return import('vite');
  }
  // These helpers ship with the dev sidecar. The production build copies only this script.
  const { findPackage } = await import('../cli/packages.mjs');
  const { satisfies } = await import('../cli/info.mjs');
  const manifest = findPackage(root, 'vite');
  const version = manifest ? JSON.parse(readFileSync(manifest, 'utf8')).version : undefined;
  const range = JSON.parse(readFileSync(new URL('../package.json', import.meta.url), 'utf8')).peerDependencies.vite;
  if (!satisfies(version, range, { strict: true })) {
    console.warn(`netjes: the app's Vite (${version ?? 'unknown version'}) is outside the supported range (${range}); using the Vite resolved from netjes.`);
    return import('vite');
  }
  return import(pathToFileURL(entry).href);
}

if (mode === 'development') {
  const origin = process.env.NETJES_VITE_ORIGIN ?? `http://localhost:${vitePort}`;
  /** @type {import('vite').ViteDevServer} */
  let dev;
  try {
    const { createServer } = await loadVite();
    dev = await createServer({
      root,
      appType: 'custom',
      clearScreen: false,
      server: { port: vitePort, strictPort: true, origin, host: process.env.NETJES_VITE_HOST || undefined },
    });
  } catch (error) {
    // It exits, so dev is set from here on.
    dev = await viteFailed(error);
  }
  vite = dev;
  dev.httpServer?.on('connection', (/** @type {import('node:net').Socket} */ socket) => {
    viteSockets.add(socket);
    socket.once('close', () => viteSockets.delete(socket));
  });
  /**
   * Starts the dev server listening. Vite adds a listener for the server's 'listening' event each time; a start that
   * fails leaves it behind, and it goes, so that trying the port again and again (below) does not pile them up.
   */
  const listen = async () => {
    const httpServer = dev.httpServer;
    const before = new Set(httpServer?.listeners('listening'));
    try {
      await dev.listen();
    } catch (error) {
      for (const listener of httpServer?.listeners('listening') ?? []) {
        if (!before.has(listener)) httpServer?.off('listening', /** @type {(...args: unknown[]) => void} */ (listener));
      }
      throw error;
    }
  };
  const waitUntil = performance.now() + VITE_PORT_WAIT_MS;
  for (let waiting = false; ; ) {
    try {
      await listen();
      break;
    } catch (error) {
      if (!(error instanceof Error && error.message === `Port ${vitePort} is already in use`)) await viteFailed(error);
      // Still taken: most often another app's Vite dev server. .NET names the port and how to move it.
      if (performance.now() >= waitUntil) await failStartup({ reason: 'vite-port-in-use', port: vitePort });
      if (!waiting) {
        waiting = true;
        console.log(
          `netjes: port ${vitePort} is in use; waiting up to ${VITE_PORT_WAIT_MS / 1000}s for it, in case the app that ran before is still stopping`,
        );
      }
      await sleep(VITE_PORT_RETRY_MS);
    }
  }
  const netjes = /** @type {NetjesDevApi | undefined} */ (dev.config.plugins.find((plugin) => plugin.name === 'netjes')?.api);
  /** @param {unknown} error @returns {error is Error & { file: string }} */
  const isMissingModule = (error) => error instanceof Error && error.name === 'MissingModuleError' && 'file' in error && typeof error.file === 'string';
  /**
   * Says what to do when the missing file is of an installed page package that the Vite config does not list.
   * @param {Error & { file: string }} error
   */
  const withPackageHint = (error) => {
    const name = netjes?.unlistedPackage(error.file);
    if (!name) return error;
    const message = `${error.message}: add '${name}' to netjes({ packages }) in ${path.basename(dev.config.configFile ?? 'vite.config.ts')}`;
    error.stack = error.stack?.replace(error.message, message);
    error.message = message;
    return error;
  };
  /**
   * Runs a render with the server entry. .NET routes a page file as soon as its own watcher sees it, but the page
   * module map changes only when Vite's watcher reports a page file, which for this one can be much later (a file it
   * missed is reported once something else changes in its folder) or never (a folder Vite does not watch). A render
   * that names a file the map lacks has the plugin build the map again from the files on disk, and runs once more.
   * @template T
   * @param {(entry: Awaited<ReturnType<typeof dev.ssrLoadModule>>) => Promise<T>} run
   */
  const withServerEntry = async (run) => {
    try {
      return await run(await dev.ssrLoadModule('netjes/server-entry'));
    } catch (error) {
      if (!netjes || !isMissingModule(error)) throw error;
      netjes.rescanPages();
      try {
        return await run(await dev.ssrLoadModule('netjes/server-entry'));
      } catch (again) {
        throw isMissingModule(again) ? withPackageHint(again) : again;
      }
    }
  };
  renderMetadataImage = async (kind, input) => {
    const entry = await dev.ssrLoadModule('netjes/server-entry');
    return entry.renderMetadataImage ? entry.renderMetadataImage(kind, input) : { status: 404 };
  };
  render = async (data, options) => {
    const styled = await withDevStyles(dev, data, netjes);
    return withServerEntry((entry) => entry.render(styled, options));
  };
  renderToStream = async (data, options) => {
    const styled = await withDevStyles(dev, data, netjes);
    return withServerEntry((entry) => entry.renderToStream(styled, options));
  };
} else {
  const entry = process.env.NETJES_SERVER_ENTRY;
  if (!entry) throw new Error('NETJES_SERVER_ENTRY is not set');
  ({ render, renderToStream, renderMetadataImage } = await import(pathToFileURL(entry).href));
}

/**
 * Inlines the CSS imported by the page and its segment files, so the server-rendered page is styled before the client
 * script runs. Vite's client adopts these <style data-vite-dev-id> tags and keeps them updated through HMR: each CSS
 * module sets its tag's text to its own as it loads, before hydration. The files are found in the SSR environment,
 * which rendered the page, and their text comes from the client environment's build, which that module carries
 * (clientCss): React then hydrates the text the server rendered. A page package's files are loaded by the URLs of
 * their real paths, which the plugin knows; a file of a package the plugin does not list is left to the render, which
 * says what to do.
 * @param {import('vite').ViteDevServer} server
 * @param {string} data
 * @param {NetjesDevApi | undefined} netjes
 */
async function withDevStyles(server, data, netjes) {
  const payload = JSON.parse(data);
  /** @type {Array<Record<string, unknown>>} */
  const segments = payload.segments ?? [];
  const files = [...segments.flatMap((s) => [s.layout, s.template, s.loading, s.error]), payload.page].filter(
    (file) => typeof file === 'string',
  );
  const environment = server.environments.ssr;
  /** @type {Map<string, string>} */
  const styles = new Map();
  /** @type {Set<string>} */
  const seen = new Set();

  /** @param {import('vite').EnvironmentModuleNode | undefined} node */
  async function collect(node) {
    if (!node?.id || seen.has(node.id)) return;
    seen.add(node.id);
    if (node.file && CSS_FILE.test(node.file) && !node.id.includes('?')) {
      styles.set(node.file, await clientCss(server, node));
      return;
    }
    for (const imported of node.importedModules) await collect(imported);
  }

  for (const file of files) {
    const url = netjes ? netjes.pageUrl(file) : `/${file}`;
    if (url === null) continue;
    await server.ssrLoadModule(url);
    await collect(await environment.moduleGraph.getModuleByUrl(url));
  }
  if (styles.size === 0) return data;
  payload.document.devStyles = [...styles].map(([id, css]) => ({ id, css }));
  return JSON.stringify(payload).replace(/[<>&\u2028\u2029]/g, (c) => `\\u${c.charCodeAt(0).toString(16).padStart(4, '0')}`);
}

/** How a CSS module in the client environment declares the text it sets: this, then the text as a JSON string. */
const CLIENT_CSS_LINE = 'const __vite__css = ';
/** Whether a module without that line, or without a JSON string on it, has been reported: once per process. */
let clientCssMissing = false;

/**
 * A CSS file's text as Vite's client sets it in the page: the string that the file's module in the client environment
 * declares and passes to updateStyle. The browser imports that module and gets it from the same cache, until an edit
 * invalidates it; a module that does not accept its own updates, and that no browser has loaded yet, is built again
 * for the browser (below). The SSR environment's `?inline` build is a second build of the file, which a plugin with
 * state of its own in each environment, as Tailwind CSS has, can make differently. A module without that line, or with
 * something other than a JSON string after it, from a Vite or a plugin that writes it otherwise, gets the `?inline`
 * build all the same, and a warning.
 * @param {import('vite').ViteDevServer} server
 * @param {import('vite').EnvironmentModuleNode} node
 */
async function clientCss(server, node) {
  const client = server.environments.client;
  const built = await client.transformRequest(node.url);
  const module = await client.moduleGraph.getModuleByUrl(node.url);
  if (module && module.importers.size === 0 && module.isSelfAccepting === false) {
    // Nothing in the client environment imports the module, so no browser has loaded a page with it, and the module
    // does not accept its own updates, as a CSS Modules file's does not. Vite would take an edit to the file for one
    // that no page can apply, and reload every open page, where without this read the module would not be there and
    // the edit would reach no browser. So that it still reaches none, the module counts as not yet analyzed, where Vite
    // stops an update, and its build is dropped: Vite builds it again for the browser that loads the page, and learns
    // from that build how the module takes updates.
    client.moduleGraph.invalidateModule(module);
    module.isSelfAccepting = undefined;
  }
  // By lines, not with a regular expression: JSON.stringify leaves U+2028 and U+2029 in a string, and `.` stops at both.
  const line = built?.code.split('\n').find((text) => text.startsWith(CLIENT_CSS_LINE));
  const css = line === undefined ? undefined : jsonString(line.slice(CLIENT_CSS_LINE.length));
  if (css !== undefined) return css;
  if (!clientCssMissing) {
    clientCssMissing = true;
    const unread = line === undefined ? 'has no line that starts with' : 'has no JSON string after';
    console.warn(
      `netjes: Vite's client module for ${node.url} ${unread} "${CLIENT_CSS_LINE}", so development pages inline the ` +
        "SSR build of their CSS: it can differ from the browser's build, which Vite's client puts in its place once " +
        "the page's scripts run. Logged once, for the first such file.",
    );
  }
  const inline = await server.ssrLoadModule(`${node.url}?inline`);
  return String(inline.default);
}

/**
 * @param {string} json
 * @returns {string | undefined} The string `json` holds, or undefined when it holds no string.
 */
function jsonString(json) {
  try {
    const value = JSON.parse(json);
    return typeof value === 'string' ? value : undefined;
  } catch {
    return undefined;
  }
}

/**
 * Page.Defer values per render, as .NET posts them to /resolve. Values may arrive before the render asks for them;
 * entries nobody claims are dropped after the stream timeout.
 * @typedef {{ promise: Promise<unknown>, resolve: (value: unknown) => void, reject: (error: Error) => void }} Pending
 * @type {Map<string, { values: Map<string, Pending>, timer: NodeJS.Timeout }>}
 */
const renders = new Map();

/** @param {string} renderId */
function renderEntry(renderId) {
  let entry = renders.get(renderId);
  if (!entry) {
    const timer = setTimeout(() => renders.delete(renderId), streamTimeoutMs + 5_000);
    timer.unref();
    entry = { values: new Map(), timer };
    renders.set(renderId, entry);
  }
  return entry;
}

/** @param {string} renderId @param {string} id */
function pendingValue(renderId, id) {
  const { values } = renderEntry(renderId);
  let pending = values.get(id);
  if (!pending) {
    /** @type {(value: unknown) => void} */
    let resolve = () => {};
    /** @type {(error: Error) => void} */
    let reject = () => {};
    const promise = new Promise((res, rej) => {
      resolve = res;
      reject = rej;
    });
    promise.catch(() => {});
    pending = { promise, resolve, reject };
    values.set(id, pending);
  }
  return pending;
}

/** @param {string} renderId */
function forgetRender(renderId) {
  const entry = renders.get(renderId);
  if (!entry) return;
  clearTimeout(entry.timer);
  renders.delete(renderId);
}

/** @param {http.IncomingMessage} req */
async function readBody(req) {
  /** @type {Buffer[]} */
  const chunks = [];
  let size = 0;
  for await (const chunk of req) {
    size += chunk.length;
    if (size > MAX_BODY_BYTES) throw new Error('payload too large');
    chunks.push(chunk);
  }
  return Buffer.concat(chunks).toString('utf8');
}

const server = http.createServer(async (req, res) => {
  if (req.headers['x-netjes-token'] !== token) {
    res.writeHead(403).end();
    return;
  }
  if (req.method === 'GET' && req.url === '/health') {
    res.writeHead(200, { 'content-type': 'text/plain' }).end('ok');
    return;
  }
  if (req.method === 'POST' && req.url === '/resolve') {
    try {
      const { renderId, id, value, error } = JSON.parse(await readBody(req));
      if (typeof renderId !== 'string' || typeof id !== 'string') throw new Error('renderId and id are required');
      const pending = pendingValue(renderId, id);
      // An empty error is a failure whose message .NET withheld (error details are off): the render gets a stand-in
      // marked as one, as the browser does (src/errors.ts), and hands the browser an empty error again.
      if (error === '') pending.reject(Object.assign(new Error('Something went wrong'), { withheld: true }));
      else if (typeof error === 'string') pending.reject(new Error(error));
      else pending.resolve(value);
      res.writeHead(204).end();
    } catch (error) {
      res.writeHead(400, { 'content-type': 'text/plain' }).end(error instanceof Error ? error.message : String(error));
    }
    return;
  }
  if (req.method === 'POST' && (req.url === '/image' || req.url === '/image-info')) {
    if (!renderMetadataImage) {
      res.writeHead(404).end();
      return;
    }
    const kind = req.url === '/image' ? 'image' : 'image-info';
    let body;
    try {
      body = JSON.parse(await readBody(req));
    } catch {
      res.writeHead(400).end();
      return;
    }
    // Keep the slot even when the caller disconnects, so work never overlaps. An arbitrary generator promise
    // cannot be cancelled, so recycle the process if it does not stop by the render deadline.
    if (kind === 'image' && imageRendering) {
      res.writeHead(503, { 'retry-after': '1' }).end();
      return;
    }
    let timer;
    if (kind === 'image') {
      imageRendering = true;
      timer = setTimeout(() => {
        process.stderr.write(`netjes: generated social image timed out after ${renderTimeoutMs}ms; exiting so the sidecar can restart\n`,
          () => process.exit(1));
      }, renderTimeoutMs);
    }
    try {
      const result = await renderMetadataImage(kind, body);
      res.writeHead(result.status, result.type ? { 'content-type': result.type } : {}).end(result.body);
    } catch (error) {
      console.error('netjes: generated social image failed', error);
      res.writeHead(500).end();
    } finally {
      if (timer) {
        clearTimeout(timer);
        imageRendering = false;
      }
    }
    return;
  }
  if (req.method !== 'POST' || req.url !== '/render') {
    res.writeHead(404).end();
    return;
  }
  // Stop rendering once nobody is waiting for the result: the caller went away or the time is up.
  const controller = new AbortController();
  // Waiting for everything (crawlers) includes the slow Suspense boundaries, so it gets the stream's time limit.
  const waitForAll = req.headers['x-netjes-wait-all'] === '1';
  const shellTimeoutMs = waitForAll ? streamTimeoutMs : renderTimeoutMs;
  let timer = setTimeout(() => controller.abort(new Error(`Rendering timed out after ${shellTimeoutMs}ms`)), shellTimeoutMs);
  res.on('close', () => {
    if (!res.writableFinished) controller.abort(new Error('The caller stopped waiting for the render'));
  });
  const renderId = typeof req.headers['x-netjes-render-id'] === 'string' ? req.headers['x-netjes-render-id'] : undefined;
  /** @type {RenderOptions} */
  const options = { signal: controller.signal, waitForAll };
  if (renderId) {
    options.deferred = (id) => pendingValue(renderId, id).promise;
    res.on('close', () => forgetRender(renderId));
  }
  try {
    const data = await readBody(req);
    if (!renderToStream) {
      const html = await render(data, options);
      res.writeHead(200, { 'content-type': 'text/html; charset=utf-8' }).end(html);
      return;
    }
    const stream = await renderToStream(data, options);
    // The shell is out; what is left may take longer (Suspense boundaries), up to the stream timeout.
    clearTimeout(timer);
    timer = setTimeout(() => controller.abort(new Error(`Streaming timed out after ${streamTimeoutMs}ms`)), streamTimeoutMs);
    res.writeHead(200, { 'content-type': 'text/html; charset=utf-8', 'x-accel-buffering': 'no' });
    try {
      await pipeline(stream, res);
    } catch (error) {
      if (!controller.signal.aborted) console.error('netjes: streaming failed', error);
      res.destroy();
    }
  } catch (error) {
    const err = error instanceof Error ? error : new Error(String(error));
    vite?.ssrFixStacktrace(err);
    const message = plainText(err.message);
    const stack = err.stack === undefined ? undefined : plainText(err.stack);
    // The .NET span that asked for this render (W3C trace context), to find it next to the request's trace.
    const trace = req.headers.traceparent ? ` traceparent=${req.headers.traceparent}` : '';
    console.error(`netjes: render failed${trace}\n${stack ?? message}`);
    if (!res.destroyed) {
      res.writeHead(500, { 'content-type': 'application/json' }).end(JSON.stringify({ error: { message, stack } }));
    }
  } finally {
    clearTimeout(timer);
  }
});

server.listen(0, '127.0.0.1', () => {
  const address = server.address();
  const port = typeof address === 'object' && address ? address.port : 0;
  const viteOrigin = vite ? (vite.config.server.origin ?? `http://localhost:${vitePort}`) : null;
  process.stdout.write(`NETJES_READY ${JSON.stringify({ port, viteOrigin })}\n`);
});

/**
 * Stops the Vite dev server listening, so that its port is free for the app that replaces this one, and ends the
 * connections browsers have to it: their Vite client then waits for a dev server to answer on the port again, and
 * reloads the page. Renders go on, since they load modules through Vite and not over its port. Once is enough.
 */
function releaseVitePort() {
  const httpServer = vite?.httpServer;
  if (!httpServer?.listening) return;
  // The port is free once close returns; the connections are not waited for.
  httpServer.close();
  for (const socket of viteSockets) socket.destroy();
}

async function shutdown() {
  // The port first: Vite's own close comes to its HTTP server last.
  releaseVitePort();
  server.close();
  await vite?.close();
  process.exit(0);
}

// A promise rejected by page code without a handler would otherwise kill every render in flight.
process.on('unhandledRejection', (reason) => console.error('netjes: unhandled promise rejection', reason));

// What the parent says, a line at a time. `stopping`: the app has begun to stop, and may take a while to finish the
// requests it has (in development; NodeSidecar.cs). The app that replaces it needs the Vite dev server's port now.
createInterface({ input: process.stdin }).on('line', (line) => {
  if (line.trim() === 'stopping') releaseVitePort();
});
// The parent keeps our stdin open for as long as it lives; EOF means it is gone. Ahead of the handlers Vite adds for
// the same events, which close the dev server with its port last.
process.stdin.prependListener('end', shutdown);
process.stdin.resume();
process.prependListener('SIGTERM', shutdown);
process.on('SIGINT', shutdown);
