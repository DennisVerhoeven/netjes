import { clearOffline } from 'netjes';
import { useState } from 'react';

/**
 * Removes the pages the service worker saved on this device. On a device people share, an app signs the visitor out
 * first and then does this; the Blog has no sign-in, so it is only the button.
 */
export function ClearSavedPages() {
  const [result, setResult] = useState<'removed' | 'failed' | undefined>();
  return (
    <>
      <button
        type="button"
        onClick={() => {
          setResult(undefined);
          clearOffline().then(
            () => setResult('removed'),
            () => setResult('failed'),
          );
        }}
        className="cursor-pointer border-0 bg-transparent p-0 text-muted underline hover:text-ink"
      >
        Remove saved pages
      </button>
      {/* A polite live region, which is what role="status" is, without the role: the pages of the app that report their
          own status (a streamed report, a sent note) are found by that role, and the footer is on every page. */}
      <span aria-live="polite" aria-atomic="true" className="ml-2">
        {result === 'removed' ? 'Saved pages removed.' : result === 'failed' ? 'Saved pages could not be removed.' : ''}
      </span>
    </>
  );
}
