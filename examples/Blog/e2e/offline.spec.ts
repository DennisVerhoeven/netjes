import net from 'node:net';
import { type Page, expect, test } from '@playwright/test';
import { isMarked, markWindow, watchForErrors, watchForViolations } from './helpers.ts';

// The Blog as an installed app: its service worker (sw.ts, built to /sw.js) keeps the home page and the docs, and shows
// them without a network. These specs run against the production server only (a worker is not built in development),
// in a browser context of their own each, so a test's worker and stored pages never reach another's.
//
// Nothing here waits for a time to pass: a test waits for the worker to control the page, then for the stored copy it
// needs to be in Cache Storage, which is the signal that the page was kept.

/** Waits until the app's worker is active and controls this page. */
async function controlled(page: Page) {
  await page.evaluate(async () => {
    const workers = navigator.serviceWorker;
    // Listen first: a worker that claims the page as it activates says so once.
    const changed = new Promise<void>((resolve) => workers.addEventListener('controllerchange', () => resolve(), { once: true }));
    await workers.ready;
    if (!workers.controller) await changed;
  });
}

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

test.describe('offline pages', () => {
  test('a client navigation to a stored page renders it, in the same window', async ({ page, context }) => {
    const errors = watchForErrors(page);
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
    const errors = watchForErrors(page);
    const violations = await watchForViolations(page);
    await keepHomeAndDocs(page);

    await context.setOffline(true);
    await page.reload();
    await markWindow(page);

    await expect(page.getByRole('heading', { level: 1, name: 'Introduction' })).toBeVisible();
    // The worker marks a stored document it serves, which the page's entry reads to take its data as old as it is.
    const timings = await page.evaluate(() => {
      const [navigation] = performance.getEntriesByType('navigation') as PerformanceNavigationTiming[];
      return navigation?.serverTiming.map((timing) => timing.name) ?? [];
    });
    expect(timings).toContain('netjes-stored');
    expect(errors).toEqual([]);
    expect(violations).toEqual([]);
  });

  test('a stored page counts as old as it is: its data refetches once the connection is back, on a client navigation and on a hard reload', async ({
    page,
    context,
  }) => {
    await page.clock.install();
    await keepHomeAndDocs(page);
    await page.goto('/');
    await markWindow(page);
    // Ten minutes later, by the page's clock, offline: far past the query's stale time of a minute.
    const later = new Date(Date.now() + 10 * 60_000);
    await page.clock.setSystemTime(later);
    await context.setOffline(true);

    // A client navigation to the stored payload: its query is seeded from the copy, which is old.
    await page.getByRole('link', { name: 'Read the docs' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'Introduction' })).toBeVisible();
    await expect(page.getByText('Edition 2026.11')).toBeVisible();
    expect(await isMarked(page)).toBe(true);
    const refetchedAfterNavigation = page.waitForRequest((request) => request.url().endsWith('/api/docs/edition'));
    await context.setOffline(false);
    await refetchedAfterNavigation;

    // A hard reload of the stored document, on the same clock.
    await context.setOffline(true);
    await page.reload();
    await markWindow(page);
    // The clock the page runs on is still the later one after the reload.
    expect(await page.evaluate(() => Date.now())).toBeGreaterThan(later.getTime() - 60_000);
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
