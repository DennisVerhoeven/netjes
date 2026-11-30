import type { ReactNode } from 'react';
import { DEFERRED_BOOTSTRAP } from './deferred.ts';
import { DATA_ELEMENT_ID, type DocumentInfo, SHELL_END_ID } from './payload.ts';

type DocumentProps = {
  info: DocumentInfo;
  /** The `lang` of `<html>`: the first page's (`documentLang`), or else the document's own. */
  lang?: string | undefined;
  dataJson: string;
  children: ReactNode;
};

/**
 * The `<html>` shell around every page. React renders and hydrates the whole document, so `<title>`, `<meta>`
 * and `<link>` rendered by pages and layouts end up in the head.
 *
 * Documents stream, so the client entry is `async`: it hydrates the shell as soon as the shell is in, not once the
 * last Suspense boundary has arrived. Everything it reads comes before the content: the deferred-values bootstrap in
 * the head, the payload first in the body. The empty element at the end of the body is the last thing in the shell,
 * which the client entry waits for before it hydrates: a cached entry can run long before the parser gets there.
 */
export function Document({ info, lang = info.lang, dataJson, children }: DocumentProps) {
  const { nonce } = info;
  // Netjes owns <html> and <body>: the app's layout renders inside the body, so its markup cannot give either one an
  // attribute. A script that runs before hydration can (a theme, a browser extension, a translator), and in development
  // React logs a mismatch for each attribute on an element that its props do not have. suppressHydrationWarning ends
  // that check for the element's own attributes. It also makes React accept any text that is the element's own child,
  // in production too: text that a layout or a page renders outside any element or Suspense boundary sits directly in
  // the body, and a mismatch there is neither reported nor repaired. The elements in the body are checked as before,
  // their attributes and their text. React does not write the prop into the markup, and production does not check
  // attributes at all. The check is off for `lang` too: the server and the client read it from the same payload, so it
  // differs only when a script changed it, or when Netjes has a bug. This element keeps the first page's `lang`: after
  // a client navigation the router sets the attribute itself (RouterProvider's `documentLang`).
  return (
    <html lang={lang} suppressHydrationWarning>
      <head>
        <meta charSet="utf-8" />
        {/* The app's metadata files at the root of app/, which the server found. The route tree writes the viewport tag
            and the rest of the head: it knows the page's viewport and metadata. */}
        {info.head?.icons.map((icon) => (
          <link key={`${icon.rel}:${icon.href}`} rel={icon.rel} href={icon.href} type={icon.type} sizes={icon.sizes} />
        ))}
        {info.head?.manifest && <link rel="manifest" href={info.head.manifest} />}
        {/* Vite reads the nonce from here for the styles it injects. */}
        {nonce && <meta property="csp-nonce" nonce={nonce} />}
        {/* Collects Page.Defer values streamed in before the client script runs. A client render finds it in the
            document the server wrote; one React creates would never run. */}
        {!info.clientRender && <script nonce={nonce} dangerouslySetInnerHTML={{ __html: DEFERRED_BOOTSTRAP }} />}
        {info.assets.stylesheets.map((href) => (
          <link key={href} rel="stylesheet" href={href} nonce={nonce} />
        ))}
        {/* In development, the CSS the page imports, so that it is styled before its scripts run. Vite's client owns
            each element's text once it runs: the CSS module with that id sets it as it loads, before hydration, and
            again after every edit. The sidecar inlines the build that module carries, but a file edited between the
            render and the import differs, so React leaves the text unchecked. */}
        {info.devStyles?.map((style) => (
          <style
            key={style.id}
            data-vite-dev-id={style.id}
            nonce={nonce}
            suppressHydrationWarning
            dangerouslySetInnerHTML={{ __html: style.css }}
          />
        ))}
        {info.assets.modulePreloads.map((href) => (
          <link key={href} rel="modulepreload" href={href} nonce={nonce} />
        ))}
        {info.assets.scripts.map((src) => (
          <script key={src} type="module" src={src} async nonce={nonce} />
        ))}
      </head>
      <body suppressHydrationWarning>
        {/* Already escaped for HTML by the server; the client reads it back verbatim to hydrate. */}
        <script id={DATA_ELEMENT_ID} type="application/json" nonce={nonce} dangerouslySetInnerHTML={{ __html: dataJson }} />
        {children}
        <template id={SHELL_END_ID} />
      </body>
    </html>
  );
}
