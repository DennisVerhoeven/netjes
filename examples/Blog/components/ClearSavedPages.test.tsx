import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createTestApp } from 'netjes/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ClearSavedPages } from './ClearSavedPages.tsx';

afterEach(() => vi.unstubAllGlobals());

/** A Cache Storage with the names the worker would have made, and the deletes asked of it. */
function stubCaches(names: string[]) {
  const deleted: string[] = [];
  vi.stubGlobal('caches', {
    keys: async () => names.filter((name) => !deleted.includes(name)),
    delete: async (name: string) => {
      deleted.push(name);
      return true;
    },
  });
  return deleted;
}

describe('ClearSavedPages', () => {
  it('deletes the saved pages and says so', async () => {
    const deleted = stubCaches([
      `netjes-offline:${location.origin}/:pages:anon:${'a'.repeat(32)}`,
      `netjes-offline:${location.origin}/:assets`,
    ]);
    render(<ClearSavedPages />, { wrapper: createTestApp().Wrapper });

    await userEvent.click(screen.getByRole('button', { name: 'Remove saved pages' }));

    expect((await screen.findByText('Saved pages removed.')).getAttribute('aria-live')).toBe('polite');
    expect(deleted).toEqual([`netjes-offline:${location.origin}/:pages:anon:${'a'.repeat(32)}`]);
    // The footer is on every page: it must not be the `status` that a page's own message is looked up by.
    expect(screen.queryByRole('status')).toBeNull();
  });

  it('says so when the browser would not let it', async () => {
    vi.stubGlobal('caches', {
      keys: async () => {
        throw new Error('storage is off');
      },
    });
    render(<ClearSavedPages />, { wrapper: createTestApp().Wrapper });

    await userEvent.click(screen.getByRole('button', { name: 'Remove saved pages' }));

    expect((await screen.findByText('Saved pages could not be removed.')).getAttribute('aria-live')).toBe('polite');
  });
});
