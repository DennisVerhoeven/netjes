import { render, screen } from '@testing-library/react';
import { createTestApp } from 'netjes/testing';
import { describe, expect, it } from 'vitest';
import { NavigationNotice } from './NavigationNotice.tsx';

describe('NavigationNotice', () => {
  it('says nothing while navigation works', () => {
    render(<NavigationNotice />, { wrapper: createTestApp().Wrapper });

    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('says nothing while a navigation is on its way', () => {
    render(<NavigationNotice />, { wrapper: createTestApp({ navigation: { state: 'loading', location: '/docs/introduction' } }).Wrapper });

    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('says the page stays when a navigation got no answer', () => {
    const navigation = { state: 'idle', error: { kind: 'navigate', status: null, location: '/docs/introduction' } } as const;
    render(<NavigationNotice />, { wrapper: createTestApp({ navigation }).Wrapper });

    expect(screen.getByRole('alert').textContent).toBe('The server could not be reached. You are still on this page.');
  });

  it('says the server answered with no page when it did', () => {
    const navigation = { state: 'idle', error: { kind: 'navigate', status: 502, location: '/docs/introduction' } } as const;
    render(<NavigationNotice />, { wrapper: createTestApp({ navigation }).Wrapper });

    expect(screen.getByRole('alert').textContent).toBe('The server could not show that page. You are still on this page.');
  });
});
