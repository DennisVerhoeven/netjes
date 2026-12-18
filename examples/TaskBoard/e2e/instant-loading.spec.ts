import { expect, test, type Page } from '@playwright/test';
import { createProject, register } from './helpers.ts';

async function project(page: Page) {
  await register(page, 'Instant');
  const slug = await createProject(page, 'Fast board');
  return { path: `/projects/${slug}`, card: page.getByRole('list', { name: 'Your projects' }).getByRole('link', { name: /Fast board/ }) };
}

test('the project layout arrives before its board', async ({page}) => {
  const {card} = await project(page);
  const gate = crypto.randomUUID();
  await page.setExtraHTTPHeaders({ 'X-Board-Gate': gate });
  await card.click();
  await expect(page.getByRole('heading', {name:'Fast board',level:1})).toBeVisible();
  await expect(page.locator('[data-netjes-loading]')).toBeVisible();
  await expect(page.getByLabel('New task in Todo')).toHaveCount(0);
  const released = await page.request.post('/_test/release-board', {headers:{'X-Board-Gate': gate}});
  expect(released.ok()).toBe(true);
  await expect(page.getByLabel('New task in Todo')).toBeVisible();
});

test('a whole response can set cookies and a failed visit restores the task draft', async ({page}) => {
  const {path,card} = await project(page);
  await card.click();
  const draft = page.getByLabel('New task in Todo');
  await draft.fill('Half written');
  await draft.blur();
  let release!: () => void;
  const held = new Promise<void>(resolve => { release = resolve; });
  let fail = true;
  await page.route(url => url.pathname === path + '/settings', async route => {
    await held;
    if (fail) return route.fulfill({status:503,body:'Unavailable'});
    await route.continue();
  });
  const members = page.getByRole('navigation',{name:'Project',exact:true}).getByRole('link',{name:'Members'});
  await members.dispatchEvent('click');
  await expect(page.locator('[data-netjes-loading]')).toBeVisible();
  release();
  await expect(draft).toBeVisible();
  await expect(draft).toHaveValue('Half written');
  await expect(page).toHaveURL(new RegExp(path+'$'));
  fail = false;
  const whole = page.waitForResponse(response => new URL(response.url()).pathname === path + '/settings');
  await members.dispatchEvent('click');
  await expect(page.getByRole('list',{name:'Members'})).toBeVisible();
  expect((await whole).headers()['content-type']).toContain('application/json');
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

async function holdVisit(page: Page, path: string) {
  let release!: () => void;
  const held = new Promise<void>(resolve => { release = resolve; });
  await page.route(url => url.pathname === path, async route => {
    await held;
    await route.fulfill({ status: 503, body: 'Unavailable' }).catch(() => {}); // Back may have aborted it.
  });
  return release;
}

const membersLink = (page: Page) =>
  page.getByRole('navigation', { name: 'Project', exact: true }).getByRole('link', { name: 'Members' });

test('an edit after the click keeps the confirmation reachable', async ({ page }) => {
  const { path, card } = await project(page);
  await card.click();
  await page.getByLabel('New task in Todo').fill('Review');
  await page.getByRole('button', { name: 'Add task to Todo' }).click();
  await page.getByRole('list', { name: 'Todo', exact: true }).getByRole('link', { name: 'Review' }).click();
  const title = page.getByLabel('Title');
  await expect(title).toHaveValue('Review');

  const release = await holdVisit(page, path + '/settings');
  const now = new Date();
  await page.clock.install({ time: now });
  await page.clock.pauseAt(new Date(now.getTime() + 1000));
  const started = page.waitForRequest(request => new URL(request.url()).pathname === path + '/settings');
  await membersLink(page).dispatchEvent('click');
  await started;
  await title.fill('Edited');
  await page.clock.runFor(200);
  await expect(page.locator('[data-netjes-loading]')).toHaveCount(0);
  await page.clock.resume();
  await page.getByRole('link', { name: '← Board' }).click();
  const stay = page.getByRole('alertdialog').getByRole('button', { name: 'Keep editing' });
  await expect(stay).toBeVisible();
  await stay.click();
  await expect(stay).toBeHidden();
  release();
  await expect(title).toHaveValue('Edited');
});

test('a failed search restores focus and selection in the field', async ({ page }) => {
  const { path, card } = await project(page);
  await card.click();
  // Submit the focused field's own form to another page so it can show a preview.
  const draft = page.getByRole('searchbox', { name: 'Search' });
  await page.getByRole('button', { name: 'Apply' }).evaluate((button, url) => button.setAttribute('formaction', url), path + '/settings');
  await draft.fill('Half written');
  await draft.evaluate((input: HTMLInputElement) => input.setSelectionRange(2, 7, 'backward'));
  const release = await holdVisit(page, path + '/settings');
  await draft.press('Enter');
  await expect(page.locator('[data-netjes-loading]')).toBeVisible();
  release();
  await expect(draft).toBeFocused();
  expect(await draft.evaluate((input: HTMLInputElement) =>
    [input.selectionStart, input.selectionEnd, input.selectionDirection])).toEqual([2, 7, 'backward']);
});

test('rapid Back Forward Back during a slow visit leaves the matching page', async ({ page }) => {
  const { path, card } = await project(page);
  const release = await holdVisit(page, path);
  await card.dispatchEvent('click');
  await expect(page.locator('[data-netjes-loading]')).toBeVisible();
  await page.goBack();
  await page.goForward();
  expect(new URL(page.url()).pathname).toBe(path);
  await page.goBack();
  await expect(page).toHaveURL(/\/projects$/);
  await expect(card).toBeVisible();
  await expect(page.locator('[data-netjes-loading]')).toHaveCount(0);
  release();
});

async function scrollPage(page: Page, y: number) {
  await page.evaluate(async top => {
    const scrolled = new Promise<void>(resolve => window.addEventListener('scroll', () => resolve(), { once: true }));
    window.scrollTo(0, top);
    await scrolled;
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
  }, y);
  expect(await page.evaluate(() => window.scrollY)).toBe(y);
}

for (const outcome of ['arrival', 'failure']) {
  test(`a slow ${outcome} preserves the scroll position of each entry`, async ({ page }) => {
    const { path, card } = await project(page);
    await page.addStyleTag({ content: 'body { min-height: 4000px }' });
    await scrollPage(page, 1800);
    let release!: () => void;
    const held = new Promise<void>(resolve => { release = resolve; });
    await page.route(url => url.pathname === path, async route => {
      await held;
      if (outcome === 'failure') await route.fulfill({ status: 503 });
      else await route.continue();
    });
    await card.dispatchEvent('click');
    await expect(page.locator('[data-netjes-loading]')).toBeVisible();
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    expect(await page.evaluate(() => window.scrollY)).toBe(0);
    release();
    const board = page.getByLabel('New task in Todo');
    if (outcome === 'arrival') {
      await expect(board).toBeVisible();
      await scrollPage(page, 950);
      await page.goBack();
    }
    await expect(card).toBeVisible();
    await expect(page).toHaveURL(/\/projects$/);
    expect(await page.evaluate(() => window.scrollY)).toBe(1800);
    if (outcome === 'arrival') {
      await page.goForward();
      await expect(board).toBeVisible();
      expect(await page.evaluate(() => window.scrollY)).toBe(950);
    }
  });
}

test('a failed slow visit after Back keeps the page ahead', async ({page}) => {
  const {path, card} = await project(page);
  const ahead = await createProject(page, 'Next board');
  await page.getByRole('list', {name:'Your projects'}).getByRole('link', {name:/Next board/}).dispatchEvent('click');
  await expect(page.getByLabel('New task in Todo')).toBeVisible();
  await page.goBack();
  await expect(card).toBeVisible();
  const release = await holdVisit(page, path);
  await card.dispatchEvent('click');
  await expect(page.locator('[data-netjes-loading]')).toBeVisible();
  release();
  await expect(page.locator('[data-netjes-loading]')).toHaveCount(0);
  await expect(page).toHaveURL(/\/projects$/);
  await page.goForward();
  await expect(page).toHaveURL(new RegExp('/projects/' + ahead + '$'));
  await expect(page.getByLabel('New task in Todo')).toBeVisible();
});

for (const entry of ['Back', 'replacement', 'replacement without Navigation API', 'same-site replacement without Navigation API']) {
  test(`Forward still opens the page ahead after a slow visit fails following ${entry}`, async ({page}) => {
    const {path, card} = await project(page);
    const away = entry.startsWith('same-site') ? new URL('/away', page.url()).href : 'https://away.test/';
    const serveAway = () => page.route(away, route => route.fulfill({ contentType: 'text/html', body: '<h1>Away</h1>' }));
    await serveAway();
    await page.goto(away);
    await page.goBack();
    await expect(page.locator('html[data-netjes-hydrated]')).toBeAttached();
    if (entry !== 'Back') {
      if (entry.includes('without')) await page.addInitScript(() => Object.defineProperty(window, 'navigation', {value:undefined}));
      await page.evaluate(() => location.replace('/projects?new'));
      await page.waitForURL(/projects\?new$/);
      await expect(page.locator('html[data-netjes-hydrated]')).toBeAttached();
    }
    const release = await holdVisit(page, path);
    await card.dispatchEvent('click');
    await expect(page.locator('[data-netjes-loading]')).toBeVisible();
    release();
    await expect(page.locator('[data-netjes-loading]')).toHaveCount(0);
    await page.unrouteAll({behavior:'wait'});
    await serveAway();
    await page.goForward();
    await expect(page.getByRole('heading', {name:'Away'})).toBeVisible();
  });
}

for (const width of [390, 1440]) {
  test(`the first column stays in place at ${width}px`, async ({page}) => {
    await page.setViewportSize({width, height: 900});
    const {path, card} = await project(page);
    const headers = {'X-Board-Gate': crypto.randomUUID()};
    await page.setExtraHTTPHeaders(headers);
    let release!: () => void;
    const held = new Promise<void>(resolve => { release = resolve; });
    await page.route(url => url.pathname === path, async route => {
      await held;
      await route.continue();
    });
    const first = page.getByLabel('Loading', {exact:true}).locator('div.grid.content-start').first();
    await card.dispatchEvent('click');
    await expect(first).toBeVisible();
    const before = await first.boundingBox();
    release();
    await expect(page.getByRole('heading', {name:'Fast board',level:1})).toBeVisible();
    const early = await first.boundingBox();
    expect((await page.request.post('/_test/release-board', {headers})).ok()).toBe(true);
    const column = page.locator('section[aria-labelledby^=column-]').first();
    await expect(column).toBeVisible();
    const board = await column.boundingBox();
    for (const box of [before, early]) {
      expect.soft(box?.x).toBe(board?.x);
      expect.soft(box?.y).toBe(board?.y);
    }
  });
}
