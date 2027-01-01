import { type ReactNode, useMemo } from 'react';
import { Form, type FormAction, type FormProps, SubmitButton, type SubmitButtonProps } from './form.tsx';
import { type Href, isHrefShape } from './href.ts';
import { Link, type LinkProps } from './link.tsx';
import { isDotSegment, type Placement } from './payload.ts';
import { comparable, covers } from './placement.ts';
import { type NavigateOptions, type Router, useHref, usePagePayload, usePathname, useRouter } from './router.tsx';

/** The props of a page package's `<Link>`: those of the core `<Link>`, with an href below the package's mount. */
export type MountedLinkProps<THref extends string = string> = Omit<LinkProps, 'href'> & { href: THref };

/** The props of a page package's `<Form>`: those of the core `<Form>`, with a URL `action` below the package's mount. */
export type MountedFormProps<THref extends string = string> = Omit<FormProps, 'action'> & { action?: THref | FormAction };

/** The props of a page package's `<SubmitButton>`, with a URL `formAction` below the package's mount. */
export type MountedSubmitButtonProps<THref extends string = string> = Omit<SubmitButtonProps, 'formAction'> & {
  formAction?: THref | Exclude<SubmitButtonProps['formAction'], string>;
};

/** The client router, as a page package's `useRouter()` returns it: `push`, `replace` and `prefetch` go below its mount. */
export type MountedRouter<THref extends string = string> = Omit<Router, 'push' | 'replace' | 'prefetch'> & {
  push(href: THref, options?: NavigateOptions): Promise<void>;
  replace(href: THref, options?: NavigateOptions): Promise<void>;
  prefetch(href: THref): void;
};

/** What {@link mounted} returns: the links, forms and router hooks of one page package. */
export type Mounted<THref extends string = string> = {
  /**
   * A `<Link>` whose href is below the mount: `/articles` goes to `/help/articles` for a package mounted at `/help`. An
   * app can put some of the package's pages at a second prefix: a link to one of those goes there, here and in all below.
   */
  Link: (props: MountedLinkProps<THref>) => ReactNode;
  /** A `<Form>` whose URL `action` is below the mount. Without one it posts to the page on screen, as the core `<Form>`. */
  Form: (props: MountedFormProps<THref>) => ReactNode;
  /** A `<SubmitButton>` whose URL `formAction` is below the mount. */
  SubmitButton: (props: MountedSubmitButtonProps<THref>) => ReactNode;
  /** The client router, whose `push`, `replace` and `prefetch` take hrefs below the mount. */
  useRouter: () => MountedRouter<THref>;
  /**
   * The path of the page on screen below the mount, without the base path: `/articles/x` for `/help/articles/x`, and
   * `/` for the mount itself. A page outside the mount gets its whole path, as the core `usePathname` gives it.
   */
  usePathname: () => string;
  /**
   * An href below the mount, under the base path, for a plain `<a>`, another attribute or a `fetch`: a page's, or an
   * endpoint's from the package's `endpointUrl()`. Untyped, as the core `useHref`.
   */
  useHref: (href: string) => string;
};

/** Where the app has a package: its URL for the page on screen, null without a value for the prefix, and its second prefix. */
type Mount = { url: string | null; placement?: Placement | undefined };

/** The package's mount for the page on screen, from the payload. */
function useMountOrNull(name: string): Mount {
  const { mounts, placements } = usePagePayload();
  const url = mounts && Object.hasOwn(mounts, name) ? mounts[name] : undefined;
  if (url === undefined) {
    throw new Error(`netjes: the page package '${name}' is not mounted: map it with app.MapPagePackage(...) before app.MapPages()`);
  }
  return { url, placement: placements && Object.hasOwn(placements, name) ? placements[name] : undefined };
}

/** The package's mount for the page on screen; throws when the page has no URL for it. */
function useMount(name: string): Mount {
  const mount = useMountOrNull(name);
  if (!mount.placement) urlOf(mount.url, name);
  return mount;
}

function urlOf(url: string | null, name: string): string {
  if (url === null) throw new Error(`netjes: '${name}' is mounted at a prefix with a value, and this page has none for it`);
  return url;
}

/** `pathname` without `prefix` in front, `/` for the prefix itself; null when it is not below the prefix. */
function below(pathname: string, prefix: string | null): string | null {
  if (prefix === null) return null;
  if (prefix === '/') return pathname;
  const folders = prefix.split('/').slice(1);
  const segments = pathname.split('/').slice(1);
  if (segments.length < folders.length || folders.some((segment, i) => comparable(segment) !== comparable(segments[i] ?? ''))) return null;
  return `/${segments.slice(folders.length).join('/')}`;
}

/**
 * The package's path of `pathname`; the whole path when it is not below the mount. With a second prefix, the path is
 * below the one that has it: the app can have pages of its own at the other.
 */
function belowMount(pathname: string, { url, placement }: Mount): string {
  if (!placement) return below(pathname, url) ?? pathname;
  const depth = (prefix: string | null) => prefix?.split('/').filter(Boolean).length ?? 0;
  const prefixes = [{ url, placed: false }, { url: placement.url, placed: true }].sort((a, b) => depth(b.url) - depth(a.url));
  for (const prefix of prefixes) {
    const path = below(pathname, prefix.url);
    if (path !== null && covers(path, placement) === prefix.placed) return path;
  }
  return pathname;
}

/**
 * `href` below the mount, or below its second prefix when that has the path: a path gets the prefix in front, and a link
 * within the page on screen (`?…`, `#…`) passes through. Anything else throws, as does a path with a dot segment, which
 * would climb out of the mount.
 */
function underMount(href: string, { url, placement }: Mount, name: string): string {
  const withinThePage = href.startsWith('?') || href.startsWith('#');
  const path = href.split(/[?#]/, 1)[0] ?? '';
  // Browsers read a backslash in a path as a slash, and %2e as a dot.
  if (!isHrefShape(href) || (!withinThePage && (!href.startsWith('/') || path.split(/[/\\]/).some(isDotSegment)))) {
    throw new Error(
      `netjes: '${href}' is no link below the mount of '${name}': start it with '/' (but not '//' or '/\\'), with no '.' or ` +
        "'..' segment, or with '?' or '#'. Link to another site, or elsewhere in the app, with the Link from 'netjes'.",
    );
  }
  if (withinThePage) return href;
  const mount = urlOf(placement && covers(href, placement) ? placement.url : url, name);
  if (mount === '/') return href;
  return href === '/' || href[1] === '?' || href[1] === '#' ? mount + href.slice(1) : mount + href;
}

/**
 * The links, forms and router hooks of the page package `name`, its npm name, bound to where the app mounted it. Each
 * puts the package's URL for the page on screen in front of its hrefs, and the base path in front of that, so a
 * package links to its own pages as if it were mounted at the root. A package's generated file calls it once:
 * `export const { Link, Form, SubmitButton, useRouter, usePathname, useHref } = mounted<MountHref>('@acme/help-center')`.
 */
export function mounted<THref extends string = string>(name: string): Mounted<THref> {
  function MountedLink({ href, ...rest }: MountedLinkProps<THref>) {
    const mount = useMount(name);
    return <Link href={underMount(href, mount, name) as Href} {...rest} />;
  }

  function MountedForm({ action, ...rest }: MountedFormProps<THref>) {
    const mount = useMount(name);
    const url = typeof action === 'string' ? underMount(action, mount, name) : action;
    return <Form {...(url === undefined ? {} : { action: url })} {...rest} />;
  }

  function MountedSubmitButton({ formAction, ...rest }: MountedSubmitButtonProps<THref>) {
    const mount = useMount(name);
    return <SubmitButton formAction={typeof formAction === 'string' ? underMount(formAction, mount, name) : formAction} {...rest} />;
  }

  function useMountedRouter(): MountedRouter<THref> {
    const router = useRouter();
    // Each payload brings the same mount in an object of its own.
    const mount = JSON.stringify(useMount(name));
    return useMemo(() => {
      const under = (href: THref) => underMount(href, JSON.parse(mount) as Mount, name) as Href;
      return {
        push: (href, options) => router.push(under(href), options),
        replace: (href, options) => router.replace(under(href), options),
        prefetch: (href) => router.prefetch(under(href)),
        refresh: () => router.refresh(),
        back: () => router.back(),
        forward: () => router.forward(),
      };
    }, [router, mount]);
  }

  function useMountedPathname(): string {
    return belowMount(usePathname(), useMountOrNull(name));
  }

  function useMountedHref(href: string): string {
    return useHref(underMount(href, useMount(name), name));
  }

  return {
    Link: MountedLink,
    Form: MountedForm,
    SubmitButton: MountedSubmitButton,
    useRouter: useMountedRouter,
    usePathname: useMountedPathname,
    useHref: useMountedHref,
  };
}
