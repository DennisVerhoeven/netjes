import { spawn, type ChildProcess } from 'node:child_process';
import { once } from 'node:events';
import { expect, test } from '@playwright/test';

const origin = process.env.DEPOT_TAB_URL!;

async function start(directory: string) {
  const server = spawn('dotnet', ['Depot.dll', '--urls', origin], {
    cwd: directory, stdio: 'inherit', env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Production' },
  });
  const signal = AbortSignal.timeout(30_000);
  try {
    while (server.exitCode === null) {
      signal.throwIfAborted();
      const response = await fetch(origin + '/health', { signal }).catch(() => undefined);
      if (response?.ok) return server;
    }
    throw new Error('Depot stopped before becoming healthy');
  } catch (error) {
    await stop(server);
    throw error;
  }
}

async function stop(server: ChildProcess) {
  if (server.exitCode === null && server.signalCode === null && server.kill()) await once(server, 'exit');
}

test('open documents through upgrade and return', async ({ context }) => {
  const first = process.env.DEPOT_FIRST!;
  const second = process.env.DEPOT_SECOND!;
  let server = await start(first);
  try {
    const page = await context.newPage();
    await page.goto(origin + '/account');
    await page.getByLabel('Password').fill('parcel');
    await page.getByRole('button', { name: 'Sign in' }).click();
    await expect(page).toHaveURL(origin + '/account');
    for (const target of [second, first]) {
      const form = await context.newPage();
      await form.goto(origin + '/account');
      const text = target === second ? 'At the gate' : 'At the door';
      await form.getByLabel('Delivery note').fill(text);
      const link = page.getByRole('link', { name: 'Parcel details' });
      await expect(link).toBeVisible();
      await stop(server);
      server = await start(target);
      const navigation = page.waitForRequest(request => request.headers()['x-netjes-data'] === '1');
      const document = page.waitForRequest(request => request.isNavigationRequest());
      await link.click();
      await navigation;
      expect((await document).url()).toBe(origin + '/account/details');
      await expect(page.getByRole('heading', { name: 'Parcel details' })).toBeVisible();
      await form.getByRole('button', { name: 'Save note' }).click();
      await expect(form.getByText('Saved note: ' + text, { exact: true })).toBeVisible();
      await form.close();
      await page.goto(origin + '/account');
      if (target === second && process.env.DEPOT_INSTANT === 'true') {
        const input = page.getByLabel('Delivery note');
        await input.fill('Unsent');
        // Hold the loader response until Back cancels the navigation.
        let release!: () => void;
        const held = new Promise<void>(resolve => { release = resolve; });
        await page.route('**/account/details*', async route => {
          await held;
          await route.abort();
        });
        try {
          await link.click();
          await expect(page.getByText('Loading parcel details', { exact: true })).toBeVisible();
          await page.goBack();
          await expect(input).toHaveValue('Unsent');
        } finally {
          release();
          await page.unrouteAll({ behavior: 'wait' });
        }
      }
    }
  } finally {
    await stop(server);
  }
});
