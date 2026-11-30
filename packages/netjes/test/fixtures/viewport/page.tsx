// A page with a viewport of its own; modules.test.ts loads it through the module loader.
import type { Viewport } from '../../../src/index.ts';

export const viewport: Viewport = { viewportFit: 'cover' };

export default function Page() {
  return <h1>Viewport</h1>;
}
