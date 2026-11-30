// A layout as an app writes it: a viewport and no metadata. modules.test.ts loads it through the module loader.
import type { ReactNode } from 'react';
import type { Viewport } from '../../../src/index.ts';

export const viewport: Viewport = { themeColor: '#123456', initialScale: 1, userScalable: false };

export default function Layout({ children }: { children: ReactNode }) {
  return <div>{children}</div>;
}
