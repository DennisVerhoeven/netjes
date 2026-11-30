import { describe, expect, it, vi } from 'vitest';
import { MissingModuleError, ModuleLoadError, createModuleLoader } from '../src/modules.ts';

const Page = () => null;
const Layout = () => null;

describe('createModuleLoader', () => {
  it('loads the page and segment files by root-relative file name', async () => {
    const loader = createModuleLoader({
      '/app/page.tsx': async () => ({ default: Page }),
      '/app/layout.tsx': async () => ({ default: Layout }),
    });

    const modules = await loader.loadRoute({ page: 'app/page.tsx', segments: [{ id: 'app', layout: 'app/layout.tsx' }] });

    expect(modules.page).toBe(Page);
    expect(modules.segments).toEqual([{ id: 'app', Layout }]);
  });

  it("loads a page package's files by their ids, which the page module map keys with a leading /", async () => {
    const loader = createModuleLoader({
      '/@acme/help-center/app/page.tsx': async () => ({ default: Page }),
      '/@acme/help-center/app/layout.tsx': async () => ({ default: Layout }),
    });

    const modules = await loader.loadRoute({
      page: '@acme/help-center/app/page.tsx',
      segments: [{ id: 'app/help', layout: '@acme/help-center/app/layout.tsx' }],
    });

    expect(modules).toEqual({ page: Page, segments: [{ id: 'app/help', Layout }] });
    await expect(loader.load('@acme/help-center/app/new/page.tsx')).rejects.toMatchObject({
      name: 'MissingModuleError',
      file: '@acme/help-center/app/new/page.tsx',
    });
  });

  it('imports each module once', async () => {
    const importer = vi.fn(async () => ({ default: Page }));
    const loader = createModuleLoader({ '/app/page.tsx': importer });

    await loader.load('app/page.tsx');
    await loader.load('app/page.tsx');

    expect(importer).toHaveBeenCalledTimes(1);
  });

  it('reports files that are not in the build', async () => {
    const loader = createModuleLoader({});

    await expect(loader.load('app/new/page.tsx')).rejects.toBeInstanceOf(MissingModuleError);
  });

  it('names the file and says why, in the browser, when a module fails to load', async () => {
    const thrown = new ReferenceError('missingThing is not defined');
    const loader = createModuleLoader(
      {
        '/app/page.tsx': async () => {
          throw thrown;
        },
      },
      { nameFailedImports: true },
    );

    const error = await loader.load('app/page.tsx').catch((reason: unknown) => reason);

    expect(error).toBeInstanceOf(ModuleLoadError);
    expect(error).toMatchObject({ file: 'app/page.tsx', cause: thrown });
    expect((error as Error).message).toBe('netjes: app/page.tsx could not be loaded (missingThing is not defined)');
  });

  it('rejects modules without a default component export', async () => {
    const loader = createModuleLoader({ '/app/page.tsx': async () => ({ Page }) });

    await expect(loader.load('app/page.tsx')).rejects.toThrow(/default export/);
  });

  it('allows a route without a page module', async () => {
    const loader = createModuleLoader({});

    expect(await loader.loadRoute({ page: null, segments: [] })).toEqual({ page: null, segments: [] });
  });

  it("reads a layout's and a page's viewport export, from real modules, beside no metadata", async () => {
    const loader = createModuleLoader({
      '/app/layout.tsx': () => import('./fixtures/viewport/layout.tsx'),
      '/app/page.tsx': () => import('./fixtures/viewport/page.tsx'),
    });

    const route = await loader.loadRoute({ page: 'app/page.tsx', segments: [{ id: 'app', layout: 'app/layout.tsx' }] });

    expect(route.segments[0]?.viewport).toEqual({ themeColor: '#123456', initialScale: 1, userScalable: false });
    expect(route.segments[0]?.metadata).toBeUndefined();
    expect(route.pageViewport).toEqual({ viewportFit: 'cover' });
    expect(loader.viewportOf('app/layout.tsx')).toEqual(route.segments[0]?.viewport);
  });
});
