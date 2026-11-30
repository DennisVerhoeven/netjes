import { Link, type Metadata } from 'netjes';

export const metadata: Metadata = { title: 'Offline' };

/**
 * What the service worker (sw.ts) shows for a page it has no copy of while the network is down. It is fetched without
 * cookies and kept for everyone, so it shows nothing personal: it says where things stand and links to the pages the
 * installed app keeps.
 */
export default function Offline() {
  return (
    <article className="prose">
      <h1>You are offline</h1>
      <p>This page has not been saved on this device yet. Pages you have opened before still open without a connection.</p>
      <ul>
        <li>
          <Link href="/">Home</Link>
        </li>
        <li>
          <Link href="/docs/introduction">The docs</Link>
        </li>
      </ul>
    </article>
  );
}
