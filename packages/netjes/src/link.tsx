import { createContext, use, useState, type ComponentPropsWithRef, type MouseEvent } from 'react';
import type { Href } from './href.ts';
import { useBasePath, useInternalRouter, usePathname, useSearchParams, useViewHref, useViewUrl, withBasePath } from './router.tsx';

const Pending = createContext(false);

/** Whether the enclosing Link is waiting for its navigation to finish. Outside a Link this is always false. */
export function useLinkStatus() {
  return { pending: use(Pending) };
}

/** The props of `<Link>`: an anchor's own and its ref, with a typed `href` and the client navigation options. */
export type LinkProps = Omit<ComponentPropsWithRef<'a'>, 'href'> & {
  /** Typed by the app's routes once `netjes generate` has registered them. */
  href: Href;
  replace?: boolean;
  /**
   * Scroll to the top after navigating, or to the #fragment's element, which then takes the focus. Default true. `false`
   * keeps the scroll position, and the focus on the link while the link has it.
   */
  scroll?: boolean;
  /** `intent` (default) fetches the next page on hover, focus or touch. */
  prefetch?: 'intent' | 'none';
  /** Let the browser follow it with a full page load: for a page of the app that must load in full, or a page on another site. */
  reloadDocument?: boolean;
  /**
   * Mark the link `aria-current="page"` only when its query is the page's whole query: the same parameters with the
   * same values, in any order. Default false: parameters the link leaves out do not count. For a list's paging and sort
   * links, where a link that drops `page` goes to another page of the list.
   */
  exactQuery?: boolean;
  /**
   * `useHistoryState` values, by name, that the entry the link opens starts with: what a list tells the record it opens.
   * A link the browser follows itself carries none.
   */
  historyState?: Readonly<Record<string, unknown>>;
};

const BASE = 'http://netjes.invalid';

/** One trailing slash makes no other page: `/docs/` is `/docs`, and `/` stays `/`. */
function withoutTrailingSlash(path: string) {
  return path.length > 1 && path.endsWith('/') ? path.slice(0, -1) : path;
}

/** The same values, in any order, as often each. */
function sameValues(a: string[], b: string[]) {
  const sorted = [...b].sort();
  return a.length === b.length && [...a].sort().every((value, i) => value === sorted[i]);
}

/**
 * Whether the link goes to the page on screen. An href with a `#` points to a place in a page, so it never does.
 * Otherwise its URL under the base path has the page's path, give or take one trailing slash, and the page's
 * values for each query parameter it names; parameters it leaves out do not count, unless `exactQuery` asks for the
 * page's parameters too. Only the path and the query enter, against a fixed origin, so the server and the browser agree.
 */
function isCurrentPage(href: string, pathname: string, search: URLSearchParams, basePath: string, exactQuery: boolean) {
  if (href.includes('#')) return false;
  const query = search.toString();
  // The page's URL as the browser has it: the base path, then the page's path, even one that starts like the base path.
  const page = new URL(BASE + basePath + pathname + (query ? `?${query}` : ''));
  const target = new URL(withBasePath(href, basePath), page);
  if (target.origin !== BASE || withoutTrailingSlash(target.pathname) !== withoutTrailingSlash(page.pathname)) return false;
  const keys = new Set(target.searchParams.keys());
  if (exactQuery) for (const key of search.keys()) keys.add(key);
  return [...keys].every((key) => sameValues(target.searchParams.getAll(key), search.getAll(key)));
}

function isPlainLeftClick(event: MouseEvent<HTMLAnchorElement>) {
  const anchor = event.currentTarget;
  return (
    event.button === 0 &&
    !event.metaKey &&
    !event.ctrlKey &&
    !event.shiftKey &&
    !event.altKey &&
    (!anchor.target || anchor.target === '_self') &&
    !anchor.hasAttribute('download')
  );
}

/**
 * An `<a>` that navigates on the client. Ctrl/cmd-click, new tabs and external URLs behave like a normal link. It sets
 * `aria-current="page"` on a link to the page on screen: the same path, one trailing slash aside, and the page's values
 * for each query parameter the link names (with `exactQuery`, for every parameter the page has too). A link with a `#`
 * is never marked, and an `aria-current` prop wins. After a navigation to another page, the router announces the page
 * and starts the focus over at the top of the document.
 */
export function Link({
  href,
  replace = false,
  scroll = true,
  prefetch = 'intent',
  reloadDocument = false,
  exactQuery = false,
  historyState,
  onClick,
  onMouseEnter,
  onFocus,
  onTouchStart,
  ...rest
}: LinkProps) {
  const router = useInternalRouter();
  const [pending, setPending] = useState<Promise<void> | null>(null);
  const pathname = usePathname();
  const page = useViewUrl();
  const search = useSearchParams();
  const basePath = useBasePath();
  const target = useViewHref(withBasePath(href, basePath));
  const warm = () => {
    if (prefetch === 'intent' && !reloadDocument) router.prefetch(href);
  };

  return (
    <Pending value={pending !== null}>
      <a
        href={target}
        aria-current={isCurrentPage(href, pathname, search, basePath, exactQuery) ? 'page' : undefined}
        {...rest}
        onClick={(event) => {
          // Read before the app's own onClick, which runs as the link is followed: where it moves the focus, such as
          // back to the button of a menu that closes, the router leaves it.
          const focusedAtStart = document.activeElement;
          onClick?.(event);
          if (event.defaultPrevented || reloadDocument || !isPlainLeftClick(event)) return;
          if (new URL(href, page).origin !== window.location.origin) return;
          event.preventDefault();
          const options = { scroll, focusedAtStart, source: 'link' as const, ...(historyState ? { historyState } : {}) };
          const navigation = replace ? router.replace(href, options) : router.push(href, options);
          setPending(navigation);
          const finish = () => setPending(current => current === navigation ? null : current);
          void navigation.then(finish, finish);
        }}
        onMouseEnter={(event) => {
          onMouseEnter?.(event);
          warm();
        }}
        onFocus={(event) => {
          onFocus?.(event);
          warm();
        }}
        onTouchStart={(event) => {
          onTouchStart?.(event);
          warm();
        }}
      />
    </Pending>
  );
}
