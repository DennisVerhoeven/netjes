import net from 'node:net';
import { type Page, expect, test } from '@playwright/test';
import { isMarked, markWindow, watchForErrors, watchForViolations } from './helpers.ts';

// The Blog as an installed app: its service worker (sw.ts, built to /sw.js) keeps the home page and the docs, and shows
// them without a network. These specs run against the production server only (a worker is not built in development),
// in a browser context of their own each, so a test's worker and stored pages never reach another's.
//
// Nothing here waits for a time to pass: a test waits for the worker to control the page, then for the stored copy it
// needs to be in Cache Storage, which is the signal that the page was kept.

/**
 * Waits until the app's worker is activated (its install and activate work is done, so it makes no more caches of its
 * own) and controls this page.
 */
async function controlled(page: Page) {
  await page.evaluate(async () => {
    const workers = navigator.serviceWorker;
    // Listen first: a worker that claims the page as it activates says so once.
    const changed = new Promise<void>((resolve) => workers.addEventListener('controllerchange', () => resolve(), { once: true }));
    const registration = await workers.ready;
    while (registration.active && registration.active.state !== 'activated') {
      const worker = registration.active;
      await new Promise<void>((resolve) => worker.addEventListener('statechange', () => resolve(), { once: true }));
    }
    if (!workers.controller) await changed;
  });
}

/**
 * The page's clock, which a test can move on. Playwright's own fake clock cannot be used: it also replaces
 * `performance.getEntriesByType`, which then returns nothing, and the page's entry reads the navigation entry for the
 * worker's `netjes-stored` mark. This moves `Date` only, and keeps the offset in the tab's session storage, which
 * a reload keeps.
 */
async function movableClock(page: Page) {
  await page.addInitScript(() => {
    const key = '__netjesClockOffset';
    const offset = () => {
      try {
        return Number(sessionStorage.getItem(key)) || 0;
      } catch {
        return 0;
      }
    };
    const Native = Date;
    window.Date = new Proxy(Native, {
      construct: (target, args, newTarget) => Reflect.construct(target, args.length === 0 ? [target.now() + offset()] : args, newTarget),
      apply: (target) => new Native(target.now() + offset()).toString(),
      get: (target, property) => (property === 'now' ? () => target.now() + offset() : Reflect.get(target, property, target)),
    });
  });
}

/** Moves the page's clock on by `ms` from now on, in this document and in every one the tab loads after it. */
const moveClock = (page: Page, ms: number) => page.evaluate((ms) => sessionStorage.setItem('__netjesClockOffset', String(ms)), ms);

/** Whether the navigation that loaded this document carries the worker's mark for a stored copy. */
const servedFromStore = (page: Page) =>
  page.evaluate(() => {
    const [navigation] = performance.getEntriesByType('navigation') as PerformanceNavigationTiming[];
    return navigation?.serverTiming.some((timing) => timing.name === 'netjes-stored') ?? false;
  });

/**
 * What the worker keeps for the visitor, as `document:<path>` and `payload:<path>`. The page caches are named
 * `netjes-offline:<scope>:pages:<visitor>:<id>`, and the keys inside them hold the page's URL.
 */
async function stored(page: Page): Promise<string[]> {
  return page.evaluate(async () => {
    const prefix = `netjes-offline:${location.origin}/:pages:`;
    const found: string[] = [];
    for (const name of await caches.keys()) {
      if (!name.startsWith(prefix)) continue;
      for (const request of await (await caches.open(name)).keys()) {
        const url = new URL(request.url);
        const target = url.searchParams.get('url');
        if (target) found.push(`${url.pathname.split('/').pop()}:${new URL(target).pathname}`);
      }
    }
    return found;
  });
}

const pageCaches = (page: Page) =>
  page.evaluate(async () => (await caches.keys()).filter((name) => name.startsWith(`netjes-offline:${location.origin}/:pages:`)));

const kept = (page: Page, entry: string) => expect.poll(() => stored(page), { timeout: 20_000 }).toContain(entry);

/**
 * Opens the home page and the docs online, so the worker has kept: the home page's document and payload, and the first
 * doc's payload and document. The first opted-in page after a first visit is asked for once more in the background
 * before it is kept, so each step waits for what it needs.
 */
async function keepHomeAndDocs(page: Page) {
  await page.goto('/');
  await markWindow(page);
  await controlled(page);
  await page.reload();
  await markWindow(page);
  await kept(page, 'document:/');
  await page.getByRole('link', { name: 'Read the docs' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Introduction' })).toBeVisible();
  await kept(page, 'payload:/docs/introduction');
  await page.reload();
  await markWindow(page);
  await kept(page, 'document:/docs/introduction');
}

// The Blog posts its Web Vitals to /_netjes/vitals, and that beacon fails while the browser is offline.
const vitalsBeacon = (url: URL) => url.pathname === '/_netjes/vitals';

test.describe('offline pages', () => {
  test('a client navigation to a stored page renders it, in the same window', async ({ page, context }) => {
    const errors = watchForErrors(page, vitalsBeacon);
    const violations = await watchForViolations(page);
    await keepHomeAndDocs(page);
    await page.goto('/');
    await markWindow(page);

    await context.setOffline(true);
    await page.getByRole('link', { name: 'Read the docs' }).click();

    await expect(page.getByRole('heading', { level: 1, name: 'Introduction' })).toBeVisible();
    await expect(page).toHaveURL(/\/docs\/introduction$/);
    // The window the spec marked is still there, so this was the router and not a full page load.
    expect(await isMarked(page)).toBe(true);
    expect(errors).toEqual([]);
    expect(violations).toEqual([]);
  });

  test('a hard reload of a stored page hydrates, under the nonce-based policy', async ({ page, context }) => {
    const errors = watchForErrors(page, vitalsBeacon);
    const violations = await watchForViolations(page);
    await keepHomeAndDocs(page);

    await context.setOffline(true);
    // The answer the browser got is the stored copy, with the policy the server sent it under: a copy without it
    // would hydrate too, and nothing would be checked.
    const response = await page.reload();
    await markWindow(page);

    const policy = response?.headers()['content-security-policy'] ?? '';
    expect(policy).toMatch(/script-src 'nonce-[^']+' 'strict-dynamic'/);
    expect(policy).toContain("worker-src 'self'");
    await expect(page.getByRole('heading', { level: 1, name: 'Introduction' })).toBeVisible();
    // The worker marks a stored document it serves, which the page's entry reads to take its data as old as it is.
    expect(await servedFromStore(page)).toBe(true);
    expect(errors).toEqual([]);
    expect(violations).toEqual([]);
  });

  test('a stored page counts as old as it is: its data refetches once the connection is back, on a client navigation and on a hard reload', async ({
    page,
    context,
  }) => {
    await movableClock(page);
    await keepHomeAndDocs(page);
    await page.goto('/');
    await markWindow(page);
    // Ten minutes later, by the page's clock, offline: far past the query's stale time of a minute.
    const tenMinutes = 10 * 60_000;
    const later = Date.now() + tenMinutes;
    await moveClock(page, tenMinutes);
    await context.setOffline(true);

    // A client navigation to the stored payload: its query is seeded from the copy, which is old.
    await page.getByRole('link', { name: 'Read the docs' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'Introduction' })).toBeVisible();
    await expect(page.getByText('Edition 2026.11')).toBeVisible();
    expect(await isMarked(page)).toBe(true);
    const refetchedAfterNavigation = page.waitForRequest((request) => request.url().endsWith('/api/docs/edition'));
    await context.setOffline(false);
    await refetchedAfterNavigation;

    // A hard reload of the stored document, on the same clock, with the worker's mark on it (the entry reads the mark
    // from the navigation timing, which is why the clock above leaves `performance` alone).
    await context.setOffline(true);
    await page.reload();
    await markWindow(page);
    expect(await servedFromStore(page)).toBe(true);
    // The clock the page runs on is still the later one after the reload.
    expect(await page.evaluate(() => Date.now())).toBeGreaterThan(later - 60_000);
    await expect(page.getByText('Edition 2026.11')).toBeVisible();
    const refetchedAfterReload = page.waitForRequest((request) => request.url().endsWith('/api/docs/edition'));
    await context.setOffline(false);
    await refetchedAfterReload;
  });

  test('a page that was never stored shows the fallback, and so does a stored page after the saved pages are removed', async ({ page, context }) => {
    await keepHomeAndDocs(page);

    await context.setOffline(true);
    await page.goto('/about');
    await expect(page.getByRole('heading', { level: 1, name: 'You are offline' })).toBeVisible();

    await context.setOffline(false);
    await page.goto('/docs/introduction');
    await markWindow(page);
    await page.getByRole('button', { name: 'Remove saved pages' }).click();
    await expect(page.getByText('Saved pages removed.')).toBeVisible();
    // Nothing of the app's pages is left once it said so; the assets and the fallback stay.
    expect(await pageCaches(page)).toEqual([]);

    await context.setOffline(true);
    await page.goto('/docs/introduction');
    await expect(page.getByRole('heading', { level: 1, name: 'You are offline' })).toBeVisible();
    await page.goto('/');
    await expect(page.getByRole('heading', { level: 1, name: 'You are offline' })).toBeVisible();
  });

  test("the Cache API behaves as the worker's design counts on", async ({ page }) => {
    await page.goto('/about');
    // The worker's install and activation make caches of their own: let them finish before the lists are compared.
    await controlled(page);
    const name = `netjes-offline-check:${Math.random().toString(36).slice(2)}`;
    const absent = `netjes-offline-check:absent:${Math.random().toString(36).slice(2)}`;

    const facts = await page.evaluate(
      async ({ name, absent }) => {
        // OA1: a cache opened before its delete keeps working, and nothing reaches it by name afterwards.
        const old = await caches.open(name);
        const deleted = await caches.delete(name);
        await old.put('/offline-check', new Response('written through the old handle'));
        const hasAfterPut = await caches.has(name);
        const keysAfterPut = await caches.keys();
        // OA2: opening an absent name creates an empty cache.
        const reopened = await caches.open(name);
        const reopenedEntries = (await reopened.keys()).length;
        const hasReopened = await caches.has(name);
        await caches.delete(name);
        // OA3: looking in a cache that is absent creates nothing.
        const before = await caches.keys();
        const match = await caches.match('/offline-check', { cacheName: absent });
        const after = await caches.keys();
        return { deleted, hasAfterPut, listed: keysAfterPut.includes(name), reopenedEntries, hasReopened, match, unchanged: JSON.stringify(before) === JSON.stringify(after), created: after.includes(absent) };
      },
      { name, absent },
    );

    expect(facts).toEqual({
      deleted: true,
      hasAfterPut: false,
      listed: false,
      reopenedEntries: 0,
      hasReopened: true,
      match: undefined,
      unchanged: true,
      created: false,
    });
  });

  test('a server that cannot be reached while the browser is online keeps the page and says so', async ({ page, baseURL }) => {
    // The Blog's own server stays up for the other specs: this one browses through a proxy of its own, and closing the
    // proxy is the server going away.
    const proxy = await startProxy(new URL(baseURL ?? ''));
    try {
      await page.goto(`${proxy.origin}/docs/introduction`);
      await markWindow(page);
      await controlled(page);
      await page.reload();
      await markWindow(page);
      await kept(page, 'document:/docs/introduction');
      await page.getByRole('banner').getByRole('link', { name: 'Netjes Blog' }).click();
      await expect(page.getByRole('heading', { level: 1, name: /React on the page/ })).toBeVisible();
      await kept(page, 'payload:/');
      await page.getByRole('link', { name: 'Read the docs' }).click();
      await expect(page.getByRole('heading', { level: 1, name: 'Introduction' })).toBeVisible();
      await kept(page, 'payload:/docs/introduction');

      await proxy.close();

      // A stored page still opens, though the browser thinks it is online.
      await page.getByRole('banner').getByRole('link', { name: 'Netjes Blog' }).click();
      await expect(page.getByRole('heading', { level: 1, name: /React on the page/ })).toBeVisible();
      // A page that was never stored does not: the page stays, the address with it, and the app says so.
      await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Guestbook' }).click();
      await expect(page.getByRole('alert')).toHaveText('The server could not be reached. You are still on this page.');
      await expect(page.getByRole('heading', { level: 1, name: /React on the page/ })).toBeVisible();
      await expect(page).toHaveURL(`${proxy.origin}/`);
      expect(await isMarked(page)).toBe(true);
    } finally {
      await proxy.close();
    }
  });
});

/** A TCP proxy on a free port in front of `target`; `close()` drops every connection and stops listening. */
async function startProxy(target: URL) {
  const sockets = new Set<net.Socket>();
  const server = net.createServer((client) => {
    const upstream = net.connect({ host: target.hostname, port: Number(target.port) });
    sockets.add(client);
    sockets.add(upstream);
    const end = () => {
      client.destroy();
      upstream.destroy();
      sockets.delete(client);
      sockets.delete(upstream);
    };
    client.on('error', end);
    upstream.on('error', end);
    client.on('close', end);
    upstream.on('close', end);
    client.pipe(upstream);
    upstream.pipe(client);
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  const { port } = server.address() as net.AddressInfo;
  let closed: Promise<void> | undefined;
  return {
    origin: `http://127.0.0.1:${port}`,
    close: () =>
      (closed ??= new Promise<void>((resolve) => {
        for (const socket of sockets) socket.destroy();
        server.close(() => resolve());
      })),
  };
}
