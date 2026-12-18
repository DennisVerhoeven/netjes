import { expect, test, type Page } from '@playwright/test';
import { createProject, register } from './helpers.ts';

async function project(page: Page) {
  await register(page, 'Instant');
  const slug = await createProject(page, 'Fast board');
  return { path: `/projects/${slug}`, card: page.getByRole('link', { name: /Fast board/ }) };
}

test('the project layout arrives before its board', async ({page}) => {
  const {path,card} = await project(page);
  // Pass through the real response up to the last layout. Hold the page line until the heading is visible.
  await page.evaluate(path => {
    const original = window.fetch;
    window.fetch = async (...args) => {
      const response = await original(...args);
      if (new URL(response.url).pathname !== path || !response.body) return response;
      const release = new Promise<void>(resolve => window.addEventListener('show-board', () => resolve(), {once:true}));
      const lines = (await response.text()).trim().split('\n');
      const body = new ReadableStream({
        async start(controller) {
          for (const line of lines) {
            if (JSON.parse(line).kind !== 'layout') await release;
            controller.enqueue(new TextEncoder().encode(line + '\n'));
          }
          controller.close();
        },
      });
      return new Response(body, {headers:response.headers});
    };
  }, path);
  await card.click();
  await expect(page.getByRole('heading', {name:'Fast board',level:1})).toBeVisible();
  await expect(page.locator('[data-netjes-loading]')).toBeVisible();
  await expect(page.getByLabel('New task in Todo')).toHaveCount(0);
  await page.evaluate(() => window.dispatchEvent(new Event('show-board')));
  await expect(page.getByLabel('New task in Todo')).toBeVisible();
});

test('a whole response can set cookies and a failed visit restores the task draft', async ({page}) => {
  const {path,card} = await project(page);
  await card.click();
  const draft = page.getByLabel('New task in Todo');
  await draft.fill('Half written');
  let release!: () => void;
  const held = new Promise<void>(resolve => { release = resolve; });
  let fail = true;
  await page.route(url => url.pathname === path + '/settings', async route => {
    await held;
    if (fail) return route.fulfill({status:503,body:'Unavailable'});
    const response = await route.fetch();
    expect(response.headers()['content-type']).toContain('application/json');
    await route.fulfill({response, headers:{...response.headers(),'set-cookie':'visited=yes; Path=/'}});
  });
  const members = page.getByRole('navigation',{name:'Project',exact:true}).getByRole('link',{name:'Members'});
  await members.dispatchEvent('click');
  await expect(page.locator('[data-netjes-loading]')).toBeVisible();
  release();
  await expect(draft).toBeVisible();
  await expect(draft).toHaveValue('Half written');
  await expect(page).toHaveURL(new RegExp(path+'$'));
  fail = false;
  await members.dispatchEvent('click');
  await expect(page.getByRole('list',{name:'Members'})).toBeVisible();
  expect((await page.context().cookies()).some(c => c.name === 'visited')).toBe(true);
});

test('a project link gives feedback before the response, and Back cancels it', async ({page}) => {
  const {path,card} = await project(page);
  let release!: () => void;
  const held = new Promise<void>(resolve => { release = resolve; });
  await page.route(url => url.pathname === path, async route => {
    await held;
    await route.continue().catch(() => {});
  });
  await card.dispatchEvent('click');
  await expect(page.locator('[data-netjes-loading]')).toBeVisible();
  await expect(page).toHaveURL(new RegExp(path+'$'));
  await page.goBack();
  release();
  await expect(card).toBeVisible();
  await expect(page).toHaveURL(/\/projects$/);
});

test('the same project opens as a document without JavaScript', async ({page,browser}) => {
  const {path} = await project(page);
  const context = await browser.newContext({javaScriptEnabled:false,storageState:await page.context().storageState()});
  try {
    const plain = await context.newPage();
    await plain.goto(new URL(path,page.url()).href);
    await expect(plain.getByLabel('New task in Todo')).toBeVisible();
  } finally {
    await context.close();
  }
});
