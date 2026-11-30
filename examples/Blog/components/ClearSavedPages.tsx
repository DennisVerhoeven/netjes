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
      <span role="status" className="ml-2">
        {result === 'removed' ? 'Saved pages removed.' : result === 'failed' ? 'Saved pages could not be removed.' : ''}
      </span>
    </>
  );
}
