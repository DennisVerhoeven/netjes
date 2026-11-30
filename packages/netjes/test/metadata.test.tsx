// @vitest-environment node
import { renderToString } from 'react-dom/server';
import { describe, expect, it, vi } from 'vitest';
import { type HeadInfo, HeadContext, type Metadata, MetadataTags, type Viewport, resolveMetadata, resolveViewport, viewportContent } from '../src/metadata.tsx';
import { createModuleLoader } from '../src/modules.ts';
import type { PagePayload } from '../src/payload.ts';
import { RouterProvider } from '../src/router.tsx';

describe('resolveMetadata', () => {
  it('applies the nearest layout title template to the page title', () => {
    const root: Metadata = { title: { default: 'Acme', template: '%s · Acme' }, description: 'Root' };
    const blog: Metadata = { title: { template: '%s · Blog · Acme' } };

    expect(resolveMetadata([root, blog], { title: 'Hello' }).title).toBe('Hello · Blog · Acme');
    expect(resolveMetadata([root], {}).title).toBe('Acme');
    expect(resolveMetadata([root], { title: { absolute: 'Just this' } }).title).toBe('Just this');
    expect(resolveMetadata([root], { title: 'Hi' }).description).toBe('Root');
  });

  it('puts titles into templates literally, even with $ patterns in them', () => {
    expect(resolveMetadata([{ title: { template: '%s · Acme' } }], { title: 'Save $& more, $$ off' }).title).toBe('Save $& more, $$ off · Acme');
  });

  describe('title.default', () => {
    const root: Metadata = { title: { default: 'Site', template: '%s · Site' } };
    const docs: Metadata = { title: { default: 'Docs', template: '%s · Docs · Site' } };

    it("puts a nested layout's default title through the templates of the layouts above it, not its own", () => {
      expect(resolveMetadata([root, docs], {}).title).toBe('Docs · Site');
      expect(resolveMetadata([root, docs], { title: 'Intro' }).title).toBe('Intro · Docs · Site');
      expect(resolveMetadata([root, docs], { title: { absolute: 'Home' } }).title).toBe('Home');
      expect(resolveMetadata([root], {}).title).toBe('Site');
    });

    it("puts a page's default title through the templates above it", () => {
      expect(resolveMetadata([root, docs], { title: { default: 'Intro' } }).title).toBe('Intro · Docs · Site');
      expect(resolveMetadata([root], { title: { default: 'Intro' } }).title).toBe('Intro · Site');
    });

    it('puts a default title into a template literally, even with $ patterns in it', () => {
      const acme: Metadata = { title: { default: 'Acme', template: '%s · Acme' } };

      expect(resolveMetadata([acme, { title: { default: 'Save $& more, $$ off' } }], {}).title).toBe('Save $& more, $$ off · Acme');
      expect(resolveMetadata([acme], { title: { default: 'Save $& more, $$ off' } }).title).toBe('Save $& more, $$ off · Acme');
    });

    it('is used as it is where no template is above it', () => {
      expect(resolveMetadata([{ title: { default: 'Site' } }, { title: { default: 'Docs' } }], {}).title).toBe('Docs');
      expect(resolveMetadata([{ title: { default: 'Site' } }], { title: { default: 'Intro' } }).title).toBe('Intro');
      expect(resolveMetadata([], { title: { default: 'Intro' } }).title).toBe('Intro');
    });

    it('leaves a title.absolute out of every template, beside a default or not, on a layout or a page', () => {
      expect(resolveMetadata([root, { title: { absolute: 'Docs home' } }], {}).title).toBe('Docs home');
      expect(resolveMetadata([root, { title: { default: 'Docs', absolute: 'Docs home' } }], {}).title).toBe('Docs home');
      expect(resolveMetadata([root], { title: { default: 'Intro', absolute: 'Start here' } }).title).toBe('Start here');
    });

    it("keeps a C# loader's absolute title out of every template, as the payload carries it", () => {
      // PageMetadata.AbsoluteTitle travels as { title: { absolute } }; a string title from C# goes through the template.
      expect(resolveMetadata([root, { title: { template: '%s · Docs · Site' } }], { title: 'Intro' }, { title: { absolute: 'Users · Back office' } }).title).toBe('Users · Back office');
      expect(resolveMetadata([root, { title: { template: '%s · Docs · Site' } }], { title: 'Intro' }, { title: 'Users' }).title).toBe('Users · Docs · Site');
    });

    it('leaves the title from above alone when a layout sets only a template', () => {
      expect(resolveMetadata([root, { title: { template: '%s · Docs · Site' } }], {}).title).toBe('Site');
    });
  });

  // Two rules of title templates that differ from Next.js and that resolveMetadata alone decides; another, a layout's
  // template reaching the page in its own folder, is checked through the router below.
  describe('title templates, where Netjes differs from Next.js', () => {
    const root: Metadata = { title: { default: 'Site', template: '%s · Site' } };

    it('keeps the template from above for the titles below a layout whose title sets none', () => {
      expect(resolveMetadata([root, { title: 'Docs' }], { title: 'Intro' }).title).toBe('Intro · Site');
      expect(resolveMetadata([root, { title: { default: 'Docs' } }], { title: 'Intro' }).title).toBe('Intro · Site');
      expect(resolveMetadata([root, { title: { absolute: 'Docs' } }], { title: 'Intro' }).title).toBe('Intro · Site');
    });

    it('replaces only the first %s in a template', () => {
      expect(resolveMetadata([{ title: { template: '%s | %s' } }], { title: 'Intro' }).title).toBe('Intro | %s');
    });
  });

  it('lets the server metadata from C# override the files, field by field', () => {
    const resolved = resolveMetadata([{ title: { template: '%s · Acme' } }], { title: 'Post', description: 'static' }, { title: 'From C#' });

    expect(resolved.title).toBe('From C# · Acme');
    expect(resolved.description).toBe('static');
  });

  it('merges Open Graph from the layouts and the page', () => {
    const resolved = resolveMetadata(
      [{ openGraph: { siteName: 'Acme', type: 'website' } }],
      { openGraph: { title: 'Post', images: [{ url: '/og.png', width: 1200, height: 630 }] } },
    );

    expect(resolved.openGraph).toEqual({ siteName: 'Acme', type: 'website', title: 'Post', images: [{ url: '/og.png', width: 1200, height: 630 }] });
  });
});

describe('metadata exports and tags', () => {
  it('renders title, description, canonical, robots, Open Graph and Twitter tags in the head', async () => {
    const Layout = Object.assign(({ children }: { children: React.ReactNode }) => <div>{children}</div>, {});
    const modules = {
      '/app/layout.tsx': async () => ({
        default: Layout,
        metadata: { title: { default: 'Acme', template: '%s · Acme' }, openGraph: { siteName: 'Acme' } } satisfies Metadata,
      }),
      '/app/post/page.tsx': async () => ({
        default: () => <h1>Post</h1>,
        metadata: {
          title: 'Hello',
          description: 'A post',
          alternates: { canonical: 'https://acme.test/post' },
          robots: { index: false, follow: true },
          twitter: { card: 'summary_large_image', title: 'Hello on X', description: 'A post, briefly' },
        } satisfies Metadata,
      }),
    };
    const initial: PagePayload = {
      kind: 'page',
      route: '/post',
      page: 'app/post/page.tsx',
      segments: [{ id: 'app', layout: 'app/layout.tsx' }],
      props: {},
      params: {},
      shared: null,
      status: 200,
      url: '/post',
      version: 'v1',
      metadata: { openGraph: { images: [{ url: 'https://acme.test/og/hello.png' }] } },
    };
    const loader = createModuleLoader(modules);

    const html = renderToString(<RouterProvider initial={initial} initialModules={await loader.loadRoute(initial)} loader={loader} errorPage={null} />);

    expect(html).toContain('<title>Hello · Acme</title>');
    expect(html).toContain('<meta name="description" content="A post"/>');
    expect(html).toContain('<link rel="canonical" href="https://acme.test/post"/>');
    expect(html).toContain('<meta name="robots" content="noindex, follow"/>');
    expect(html).toContain('<meta property="og:title" content="Hello · Acme"/>');
    expect(html).toContain('<meta property="og:site_name" content="Acme"/>');
    expect(html).toContain('<meta property="og:image" content="https://acme.test/og/hello.png"/>');
    expect(html).toContain('<meta name="twitter:card" content="summary_large_image"/>');
    expect(html).toContain('<meta name="twitter:title" content="Hello on X"/>');
    expect(html).toContain('<meta name="twitter:description" content="A post, briefly"/>');
    // Filled in after the C# metadata is merged, so its Open Graph image is the Twitter one too.
    expect(html).toContain('<meta name="twitter:image" content="https://acme.test/og/hello.png"/>');
  });

  /** The page's HTML with `metadata` from C#, below a layout per entry of `layouts`, outermost first. */
  async function headFor(metadata: Metadata, layouts: Metadata[] = []): Promise<string> {
    const Layout = ({ children }: { children: React.ReactNode }) => <div>{children}</div>;
    const modules = {
      '/app/page.tsx': async () => ({ default: () => <h1>Home</h1> }),
      ...Object.fromEntries(layouts.map((layout, index) => [`/app/l${index}/layout.tsx`, async () => ({ default: Layout, metadata: layout })])),
    };
    const initial: PagePayload = {
      kind: 'page',
      route: '/',
      page: 'app/page.tsx',
      segments: layouts.map((_, index) => ({ id: `l${index}`, layout: `app/l${index}/layout.tsx` })),
      props: {},
      params: {},
      shared: null,
      status: 200,
      url: '/',
      version: 'v1',
      metadata,
    };
    const loader = createModuleLoader(modules);
    return renderToString(<RouterProvider initial={initial} initialModules={await loader.loadRoute(initial)} loader={loader} errorPage={null} />);
  }

  it('writes og:image:width, height and alt right after their image, in that order', async () => {
    const html = await headFor({
      openGraph: {
        images: [
          { url: 'https://acme.test/a.png', width: 1200, height: 630, alt: 'A "quoted" & <tagged> alt' },
          { url: 'https://acme.test/b.png' },
          { url: 'https://acme.test/c.png', alt: 'Only alt' },
        ],
      },
    });

    const tags = html.match(/<meta property="og:image[^>]*>/g);
    expect(tags).toEqual([
      '<meta property="og:image" content="https://acme.test/a.png"/>',
      '<meta property="og:image:width" content="1200"/>',
      '<meta property="og:image:height" content="630"/>',
      '<meta property="og:image:alt" content="A &quot;quoted&quot; &amp; &lt;tagged&gt; alt"/>',
      '<meta property="og:image" content="https://acme.test/b.png"/>',
      '<meta property="og:image" content="https://acme.test/c.png"/>',
      '<meta property="og:image:alt" content="Only alt"/>',
    ]);
  });

  it('takes an Open Graph image as a string, a URL or a descriptor, one or an array of them, and leaves out one without a URL, as Next.js does', async () => {
    const ogImages = async (images: NonNullable<Metadata['openGraph']>['images']) =>
      (await headFor({ openGraph: { images } })).match(/<meta property="og:image[^>]*>/g);

    expect(await ogImages('https://acme.test/a.png')).toEqual(['<meta property="og:image" content="https://acme.test/a.png"/>']);
    expect(await ogImages(new URL('https://acme.test/b.png'))).toEqual(['<meta property="og:image" content="https://acme.test/b.png"/>']);
    expect(await ogImages({ url: new URL('https://acme.test/c.png'), alt: 'C' })).toEqual([
      '<meta property="og:image" content="https://acme.test/c.png"/>',
      '<meta property="og:image:alt" content="C"/>',
    ]);
    expect(await ogImages(['https://acme.test/a.png', new URL('https://acme.test/b.png'), { url: 'https://acme.test/c.png', width: 1200 }])).toEqual([
      '<meta property="og:image" content="https://acme.test/a.png"/>',
      '<meta property="og:image" content="https://acme.test/b.png"/>',
      '<meta property="og:image" content="https://acme.test/c.png"/>',
      '<meta property="og:image:width" content="1200"/>',
    ]);
    expect(await ogImages(['', { url: '', alt: 'Nothing' }, 'https://acme.test/a.png'])).toEqual(['<meta property="og:image" content="https://acme.test/a.png"/>']);
  });

  it('writes twitter:image and twitter:image:alt for each Twitter image, strings included', async () => {
    const html = await headFor({
      twitter: { images: ['https://acme.test/plain.png', { url: 'https://acme.test/t.png', alt: 'Say "hi" & wave' }] },
    });

    const tags = html.match(/<meta name="twitter:image[^>]*>/g);
    expect(tags).toEqual([
      '<meta name="twitter:image" content="https://acme.test/plain.png"/>',
      '<meta name="twitter:image" content="https://acme.test/t.png"/>',
      '<meta name="twitter:image:alt" content="Say &quot;hi&quot; &amp; wave"/>',
    ]);
  });

  it('takes a Twitter image as a string, a URL or a descriptor, one or an array of them, and leaves out one without a URL, as Next.js does', async () => {
    const twitterImages = async (images: NonNullable<Metadata['twitter']>['images']) =>
      (await headFor({ twitter: { card: 'summary', images } })).match(/<meta name="twitter:image[^>]*>/g);

    expect(await twitterImages('https://acme.test/a.png')).toEqual(['<meta name="twitter:image" content="https://acme.test/a.png"/>']);
    expect(await twitterImages(new URL('https://acme.test/b.png'))).toEqual(['<meta name="twitter:image" content="https://acme.test/b.png"/>']);
    expect(await twitterImages({ url: new URL('https://acme.test/c.png'), alt: 'C' })).toEqual([
      '<meta name="twitter:image" content="https://acme.test/c.png"/>',
      '<meta name="twitter:image:alt" content="C"/>',
    ]);
    expect(await twitterImages([new URL('https://acme.test/b.png'), 'https://acme.test/a.png'])).toEqual([
      '<meta name="twitter:image" content="https://acme.test/b.png"/>',
      '<meta name="twitter:image" content="https://acme.test/a.png"/>',
    ]);
    expect(await twitterImages(['', { url: '', alt: 'Nothing' }, 'https://acme.test/a.png'])).toEqual(['<meta name="twitter:image" content="https://acme.test/a.png"/>']);
  });

  it('skips a null image or list of images, which an untyped page can pass, as Next.js does', async () => {
    const imageTags = (html: string) => html.match(/<meta (?:property|name)="(?:og|twitter):(?:image|card)[^>]*>/g);
    const untyped = (metadata: unknown) => headFor(metadata as Metadata);

    const html = await untyped({ openGraph: { siteName: 'Acme', images: null }, twitter: { images: [null, 'https://acme.test/t.png'] } });
    expect(html).toContain('<meta property="og:site_name" content="Acme"/>');
    expect(imageTags(html)).toEqual(['<meta name="twitter:card" content="summary_large_image"/>', '<meta name="twitter:image" content="https://acme.test/t.png"/>']);
    expect(imageTags(await untyped({ openGraph: { images: [null, 'https://acme.test/og.png'] }, twitter: { images: null } }))).toEqual([
      '<meta property="og:image" content="https://acme.test/og.png"/>',
      '<meta name="twitter:card" content="summary"/>',
      '<meta name="twitter:image" content="https://acme.test/og.png"/>',
    ]);
  });

  const twitterTags = (html: string) => html.match(/<meta name="twitter:[^>]*>/g);

  it('fills the Twitter card, title, description and images from Open Graph when there is no twitter metadata, as Next.js does', async () => {
    const html = await headFor({
      title: 'Hello',
      description: 'A post',
      openGraph: { title: 'Hello on OG', description: 'An OG post', images: [{ url: 'https://acme.test/og.png', width: 1200, height: 630, alt: 'OG alt' }] },
    });

    expect(twitterTags(html)).toEqual([
      '<meta name="twitter:card" content="summary_large_image"/>',
      '<meta name="twitter:title" content="Hello on OG"/>',
      '<meta name="twitter:description" content="An OG post"/>',
      '<meta name="twitter:image" content="https://acme.test/og.png"/>',
      '<meta name="twitter:image:alt" content="OG alt"/>',
    ]);
  });

  it('keeps the Twitter fields that are set and fills the rest from Open Graph, with the card from the Twitter images alone, as Next.js does', async () => {
    const layout: Metadata = { openGraph: { siteName: 'Acme', images: 'https://acme.test/og.png' }, twitter: { site: '@acme' } };

    expect(twitterTags(await headFor({ twitter: { title: 'On X' }, openGraph: { description: 'An OG post' } }, [layout]))).toEqual([
      '<meta name="twitter:card" content="summary"/>',
      '<meta name="twitter:site" content="@acme"/>',
      '<meta name="twitter:title" content="On X"/>',
      '<meta name="twitter:description" content="An OG post"/>',
      '<meta name="twitter:image" content="https://acme.test/og.png"/>',
    ]);
    expect(twitterTags(await headFor({ twitter: { description: 'On X', images: 'https://acme.test/x.png' } }, [layout]))).toEqual([
      '<meta name="twitter:card" content="summary_large_image"/>',
      '<meta name="twitter:site" content="@acme"/>',
      '<meta name="twitter:description" content="On X"/>',
      '<meta name="twitter:image" content="https://acme.test/x.png"/>',
    ]);
  });

  it('keeps an empty twitter.images, so no Open Graph image and a summary card, but fills an empty twitter.title, as Next.js does', async () => {
    const html = await headFor({ openGraph: { title: 'On OG', images: 'https://acme.test/og.png' }, twitter: { title: '', images: [] } });

    expect(twitterTags(html)).toEqual(['<meta name="twitter:card" content="summary"/>', '<meta name="twitter:title" content="On OG"/>']);
  });

  it('falls back to the page title, after its template, and description for the Twitter tags Open Graph does not set either', async () => {
    const html = await headFor({ title: 'Hello', description: 'A post' }, [{ title: { template: '%s · Acme' }, openGraph: { siteName: 'Acme' } }]);

    expect(twitterTags(html)).toEqual([
      '<meta name="twitter:card" content="summary"/>',
      '<meta name="twitter:title" content="Hello · Acme"/>',
      '<meta name="twitter:description" content="A post"/>',
    ]);
  });

  const siteLayout: Metadata = { title: { default: 'Site', template: '%s · Site' } };
  const docsLayout: Metadata = { title: { default: 'Docs', template: '%s · Docs · Site' } };

  it("writes a nested layout's default title through the template above it into the head", async () => {
    const html = await headFor({}, [siteLayout, docsLayout]);

    expect(html.match(/<title>[^<]*<\/title>/g)).toEqual(['<title>Docs · Site</title>']);
  });

  it("falls back to a nested layout's default title, as the template above made it, for the Open Graph and Twitter titles", async () => {
    const html = await headFor({ openGraph: { siteName: 'Site' } }, [siteLayout, docsLayout]);

    expect(html.match(/<meta (?:property|name)="(?:og|twitter):title"[^>]*>/g)).toEqual([
      '<meta property="og:title" content="Docs · Site"/>',
      '<meta name="twitter:title" content="Docs · Site"/>',
    ]);
  });

  it("applies a layout's title template to the page in the layout's own folder", async () => {
    const Layout = ({ children }: { children: React.ReactNode }) => <div>{children}</div>;
    const modules = {
      '/app/layout.tsx': async () => ({ default: Layout, metadata: siteLayout }),
      '/app/docs/layout.tsx': async () => ({ default: Layout, metadata: docsLayout }),
      '/app/docs/page.tsx': async () => ({ default: () => <h1>Intro</h1>, metadata: { title: 'Intro' } satisfies Metadata }),
    };
    const initial: PagePayload = {
      kind: 'page',
      route: '/docs',
      page: 'app/docs/page.tsx',
      segments: [
        { id: 'app', layout: 'app/layout.tsx' },
        { id: 'docs', layout: 'app/docs/layout.tsx' },
      ],
      props: {},
      params: {},
      shared: null,
      status: 200,
      url: '/docs',
      version: 'v1',
    };
    const loader = createModuleLoader(modules);

    const html = renderToString(<RouterProvider initial={initial} initialModules={await loader.loadRoute(initial)} loader={loader} errorPage={null} />);

    // Next.js applies a layout's template only to the segments below it: there this page is "Intro · Site".
    expect(html.match(/<title>[^<]*<\/title>/g)).toEqual(['<title>Intro · Docs · Site</title>']);
  });

  it('gives an empty Open Graph title or description the page title and description, and writes no empty one, as Next.js does', async () => {
    const titleTags = (html: string) => html.match(/<meta (?:property|name)="(?:og|twitter):(?:title|description)"[^>]*>/g);

    expect(titleTags(await headFor({ title: 'Page', description: 'A post', openGraph: { title: '', description: '' } }))).toEqual([
      '<meta property="og:title" content="Page"/>',
      '<meta property="og:description" content="A post"/>',
      '<meta name="twitter:title" content="Page"/>',
      '<meta name="twitter:description" content="A post"/>',
    ]);
    expect(titleTags(await headFor({ title: '', description: '', openGraph: { title: '', description: '', siteName: 'Acme' } }))).toBeNull();
  });

  it('gives twitter metadata without Open Graph the page title and description and a card, and writes no og tag, as Next.js does', async () => {
    const html = await headFor({ description: 'A post', twitter: { site: '@acme' } }, [{ title: { default: 'Acme' } }]);

    expect(twitterTags(html)).toEqual([
      '<meta name="twitter:card" content="summary"/>',
      '<meta name="twitter:site" content="@acme"/>',
      '<meta name="twitter:title" content="Acme"/>',
      '<meta name="twitter:description" content="A post"/>',
    ]);
    expect(html).not.toContain('og:');
    expect(twitterTags(await headFor({ twitter: { images: 'https://acme.test/x.png' } }))).toEqual([
      '<meta name="twitter:card" content="summary_large_image"/>',
      '<meta name="twitter:image" content="https://acme.test/x.png"/>',
    ]);
  });

  it('writes no detail tag for an empty alt or a zero width or height, as Next.js does', async () => {
    const html = await headFor({
      openGraph: { images: [{ url: 'https://acme.test/a.png', width: 0, height: 0, alt: '' }] },
      twitter: { images: [{ url: 'https://acme.test/t.png', alt: '' }] },
    });

    expect(html.match(/<meta (?:property|name)="(?:og|twitter):image[^>]*>/g)).toEqual([
      '<meta property="og:image" content="https://acme.test/a.png"/>',
      '<meta name="twitter:image" content="https://acme.test/t.png"/>',
    ]);
  });
});

describe('viewport', () => {
  it('defaults to the device width at scale 1, and merges the layouts and the page, later fields winning', () => {
    expect(viewportContent(resolveViewport([], undefined))).toBe('width=device-width, initial-scale=1');
    expect(
      viewportContent(resolveViewport([{ initialScale: 2, maximumScale: 3 }, { userScalable: false }], { maximumScale: 5, viewportFit: 'cover' })),
    ).toBe('width=device-width, initial-scale=2, maximum-scale=5, user-scalable=no, viewport-fit=cover');
    expect(viewportContent({ width: 400, height: 'device-height', minimumScale: 0.5, userScalable: true, interactiveWidget: 'resizes-content' })).toBe(
      'width=400, height=device-height, minimum-scale=0.5, user-scalable=yes, interactive-widget=resizes-content',
    );
  });

  /** A route's HTML, rendered by the router, with a layout and a page module of the given exports. */
  async function htmlFor(
    layout: Record<string, unknown>,
    page: Record<string, unknown> = {},
    options: { head?: HeadInfo; metadata?: Metadata } = {},
  ): Promise<string> {
    const modules = {
      '/app/layout.tsx': async () => ({ default: ({ children }: { children: React.ReactNode }) => <div>{children}</div>, ...layout }),
      '/app/page.tsx': async () => ({ default: () => <h1>Home</h1>, ...page }),
    };
    const initial: PagePayload = {
      kind: 'page',
      route: '/',
      page: 'app/page.tsx',
      segments: [{ id: 'app', layout: 'app/layout.tsx' }],
      props: {},
      params: {},
      shared: null,
      status: 200,
      url: '/',
      version: 'v1',
      ...(options.metadata ? { metadata: options.metadata } : {}),
    };
    const loader = createModuleLoader(modules);
    const router = <RouterProvider initial={initial} initialModules={await loader.loadRoute(initial)} loader={loader} errorPage={null} />;
    return renderToString(options.head ? <HeadContext value={options.head}>{router}</HeadContext> : router);
  }

  it("writes one viewport tag for a route whose files export no metadata, with the layout's viewport", async () => {
    const html = await htmlFor({ viewport: { initialScale: 1.5, themeColor: '#0a0a0a', colorScheme: 'dark light' } satisfies Viewport });

    expect(html.match(/<meta name="viewport"[^>]*>/g)).toEqual(['<meta name="viewport" content="width=device-width, initial-scale=1.5"/>']);
    expect(html).toContain('<meta name="theme-color" content="#0a0a0a"/>');
    expect(html).toContain('<meta name="color-scheme" content="dark light"/>');
    expect(html).not.toContain('<title>');
  });

  it("keeps a viewport in metadata.other out of the head, from the files or from C#, and warns", async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    try {
      const html = await htmlFor(
        { metadata: { other: { viewport: 'width=500', 'x-kept': 'yes' } } satisfies Metadata },
        { metadata: { other: { ' viewport ': 'width=550' } } satisfies Metadata },
        { metadata: { other: { VIEWPORT: 'width=600' } } },
      );

      expect(html.match(/<meta name="\s*viewport\s*"[^>]*>/gi)).toEqual(['<meta name="viewport" content="width=device-width, initial-scale=1"/>']);
      expect(html).toContain('<meta name="x-kept" content="yes"/>');
      expect(warn).toHaveBeenCalledWith(expect.stringContaining('metadata.other sets a viewport'));
    } finally {
      warn.mockRestore();
    }
  });

  it('writes the default viewport for a route without a viewport or metadata', async () => {
    const html = await htmlFor({});

    expect(html.match(/<meta name="viewport"[^>]*>/g)).toEqual(['<meta name="viewport" content="width=device-width, initial-scale=1"/>']);
  });

  it("lets the page's viewport win over the layout's, and writes a theme-color tag per entry, with its media", async () => {
    const html = await htmlFor(
      { viewport: { maximumScale: 1, themeColor: 'red' } satisfies Viewport },
      {
        viewport: {
          themeColor: [
            { color: '#fff', media: '(prefers-color-scheme: light)' },
            { color: '#000', media: '(prefers-color-scheme: dark)' },
          ],
        } satisfies Viewport,
      },
    );

    expect(html).toContain('<meta name="viewport" content="width=device-width, initial-scale=1, maximum-scale=1"/>');
    expect(html.match(/<meta name="theme-color"[^>]*>/g)).toEqual([
      '<meta name="theme-color" content="#fff" media="(prefers-color-scheme: light)"/>',
      '<meta name="theme-color" content="#000" media="(prefers-color-scheme: dark)"/>',
    ]);
  });

  it("lets viewport.themeColor win over metadata.themeColor, which still works on its own", async () => {
    const both = await htmlFor({ metadata: { themeColor: 'blue' } satisfies Metadata, viewport: { themeColor: 'green' } satisfies Viewport });
    const metadataOnly = await htmlFor({ metadata: { themeColor: 'blue' } satisfies Metadata });

    expect(both.match(/<meta name="theme-color"[^>]*>/g)).toEqual(['<meta name="theme-color" content="green"/>']);
    expect(metadataOnly.match(/<meta name="theme-color"[^>]*>/g)).toEqual(['<meta name="theme-color" content="blue"/>']);
  });

  it('writes appleWebApp and manifest tags', async () => {
    const html = await htmlFor({
      metadata: {
        manifest: '/app.webmanifest',
        appleWebApp: {
          capable: true,
          title: 'Field notes',
          statusBarStyle: 'black-translucent',
          startupImage: ['/startup.png', { url: '/startup-768.png', media: '(device-width: 768px)' }],
        },
      } satisfies Metadata,
    });

    expect(html).toContain('<link rel="manifest" href="/app.webmanifest"/>');
    expect(html).toContain('<meta name="mobile-web-app-capable" content="yes"/>');
    expect(html).toContain('<meta name="apple-mobile-web-app-title" content="Field notes"/>');
    expect(html).toContain('<meta name="apple-mobile-web-app-status-bar-style" content="black-translucent"/>');
    expect(html).toContain('<link rel="apple-touch-startup-image" href="/startup.png"/>');
    expect(html).toContain('<link rel="apple-touch-startup-image" href="/startup-768.png" media="(device-width: 768px)"/>');
  });

  it('writes a startup image given as one string', async () => {
    const html = await htmlFor({ metadata: { appleWebApp: { startupImage: '/startup.png' } } satisfies Metadata });

    expect(html).toContain('<link rel="apple-touch-startup-image" href="/startup.png"/>');
    expect(html).not.toContain('mobile-web-app-capable');
  });

  it("leaves metadata.manifest out when the app has a manifest file, which the document links", async () => {
    const html = await htmlFor({ metadata: { manifest: '/app.webmanifest' } satisfies Metadata }, {}, { head: { basePath: '', manifestFile: true, iconFiles: false } });

    expect(html).not.toContain('rel="manifest"');
  });

  it('warns once in development when a layout sets metadata.icons and the app has icon files', async () => {
    // Fresh modules, so no warning from an earlier test has been given already.
    vi.resetModules();
    const fresh = { metadata: await import('../src/metadata.tsx'), modules: await import('../src/modules.ts'), router: await import('../src/router.tsx') };
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    try {
      const render = async (layout: Record<string, unknown>) => {
        const loader = fresh.modules.createModuleLoader({
          '/app/layout.tsx': async () => ({ default: ({ children }: { children: React.ReactNode }) => <div>{children}</div>, ...layout }),
          '/app/page.tsx': async () => ({ default: () => <h1>Home</h1> }),
        });
        const initial: PagePayload = {
          kind: 'page', route: '/', page: 'app/page.tsx', segments: [{ id: 'app', layout: 'app/layout.tsx' }],
          props: {}, params: {}, shared: null, status: 200, url: '/', version: 'v1',
        };
        return renderToString(
          <fresh.metadata.HeadContext value={{ basePath: '', manifestFile: false, iconFiles: true }}>
            <fresh.router.RouterProvider initial={initial} initialModules={await loader.loadRoute(initial)} loader={loader} errorPage={null} />
          </fresh.metadata.HeadContext>,
        );
      };
      const html = await render({ metadata: { icons: { icon: '/own.png' } } satisfies Metadata });
      await render({ metadata: { icons: { icon: '/own.png' } } satisfies Metadata });
      await render({});

      expect(html).toContain('<link rel="icon" href="/own.png"/>');
      expect(warn).toHaveBeenCalledTimes(1);
      expect(String(warn.mock.calls[0]?.[0])).toContain('metadata.icons');
    } finally {
      warn.mockRestore();
    }
  });
});

describe('locale alternates', () => {
  const base = { siteUrl: 'https://site.example', basePath: '/nl', localeAlternates: { en: '/en/about', nl: '/nl/about' } };

  it.each([
    [undefined, undefined, { en: 'https://site.example/nl/en/about', nl: 'https://site.example/nl/nl/about' }],
    [{ alternates: { canonical: '/about' }, metadataBase: 'https://other.example' }, undefined,
      { en: 'https://other.example/nl/en/about', nl: 'https://other.example/nl/nl/about' }],
    [{ alternates: { languages: { fr: '/fr/about' } } }, undefined, { fr: 'https://site.example/nl/fr/about' }],
    [undefined, { alternates: { languages: {} } }, {}],
  ])('uses the generated languages only when no metadata source sets them', (page, server, languages) => {
    expect(resolveMetadata([], page, server, base).alternates?.languages).toEqual(languages);
  });
});

describe('metadataBase', () => {
  const urls = {
    alternates: { canonical: '/post', languages: { nl: '/nl/post', en: 'https://acme.test/en/post' } },
    openGraph: { url: 'post', images: ['/og.png', { url: 'https://cdn.test/og.png' }] },
    twitter: { images: [{ url: '/tw.png', alt: 'Card' }] },
  } satisfies Metadata;

  it('resolves the relative URLs against the site URL and the base path, and leaves absolute ones', () => {
    const resolved = resolveMetadata([], urls, undefined, { siteUrl: 'https://acme.test', basePath: '/docs' });

    expect(resolved.alternates).toEqual({ canonical: 'https://acme.test/docs/post', languages: { nl: 'https://acme.test/docs/nl/post', en: 'https://acme.test/en/post' } });
    expect(resolved.openGraph?.url).toBe('https://acme.test/docs/post');
    expect(resolved.openGraph?.images?.map((image) => image.url)).toEqual(['https://acme.test/docs/og.png', 'https://cdn.test/og.png']);
    expect(resolved.twitter?.images).toEqual([{ url: 'https://acme.test/docs/tw.png', alt: 'Card' }]);
  });

  it('gives a network-path URL the scheme of the base, and leaves it as it is without one', () => {
    const images = { openGraph: { images: '//cdn.example/card.png' }, alternates: { canonical: '//www.acme.test/post' } } satisfies Metadata;

    const resolved = resolveMetadata([], images, undefined, { siteUrl: 'https://acme.test', basePath: '/docs' });

    expect(resolved.openGraph?.images?.[0]?.url).toBe('https://cdn.example/card.png');
    expect(resolved.alternates?.canonical).toBe('https://www.acme.test/post');
    expect(resolveMetadata([], images, undefined, { siteUrl: 'http://acme.test' }).openGraph?.images?.[0]?.url).toBe('http://cdn.example/card.png');
    expect(resolveMetadata([], images).alternates?.canonical).toBe('//www.acme.test/post');
  });

  it('does not add the base path twice to a path that starts with it', () => {
    const resolved = resolveMetadata([], { alternates: { canonical: '/docs/post' } }, undefined, { siteUrl: 'https://acme.test/', basePath: '/docs' });

    expect(resolved.alternates?.canonical).toBe('https://acme.test/docs/post');
  });

  it('resolves without a base path too', () => {
    const resolved = resolveMetadata([], urls, undefined, { siteUrl: 'https://acme.test/' });

    expect(resolved.alternates?.canonical).toBe('https://acme.test/post');
    expect(resolved.openGraph?.images?.[0]?.url).toBe('https://acme.test/og.png');
  });

  it("takes a layout's or page's metadataBase over the site URL, a string or a URL, and null turns resolution off", () => {
    expect(resolveMetadata([{ metadataBase: 'https://other.test' }], urls, undefined, { siteUrl: 'https://acme.test' }).alternates?.canonical).toBe('https://other.test/post');
    expect(resolveMetadata([{ metadataBase: new URL('https://other.test/') }], urls, undefined, { siteUrl: 'https://acme.test' }).alternates?.canonical).toBe(
      'https://other.test/post',
    );
    expect(resolveMetadata([{ metadataBase: 'https://other.test' }], { ...urls, metadataBase: null }, undefined, { siteUrl: 'https://acme.test' }).alternates?.canonical).toBe('/post');
  });

  it('leaves the URLs as they are without a base, and does not write metadataBase as a tag', () => {
    const resolved = resolveMetadata([], urls);

    expect(resolved.alternates?.canonical).toBe('/post');
    expect(resolved.openGraph?.images?.[0]?.url).toBe('/og.png');
    expect(renderToString(<MetadataTags metadata={resolveMetadata([{ metadataBase: 'https://acme.test' }], { title: 'x' })} />)).not.toContain('acme');
  });

  it('warns once in development about a relative image without a base', async () => {
    vi.resetModules();
    const fresh = await import('../src/metadata.tsx');
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    try {
      fresh.resolveMetadata([], { openGraph: { images: 'https://acme.test/abs.png' } });
      fresh.resolveMetadata([], { openGraph: { images: '/og-a.png' } }, undefined, { siteUrl: 'https://acme.test' });
      // A network-path image names its own host: a preview can load it without a base.
      fresh.resolveMetadata([], { openGraph: { images: '//cdn.example/card.png' }, twitter: { images: '//cdn.example/tw.png' } });
      expect(warn).not.toHaveBeenCalled();
      fresh.resolveMetadata([], { openGraph: { images: '/og-a.png' } });
      fresh.resolveMetadata([], { twitter: { images: '/tw-a.png' } });

      expect(warn).toHaveBeenCalledTimes(1);
      expect(String(warn.mock.calls[0]?.[0])).toContain('SiteUrl');
    } finally {
      warn.mockRestore();
    }
  });

  it('resolves through the router with the site URL and base path the document gives', async () => {
    const modules = {
      '/app/page.tsx': async () => ({ default: () => <h1>Home</h1>, metadata: { alternates: { canonical: '/' }, openGraph: { images: '/og.png' } } satisfies Metadata }),
    };
    const initial: PagePayload = {
      kind: 'page',
      route: '/',
      page: 'app/page.tsx',
      segments: [],
      props: {},
      params: {},
      shared: null,
      status: 200,
      url: '/docs/',
      version: 'v1',
      basePath: '/docs',
    };
    const loader = createModuleLoader(modules);

    const html = renderToString(
      <HeadContext value={{ siteUrl: 'https://acme.test', basePath: '/docs', manifestFile: false, iconFiles: false }}>
        <RouterProvider initial={initial} initialModules={await loader.loadRoute(initial)} loader={loader} errorPage={null} />
      </HeadContext>,
    );

    expect(html).toContain('<link rel="canonical" href="https://acme.test/docs/"/>');
    expect(html).toContain('<meta property="og:image" content="https://acme.test/docs/og.png"/>');
  });
});
