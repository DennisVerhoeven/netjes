import { render, screen } from '@testing-library/react';
import { HttpResponse, http } from 'msw';
import { setupServer } from 'msw/node';
import { createTestApp } from 'netjes/testing';
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { DocsEdition, editionKeys } from './DocsEdition.tsx';

const server = setupServer();
beforeAll(() => server.listen({ onUnhandledFrame: 'error' }));
afterEach(() => {
  vi.useRealTimers();
  server.resetHandlers();
});
afterAll(() => server.close());

describe('DocsEdition', () => {
  it('shows the edition the page seeded, without asking the server while it is fresh', async () => {
    const asked: string[] = [];
    server.use(
      http.get('/api/docs/edition', ({ request }) => {
        asked.push(request.url);
        return HttpResponse.json({ edition: '2099.01' });
      }),
    );
    const app = createTestApp({ queries: [{ key: editionKeys.current, data: { edition: '2026.11' } }] });

    render(<DocsEdition />, { wrapper: app.Wrapper });

    expect(screen.getByText('Edition 2026.11')).toBeDefined();
    expect(asked).toEqual([]);
  });

  it('asks the server for the edition when the seeded one is old', async () => {
    server.use(http.get('/api/docs/edition', () => HttpResponse.json({ edition: '2099.01' })));
    const app = createTestApp({ queries: [{ key: editionKeys.current, data: { edition: '2026.11' } }] });
    // Ten minutes pass between the seeding and the page showing it, as for a page kept on a device.
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(Date.now() + 10 * 60_000);

    render(<DocsEdition />, { wrapper: app.Wrapper });

    expect(await screen.findByText('Edition 2099.01')).toBeDefined();
  });
});
