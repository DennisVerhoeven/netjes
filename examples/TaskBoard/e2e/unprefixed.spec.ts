import { expect, test } from '@playwright/test';
import { build } from 'vite';
import { resolve } from 'node:path';

test('unprefixed visits keep the localized shell above the destination loading state', async ({page}) => {
  // Exercise the real client entry with a separate page map and document configuration.
  const bundle = await build({
    configFile:false, logLevel:'error',
    resolve:{alias:{'virtual:netjes/pages':resolve('e2e/locale-pages.tsx')}},
    plugins:[{
      name:'locale-fixture',
      resolveId(id) { if (id === 'virtual:netjes/query' || id === '@vitejs/plugin-react/preamble') return '\0'+id; },
      load(id) { if (id.startsWith('\0virtual:netjes/query')) return 'export const QueryShell = ({children}) => children';
        if (id === '\0@vitejs/plugin-react/preamble') return ''; },
    }],
    build:{write:false, rolldownOptions:{input:resolve('../../packages/netjes/dist/client-entry.js')}},
  });
  const result = Array.isArray(bundle) ? bundle[0] : bundle;
  if (!result || !('output' in result)) throw new Error('Missing client bundle');
  const script = result.output[0].code;
  const group = 'app/[culture]/(world)';
  const payload = (name:string) => ({
    kind:'page',version:'1',url:'/base/'+name,basePath:'/base',locale:'en',route:'/[culture]/'+name,
    page:group+'/'+name+'/page.tsx',params:{culture:'en'},props:{},shared:{},status:200,
    segments:[{id:'app/[culture]',loading:'app/[culture]/loading.tsx'},
      {id:group,layout:group+'/layout.tsx',depth:1},{id:group+'/'+name,loading:group+'/'+name+'/loading.tsx'}],
  });
  const initial = {...payload('home'),document:{lang:'en',assets:{stylesheets:[],modulePreloads:[],scripts:[]},
    clientRender:true,localeParameter:'culture',unprefixedLocales:['en','nl']}};
  await page.route('**/base/home', r=>r.fulfill({contentType:'text/html',body:
    `<script id="__NETJES_DATA__" type="application/json">${JSON.stringify(initial)}</script><script type="module" src="/client.js"></script>`}));
  await page.route('**/client.js', r=>r.fulfill({contentType:'text/javascript',body:script}));
  await page.goto('/base/home');
  await expect(page.getByRole('heading')).toHaveText('home');
  const shell = page.getByRole('navigation');
  await shell.evaluate(node=>{node.scrollTop=86;});
  for (const name of ['store','guide']) {
    let release!: () => void;
    const held = new Promise<void>(resolve=>{release=resolve;});
    await page.route('**/base/'+name, async route=>{await held; await route.fulfill({json:payload(name)});});
    const link = page.getByRole('link',{name});
    await link.focus();
    await link.press('Enter');
    try {
      await expect(page.locator('[data-netjes-loading]')).toHaveText('Waiting '+name);
      await expect(shell).toBeVisible();
      await expect(link).toBeFocused();
      expect(await shell.evaluate(node=>node.scrollTop)).toBe(86);
    } finally { release(); }
    await expect(page.getByRole('heading')).toHaveText(name);
  }
});
