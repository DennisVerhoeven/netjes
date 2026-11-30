import { render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import userEvent from '@testing-library/user-event';
import { Link } from '../src/link.tsx';
import { createModuleLoader } from '../src/modules.ts';
import { RouterProvider } from '../src/router.tsx';
import { useAlternateLocales, useLocale } from '../src/locale.ts';
import { parseNavigationPayload } from '../src/payload.ts';
import { createTestApp } from '../src/testing.tsx';

function Price() {
  const locale = useLocale();
  return <p>{new Intl.NumberFormat(locale ?? 'en', { style: 'currency', currency: 'EUR' }).format(1.5)}</p>;
}

const page = { kind: 'page', route: '/', page: 'app/page.tsx', segments: [], props: {}, params: {}, shared: null, status: 200, url: '/', version: 'v' };

describe('useLocale', () => {
  it('is the request culture the server used', () => {
    render(<Price />, { wrapper: createTestApp({ locale: 'nl' }).Wrapper });

    expect(screen.getByText('€ 1,50')).toBeDefined();
  });

  it('is null without localization', () => {
    function Raw() {
      return <p>{String(useLocale())}</p>;
    }

    render(<Raw />, { wrapper: createTestApp().Wrapper });

    expect(screen.getByText('null')).toBeDefined();
  });

  it('is parsed from the payload', () => {
    expect(parseNavigationPayload({ ...page, locale: 'nl' })).toMatchObject({ locale: 'nl' });
  });
});

describe('useAlternateLocales', () => {
  it('reads the current page’s alternates after a client navigation', async () => {
    function Languages() {
      const alternates = useAlternateLocales();
      return (
        <>
          <Link href="/nl/about">About</Link>
          <Link href="/plain">Plain</Link>
          <output>{alternates.map(({ locale, href }) => `${locale}: ${href}`).join(', ')}</output>
        </>
      );
    }

    const loader = createModuleLoader({ '/app/page.tsx': async () => ({ default: Languages }) });
    const initial = parseNavigationPayload({ ...page, kind: 'page', localeAlternates: { en: '/en', nl: '/nl' } });
    if (initial.kind !== 'page') throw new Error('Expected a page');
    window.history.replaceState(null, '', '/');
    const fetchPage = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input) => {
      const url = new URL(String(input), window.location.origin).pathname;
      return new Response(JSON.stringify({
        ...page,
        route: url,
        url,
        ...(url === '/nl/about' ? { localeAlternates: { en: '/en/about', nl: '/nl/about' } } : {}),
      }), { headers: { 'Content-Type': 'application/json' } });
    });

    try {
      render(<RouterProvider initial={initial} initialModules={await loader.loadRoute(initial)} loader={loader} errorPage={null} />);
      await waitFor(() => expect(screen.getByRole('status').textContent).toBe('en: /en, nl: /nl'));

      const user = userEvent.setup();
      await user.click(screen.getByRole('link', { name: 'About' }));
      await waitFor(() => expect(screen.getByRole('status').textContent).toBe('en: /en/about, nl: /nl/about'));
      await user.click(screen.getByRole('link', { name: 'Plain' }));
      await waitFor(() => expect(screen.getByRole('status').textContent).toBe(''));
    } finally {
      fetchPage.mockRestore();
      window.history.replaceState(null, '', '/');
    }
  });
});
