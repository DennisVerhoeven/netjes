import { createModuleLoader } from '../src/modules.ts';
import { act, fireEvent, render, screen } from '@testing-library/react';
import { createRef } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { Form, SubmitButton } from '../src/form.tsx';
import { Image } from '../src/image.tsx';
import { Link, useLinkStatus } from '../src/link.tsx';
import { RouterProvider, useNavigationGuard } from '../src/router.tsx';
import { mounted } from '../src/mounted.tsx';
import { createTestApp } from '../src/testing.tsx';

/** Renders a link to each href on the page at `url`, and reads each one's aria-current. */
function currentAt(url: string, hrefs: string[], props: { exactQuery?: boolean } = {}) {
  const { unmount } = render(
    <nav>
      {hrefs.map((href) => (
        <Link key={href} href={href} {...props}>
          {href}
        </Link>
      ))}
    </nav>,
    { wrapper: createTestApp({ url }).Wrapper },
  );
  const current = Object.fromEntries(hrefs.map((href) => [href, screen.getByRole('link', { name: href }).getAttribute('aria-current')]));
  unmount();
  return current;
}

describe('Link', () => {
  it('does not mark a link to a place in the current page as the current page', () => {
    expect(currentAt('/', ['/', '/#features', '#features', '#', '/#'])).toEqual({
      '/': 'page',
      '/#features': null,
      '#features': null,
      '#': null,
      '/#': null,
    });
  });

  it('marks a link with a query only when the page has the same values for the parameters it names', () => {
    expect(currentAt('/search?q=cache', ['/search?q=other', '/search?q=cache', '?q=cache'])).toEqual({
      '/search?q=other': null,
      '/search?q=cache': 'page',
      '?q=cache': 'page',
    });
    expect(currentAt('/search', ['/search?q=cache', '?q=cache', '/search'])).toEqual({
      '/search?q=cache': null,
      '?q=cache': null,
      '/search': 'page',
    });
  });

  it('ignores parameters the link does not name', () => {
    expect(currentAt('/blog?tag=react&utm_source=nl', ['/blog?tag=react', '/blog', '/blog?tag=vue'])).toEqual({
      '/blog?tag=react': 'page',
      '/blog': 'page',
      '/blog?tag=vue': null,
    });
  });

  it('compares decoded values, in any order, with repeated keys', () => {
    expect(currentAt('/s?a=1&b=2', ['/s?b=2&a=1'])).toEqual({ '/s?b=2&a=1': 'page' });
    expect(currentAt('/s?t=x&t=y', ['/s?t=y&t=x', '/s?t=x'])).toEqual({ '/s?t=y&t=x': 'page', '/s?t=x': null });
    expect(currentAt('/s?q=a+b', ['/s?q=a%20b'])).toEqual({ '/s?q=a%20b': 'page' });
  });

  it('compares query names and values with their case, as useSearchParams reads them', () => {
    expect(currentAt('/blog?Tag=react', ['/blog?tag=react', '/blog?Tag=React', '/blog?Tag=react'])).toEqual({
      '/blog?tag=react': null,
      '/blog?Tag=React': null,
      '/blog?Tag=react': 'page',
    });
  });

  it('treats one trailing slash as the same page', () => {
    expect(currentAt('/docs/', ['/docs'])).toEqual({ '/docs': 'page' });
    expect(currentAt('/docs', ['/docs/'])).toEqual({ '/docs/': 'page' });
    expect(currentAt('/', ['/', '/docs', '/docs/'])).toEqual({ '/': 'page', '/docs': null, '/docs/': null });
    expect(currentAt('/docs//', ['/docs', '/docs/', '/docs//'])).toEqual({ '/docs': null, '/docs/': null, '/docs//': 'page' });
  });

  it('does not mark a link to another site with the same path', () => {
    expect(currentAt('/', ['/', 'https://example.com/', '//example.com/', 'mailto:hello@example.com'])).toEqual({
      '/': 'page',
      'https://example.com/': null,
      '//example.com/': null,
      'mailto:hello@example.com': null,
    });
  });

  it('compares the whole query with exactQuery, so a link that leaves out a parameter of the page is not current', () => {
    // A list's Previous link to page 1 drops `page`: on page 2 it is not the page on screen.
    expect(
      currentAt('/orders?page=2&sort=name', ['/orders?sort=name', '/orders?sort=name&page=2', '/orders?page=2', '/orders'], { exactQuery: true }),
    ).toEqual({
      '/orders?sort=name': null,
      '/orders?sort=name&page=2': 'page',
      '/orders?page=2': null,
      '/orders': null,
    });
    expect(currentAt('/orders', ['/orders', '/orders/', '/orders?page=1', '/orders#top'], { exactQuery: true })).toEqual({
      '/orders': 'page',
      '/orders/': 'page',
      '/orders?page=1': null,
      '/orders#top': null,
    });
  });

  it('compares decoded values, in any order, with their case, with exactQuery', () => {
    expect(currentAt('/s?t=x&t=y&q=a+b', ['/s?q=a%20b&t=y&t=x', '/s?t=x&q=a+b', '/s?t=x&t=y&t=y&q=a+b'], { exactQuery: true })).toEqual({
      '/s?q=a%20b&t=y&t=x': 'page',
      '/s?t=x&q=a+b': null,
      '/s?t=x&t=y&t=y&q=a+b': null,
    });
    expect(currentAt('/blog?Tag=react', ['/blog?tag=react', '/blog?Tag=react'], { exactQuery: true })).toEqual({
      '/blog?tag=react': null,
      '/blog?Tag=react': 'page',
    });
    expect(currentAt('/s?q=', ['/s', '/s?q='], { exactQuery: true })).toEqual({ '/s': null, '/s?q=': 'page' });
  });

  it('lets an aria-current prop win over exactQuery', () => {
    render(
      <Link href="/docs" exactQuery aria-current="true">
        Docs
      </Link>,
      { wrapper: createTestApp({ url: '/docs?tab=api' }).Wrapper },
    );

    expect(screen.getByRole('link', { name: 'Docs' }).getAttribute('aria-current')).toBe('true');
  });

  it('lets an aria-current prop win', () => {
    render(
      <>
        <Link href="/docs/intro" aria-current={undefined}>
          Intro
        </Link>
        <Link href="/docs" aria-current="true">
          Docs
        </Link>
      </>,
      { wrapper: createTestApp({ url: '/docs/intro' }).Wrapper },
    );

    expect(screen.getByRole('link', { name: 'Intro' }).getAttribute('aria-current')).toBeNull();
    expect(screen.getByRole('link', { name: 'Docs' }).getAttribute('aria-current')).toBe('true');
  });

  it("marks a page package's link to the page on screen, below its mount", () => {
    const help = mounted('@acme/help-center');
    render(
      <nav>
        <help.Link href="/articles">Articles</help.Link>
        <help.Link href="/">Help</help.Link>
        <Link href="/articles">The app's articles</Link>
      </nav>,
      { wrapper: createTestApp({ url: '/acme/help/articles', mounts: { '@acme/help-center': '/acme/help' } }).Wrapper },
    );

    expect(screen.getByRole('link', { name: 'Articles' }).getAttribute('aria-current')).toBe('page');
    expect(screen.getByRole('link', { name: 'Help' }).getAttribute('aria-current')).toBeNull();
    expect(screen.getByRole('link', { name: "The app's articles" }).getAttribute('aria-current')).toBeNull();
  });

  it('passes a ref to its element: Link, Form, SubmitButton and Image', () => {
    const link = createRef<HTMLAnchorElement>();
    const form = createRef<HTMLFormElement>();
    const button = createRef<HTMLButtonElement>();
    const image = createRef<HTMLImageElement>();

    render(
      <>
        <Link ref={link} href="/">
          Home
        </Link>
        <Form ref={form} aria-label="Search">
          <SubmitButton ref={button}>Search</SubmitButton>
        </Form>
        <Image ref={image} src="/hero.png" alt="Hero" width={640} height={360} />
      </>,
      { wrapper: createTestApp().Wrapper },
    );

    expect(link.current).toBe(screen.getByRole('link', { name: 'Home' }));
    expect(form.current).toBe(screen.getByRole('form', { name: 'Search' }));
    expect(button.current).toBe(screen.getByRole('button', { name: 'Search' }));
    expect(image.current).toBe(screen.getByRole('img', { name: 'Hero' }));
  });
});

it('only the clicked link waits for its guard, even with identical destinations', async () => {
  let stay!: () => void;
  let renders = 0;
  function Guard() {
    useNavigationGuard({when:true, onAttempt: attempt => { stay = attempt.stay; }});
    return null;
  }
  function Label({name}: {name:string}) {
    if (name === 'other') renders++;
    return <span>{name}{useLinkStatus().pending ? ' waiting' : ''}</span>;
  }
  render(<><Guard/><Label name="outside"/>
    <Link href="/same"><Label name="first"/></Link>
    <Link href="/same"><Label name="second"/></Link>
    <Link href="/other"><Label name="other"/></Link>
  </>, {wrapper:createTestApp().Wrapper});
  const before = renders;
  fireEvent.click(screen.getByText('first'), {ctrlKey:true});
  expect(screen.queryByText('first waiting')).toBeNull();
  fireEvent.click(screen.getByText('first'));
  expect(screen.getByText('first waiting')).toBeTruthy();
  expect(screen.getByText('second')).toBeTruthy();
  expect(screen.getByText('outside')).toBeTruthy();
  await act(async () => { fireEvent.click(screen.getByText('second')); });
  expect(screen.getByText('first')).toBeTruthy();
  expect(screen.getByText('second waiting')).toBeTruthy();
  expect(renders).toBe(before);
  await act(async () => { fireEvent.click(screen.getByText("other")); });
  expect(screen.getByText("second")).toBeTruthy();
  expect(screen.getByText("other waiting")).toBeTruthy();
  await act(async () => stay());
  expect(screen.getByText("other")).toBeTruthy();
  expect(screen.getByText('second')).toBeTruthy();
});

it('clears only the pending link when the navigation fails', async () => {
  let renders = 0;
  function Other() {
    renders++;
    return <span>{useLinkStatus().pending ? 'Also sending' : 'Sibling'}</span>;
  }
  function Status() {
    return <span>{useLinkStatus().pending ? 'Sending' : 'Ready'}</span>;
  }
  const initial = { kind:'page' as const, page:'app/page.tsx', url:'/', route:'/', segments:[], status:200, version:'1', props:{}, shared:{}, params:{} };
  const loader = createModuleLoader({
    '/app/page.tsx': async () => ({default: () => <><Link href="/down"><Status/></Link><Link href="/down"><Other/></Link></>}),
  });
  let finish!: (response: Response) => void;
  const pending = new Promise<Response>(resolve => { finish = resolve; });
  const request = vi.spyOn(window, 'fetch').mockReturnValue(pending);
  try {
    render(<RouterProvider initial={initial} initialModules={await loader.loadRoute(initial)} loader={loader} errorPage={null}/>);
    const before = renders;
    fireEvent.click(screen.getByText('Ready'));
    expect(screen.getByText('Sending')).toBeTruthy();
    expect(screen.getByText('Sibling')).toBeTruthy();
    expect(renders).toBe(before);
    await act(async () => finish(new Response('',{status:503})));
    expect(screen.getByText('Ready')).toBeTruthy();
    expect(renders).toBe(before);
  } finally {
    request.mockRestore();
  }
});

it('settles a superseded link before its unfinished prefetch answers', async () => {
  function Label({name}: {name:string}) {
    return <span>{name}{useLinkStatus().pending ? ' waiting' : ''}</span>;
  }
  const initial = {kind:'page' as const, page:'app/page.tsx', url:'/', route:'/', segments:[], status:200, version:'1', props:{}, shared:{}, params:{}};
  const loader = createModuleLoader({
    '/app/page.tsx': async () => ({default: () => <>
      <Link href="/first"><Label name="first"/></Link>
      <Link href="/second"><Label name="second"/></Link>
    </>}),
  });
  const request = vi.spyOn(window, 'fetch').mockImplementation(() => new Promise<Response>(() => {}));
  try {
    render(<RouterProvider initial={initial} initialModules={await loader.loadRoute(initial)} loader={loader} errorPage={null}/>);
    fireEvent.mouseEnter(screen.getByText('first'));
    expect(request).toHaveBeenCalledOnce();
    fireEvent.click(screen.getByText('first'));
    expect(screen.getByText('first waiting')).toBeTruthy();
    await act(async () => { fireEvent.click(screen.getByText('second')); });
    expect(request).toHaveBeenCalledTimes(2);
    expect(screen.getByText('second waiting')).toBeTruthy();
    expect(screen.queryByText('first waiting')).toBeNull();
  } finally {
    request.mockRestore();
  }
});
