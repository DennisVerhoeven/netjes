// The Next.js Metadata API: `export const metadata` from pages and layouts, plus metadata sent by the C# loader
// (`.WithMetadata(...)`, the counterpart of generateMetadata). React 19 hoists the tags into <head>.

import { Fragment, createContext } from 'react';
import { folderOf } from './segments.ts';

/**
 * A title, a layout's `template` (`'%s · Site'`) and `default`, or an `absolute` title that skips templates. A
 * `default`, on a layout or a page, goes through the nearest `template` of the layouts above it like a string title,
 * never through the one beside it; a layout's `default` is also the title of the pages below it that set none.
 */
export type MetadataTitle = string | { default?: string; template?: string; absolute?: string };

/** An image for a link preview: `og:image` with `og:image:width`, `og:image:height` and `og:image:alt` when given, or `twitter:image` with `twitter:image:alt`. */
export type MetadataImage = { url: string | URL; width?: number; height?: number; alt?: string };

/** One image or several, each a URL (a string or a `URL`) or a `MetadataImage`, as Next.js takes them. */
type MetadataImages = string | URL | MetadataImage | (string | URL | MetadataImage)[];

/** An image with its URL as a string, as the tags are written from it. */
type ResolvedImage = Omit<MetadataImage, 'url'> & { url: string; type?: string };

/** A static image described by the server, including its response media type. */
export type FileMetadataImage = ResolvedImage & { type: string };

/** The files of one folder. The folder may have no layout of its own. */
export type FileMetadata = { segment: string; openGraph?: FileMetadataImage; twitter?: FileMetadataImage };

export function metadataWithFiles(
  segments: readonly { id: string; metadata?: Metadata | undefined }[],
  files: readonly FileMetadata[] = [],
): (Metadata | undefined)[] {
  if (files.length === 0) return segments.map((segment) => segment.metadata);
  const fields: (Metadata | undefined)[] = [];
  let i = 0;
  const append = (file: FileMetadata) => fields.push({
    ...(file.openGraph ? { openGraph: { images: file.openGraph } } : {}),
    ...(file.twitter ? { twitter: { images: file.twitter } } : {}),
  });
  for (const segment of segments) {
    const folder = folderOf(segment.id);
    // A folder without a layout can still provide files before the next layout.
    for (let file = files[i]; file && folder.startsWith(`${file.segment}/`); file = files[++i]) append(file);
    fields.push(segment.metadata);
    const ownFile = files[i];
    if (ownFile?.segment === folder) {
      append(ownFile);
      i++;
    }
  }
  for (const file of files.slice(i)) append(file);
  return fields;
}

/** The type of `export const metadata` in pages, layouts and special pages: the head tags a route sets, merged from the layouts down. */
export type Metadata = {
  title?: MetadataTitle;
  description?: string;
  keywords?: string[];
  authors?: { name: string; url?: string }[];
  robots?: string | { index?: boolean; follow?: boolean };
  alternates?: { canonical?: string; languages?: Record<string, string> };
  openGraph?: {
    title?: string;
    description?: string;
    url?: string;
    siteName?: string;
    type?: string;
    locale?: string;
    images?: MetadataImages;
  };
  twitter?: { card?: 'summary' | 'summary_large_image' | 'app' | 'player'; site?: string; creator?: string; title?: string; description?: string; images?: MetadataImages };
  icons?: { icon?: string; apple?: string };
  /** Prefer `viewport.themeColor` (`export const viewport`), which wins over this one. */
  themeColor?: string;
  /**
   * The base the relative URLs of `alternates`, `openGraph.url` and the Open Graph and Twitter images resolve against,
   * under the app's base path. Default: the server's `NetjesOptions.SiteUrl`; `null` leaves the URLs as they are.
   */
  metadataBase?: string | URL | null;
  /** A web app manifest's URL, linked with `<link rel="manifest">`. A `manifest.webmanifest` or `manifest.json` file at the root of `app/` wins. */
  manifest?: string;
  /** How the page behaves added to an iPhone's or iPad's home screen. */
  appleWebApp?: {
    /** Writes `<meta name="mobile-web-app-capable" content="yes">`: opened from the home screen, the page has no browser UI. */
    capable?: boolean;
    title?: string;
    statusBarStyle?: 'default' | 'black' | 'black-translucent';
    /** A startup screen's image, or one per screen size, each a URL or `{ url, media }`. */
    startupImage?: string | (string | { url: string; media?: string })[];
  };
  other?: Record<string, string>;
};

/** A theme color, for the color schemes or screens its `media` query matches. */
export type ThemeColorDescriptor = { color: string; media?: string };

/**
 * The type of `export const viewport` in layouts and pages: the `<meta name="viewport">`, `theme-color` and
 * `color-scheme` tags, merged from the layouts down to the page (later fields win). Every document has exactly one
 * viewport tag; without any of these it is `width=device-width, initial-scale=1`.
 */
export type Viewport = {
  width?: string | number;
  height?: string | number;
  initialScale?: number;
  minimumScale?: number;
  maximumScale?: number;
  userScalable?: boolean;
  viewportFit?: 'auto' | 'cover' | 'contain';
  interactiveWidget?: 'resizes-visual' | 'resizes-content' | 'overlays-content';
  /** One color, or one per color scheme: `[{ color: '#fff', media: '(prefers-color-scheme: light)' }, …]`. Wins over `metadata.themeColor`. */
  themeColor?: string | ThemeColorDescriptor | ThemeColorDescriptor[];
  colorScheme?: string;
};

/** What the document tells the head about the app: the metadata base, the base path and its metadata files. */
export type HeadInfo = {
  /** The server's `NetjesOptions.SiteUrl`, the default metadata base. */
  siteUrl?: string | undefined;
  basePath: string;
  /** The app has a manifest file, which the document links: `metadata.manifest` is left out. */
  manifestFile: boolean;
  /** The app has icon files, which the document links. */
  iconFiles: boolean;
};

/** Provided by the document's root; a tree without one (a component test) has no metadata base and no files. */
export const HeadContext = createContext<HeadInfo>({ basePath: '', manifestFile: false, iconFiles: false });

type OpenGraph = NonNullable<Metadata['openGraph']>;
type Twitter = NonNullable<Metadata['twitter']>;

/** The merged result: one title string, the images as a list, everything else merged field by field (later wins). */
export type ResolvedMetadata = Omit<Metadata, 'title' | 'openGraph' | 'twitter' | 'metadataBase'> & {
  title?: string;
  openGraph?: Omit<OpenGraph, 'images'> & { images?: ResolvedImage[] };
  twitter?: Omit<Twitter, 'images'> & { images?: ResolvedImage[] };
};

/**
 * The title that `title` stands for, given the template from the layouts above it. A string and a `default` go
 * through the template, an `absolute` title does not, and an object with no `default` and no `absolute` (a layout
 * that only sets a template) has no title of its own.
 */
function titleOf(title: MetadataTitle | undefined, template: string | undefined): string | undefined {
  if (title === undefined) return undefined;
  // A function replacer: a title such as "Save $& now" must not be read as a replacement pattern.
  const inTemplate = (text: string) => (template ? template.replace('%s', () => text) : text);
  if (typeof title === 'string') return inTemplate(title);
  if (title.absolute !== undefined) return title.absolute;
  return title.default === undefined ? undefined : inTemplate(title.default);
}

/** The images as a list of descriptors with string URLs; like Next.js, a null image or one without a URL is left out. */
function imagesOf(images: MetadataImages): ResolvedImage[] {
  return (Array.isArray(images) ? images : [images])
    // The types allow no null, but an untyped page can pass one.
    .filter((image) => !!image)
    .map((image) => (typeof image === 'string' || image instanceof URL ? { url: String(image) } : { ...image, url: String(image.url ?? '') }))
    .filter((image) => image.url !== '');
}

function withImages<T extends { images?: MetadataImages }>(group: T): Omit<T, 'images'> & { images?: ResolvedImage[] } {
  const { images, ...rest } = group;
  return images == null ? rest : { ...rest, images: imagesOf(images) };
}

/**
 * Merges the layouts' metadata (outermost first), the page's, and the server's. A layout's `title.template` applies
 * to the titles below it. `title.default`, on a layout or a page, goes through the templates above it like a string
 * title and never through its own; on a layout it is the title when nothing below sets one. `title.absolute` skips
 * templates.
 */
export function resolveMetadata(
  layouts: readonly (Metadata | undefined)[],
  page: Metadata | undefined,
  server?: Metadata,
  base: { siteUrl?: string | undefined; basePath?: string | undefined; localeAlternates?: Record<string, string> | undefined } = {},
): ResolvedMetadata {
  let resolved: ResolvedMetadata = {};
  let template: string | undefined;
  let metadataBase: string | URL | null | undefined = base.siteUrl;
  for (const metadata of [...layouts, page, server]) {
    if (!metadata) continue;
    const { title, openGraph, twitter, alternates, icons, other, metadataBase: ownBase, appleWebApp, ...rest } = metadata;
    resolved = { ...resolved, ...rest };
    if (ownBase !== undefined) metadataBase = ownBase;
    if (appleWebApp) resolved.appleWebApp = { ...resolved.appleWebApp, ...appleWebApp };
    if (title !== undefined) {
      // The template from above applies to every title but an absolute one, a default included. This title's own
      // template is stored after its title is written, so it applies only to the titles below.
      const own = titleOf(title, template);
      if (own !== undefined) resolved.title = own;
      if (typeof title === 'object' && title.template) template = title.template;
    }
    if (openGraph) resolved.openGraph = { ...resolved.openGraph, ...withImages(openGraph) };
    if (twitter) resolved.twitter = { ...resolved.twitter, ...withImages(twitter) };
    if (alternates) resolved.alternates = { ...resolved.alternates, ...alternates };
    if (icons) resolved.icons = { ...resolved.icons, ...icons };
    if (other) resolved.other = { ...resolved.other, ...other };
  }
  const generatedLanguages = resolved.alternates?.languages === undefined ? base.localeAlternates : undefined;
  if (generatedLanguages !== undefined) resolved.alternates = { ...resolved.alternates, languages: generatedLanguages };
  return fillTwitter(withAbsoluteUrls(resolved, metadataBase ?? null, base.basePath ?? '', generatedLanguages !== undefined));
}

/** Warnings given in this process (development only): each once. */
const warned = new Set<string>();

export function warnOnce(key: string, message: string) {
  if (process.env.NODE_ENV === 'production' || warned.has(key)) return;
  warned.add(key);
  console.warn(message);
}

/** A URL with a scheme (`https:`, `data:`): never resolved. */
const ABSOLUTE = /^[a-z][a-z\d+.-]*:/i;

/**
 * The listed URLs made absolute against `base` (ADR 0073): a root-relative path under the base path, unless it starts
 * with it already, as `<Link>` does; another relative one against the base path's folder. Without a base they stay as
 * given, and a relative image, which a link preview cannot load, is warned about once in development.
 */
function withAbsoluteUrls(resolved: ResolvedMetadata, base: string | URL | null, basePath: string, appRelativeLanguages: boolean): ResolvedMetadata {
  const root = base === null ? null : String(base).replace(/\/+$/, '');
  const absolute = (url: string): string => {
    if (root === null || url === '' || ABSOLUTE.test(url)) return url;
    // A network-path reference (//cdn.example/x) takes the base's scheme only: it names its own host.
    if (url.startsWith('//')) return new URL(url, `${root}/`).href;
    if (!url.startsWith('/')) return new URL(url, `${root}${basePath}/`).href;
    const under = basePath && (url === basePath || url.startsWith(`${basePath}/`) || url.startsWith(`${basePath}?`) || url.startsWith(`${basePath}#`));
    return `${root}${under ? '' : basePath}${url}`;
  };
  const images = (list: ResolvedImage[] | undefined) => {
    if (root === null && list?.some((image) => !ABSOLUTE.test(image.url) && !image.url.startsWith('//'))) {
      warnOnce(
        'relative-image',
        'netjes: a page has a relative og:image or twitter:image, and no metadata base to resolve it against, so link previews cannot load it. ' +
          'Set Netjes:SiteUrl on the server (NetjesOptions.SiteUrl), or metadataBase in the metadata.',
      );
    }
    return list?.map((image) => ({ ...image, url: absolute(image.url) }));
  };
  const result: ResolvedMetadata = { ...resolved };
  if (resolved.alternates) {
    const { canonical, languages } = resolved.alternates;
    // Generated paths are known to be below the app's base path, even when their first segment has the same name.
    const languageUrl = (path: string) => appRelativeLanguages ? `${root ?? ''}${basePath}${path}` : absolute(path);
    result.alternates = {
      ...resolved.alternates,
      ...(canonical !== undefined ? { canonical: absolute(canonical) } : {}),
      ...(languages ? { languages: Object.fromEntries(Object.entries(languages).map(([lang, href]) => [lang, languageUrl(href)])) } : {}),
    };
  }
  if (resolved.openGraph) {
    const ogImages = images(resolved.openGraph.images);
    result.openGraph = {
      ...resolved.openGraph,
      ...(resolved.openGraph.url !== undefined ? { url: absolute(resolved.openGraph.url) } : {}),
      ...(ogImages ? { images: ogImages } : {}),
    };
  }
  if (resolved.twitter?.images) result.twitter = { ...resolved.twitter, images: images(resolved.twitter.images)! };
  return result;
}

/** The merged viewport: the layouts' and the page's, later fields winning, over `width=device-width, initial-scale=1`. */
export function resolveViewport(layouts: readonly (Viewport | undefined)[], page: Viewport | undefined): Viewport {
  let resolved: Viewport = { width: 'device-width', initialScale: 1 };
  for (const viewport of [...layouts, page]) if (viewport) resolved = { ...resolved, ...viewport };
  return resolved;
}

/** The `content` of the viewport tag, as Next.js writes it. */
export function viewportContent(viewport: Viewport): string {
  const parts: [string, string | number | boolean | undefined][] = [
    ['width', viewport.width],
    ['height', viewport.height],
    ['initial-scale', viewport.initialScale],
    ['minimum-scale', viewport.minimumScale],
    ['maximum-scale', viewport.maximumScale],
    ['user-scalable', viewport.userScalable === undefined ? undefined : viewport.userScalable ? 'yes' : 'no'],
    ['viewport-fit', viewport.viewportFit],
    ['interactive-widget', viewport.interactiveWidget],
  ];
  return parts.filter(([, value]) => value !== undefined && value !== '').map(([key, value]) => `${key}=${String(value)}`).join(', ');
}

function themeColors(color: Viewport['themeColor']): ThemeColorDescriptor[] {
  if (color === undefined || color === '') return [];
  return (Array.isArray(color) ? color : [typeof color === 'string' ? { color } : color]).filter((entry) => !!entry?.color);
}

/**
 * Every tag a route puts in the head besides the document's own: the one viewport tag, the theme colors (the
 * viewport's, or else the metadata's) and the color scheme, then the metadata's tags when it has any.
 */
export function HeadTags({ viewport, metadata, head }: { viewport: Viewport; metadata?: ResolvedMetadata | undefined; head: HeadInfo }) {
  const colors = themeColors(viewport.themeColor ?? metadata?.themeColor);
  return (
    <>
      <meta name="viewport" content={viewportContent(viewport)} />
      {colors.map((entry, index) => (
        <meta key={`${index}:${entry.color}`} name="theme-color" content={entry.color} {...(entry.media ? { media: entry.media } : {})} />
      ))}
      {viewport.colorScheme && <meta name="color-scheme" content={viewport.colorScheme} />}
      {metadata && <MetadataTags metadata={metadata} manifestFile={head.manifestFile} />}
    </>
  );
}

/**
 * Next.js's last step, once everything is merged: with Open Graph or Twitter metadata, Twitter takes the title,
 * description and images it does not set from Open Graph, or the page's title (as its templates made it) and
 * description where there is no Open Graph one. Without a card it gets `summary_large_image` when its own images have
 * one, or with no twitter metadata at all the images it took, and `summary` otherwise.
 */
function fillTwitter(resolved: ResolvedMetadata): ResolvedMetadata {
  const { openGraph: og, twitter } = resolved;
  if (!og && !twitter) return resolved;
  const title = twitter?.title || og?.title || resolved.title;
  const description = twitter?.description || og?.description || resolved.description;
  const images = twitter?.images ?? og?.images;
  const card = twitter?.card ?? ((twitter ? twitter.images : images)?.length ? 'summary_large_image' : 'summary');
  return {
    ...resolved,
    twitter: {
      ...twitter,
      card,
      ...(title ? { title } : {}),
      ...(description ? { description } : {}),
      ...(images ? { images } : {}),
    },
  };
}

function robotsContent(robots: Metadata['robots']): string | undefined {
  if (robots === undefined || typeof robots === 'string') return robots;
  return `${robots.index === false ? 'noindex' : 'index'}, ${robots.follow === false ? 'nofollow' : 'follow'}`;
}

/**
 * A `viewport` among `other`'s names, in any case: the route tree writes the one viewport tag every document has, from
 * `export const viewport`, so a second one is left out, with a warning in development.
 */
function isViewport(name: string): boolean {
  if (name.trim().toLowerCase() !== 'viewport') return false;
  warnOnce(
    'other-viewport',
    "netjes: metadata.other sets a viewport, which Netjes leaves out: every document has one viewport tag. Set it with export const viewport in a layout or page.",
  );
  return true;
}

/**
 * The tags for resolved metadata; rendered anywhere, React puts them in <head>. The theme color is written with the
 * viewport (`HeadTags`), and `metadata.manifest` is left out when the app has a manifest file, which the document links.
 */
export function MetadataTags({ metadata, manifestFile = false }: { metadata: ResolvedMetadata; manifestFile?: boolean }) {
  const og = metadata.openGraph;
  const twitter = metadata.twitter;
  const robots = robotsContent(metadata.robots);
  // As in Next.js, an empty Open Graph title or description counts as not set, and an empty tag is not written.
  const ogTitle = og ? og.title || metadata.title : undefined;
  const ogDescription = og ? og.description || metadata.description : undefined;
  const apple = metadata.appleWebApp;
  const startupImages = (apple?.startupImage === undefined ? [] : Array.isArray(apple.startupImage) ? apple.startupImage : [apple.startupImage])
    .map((image) => (typeof image === 'string' ? { url: image } : image))
    .filter((image): image is { url: string; media?: string } => !!image?.url);
  return (
    <>
      {metadata.title !== undefined && <title>{metadata.title}</title>}
      {metadata.description !== undefined && <meta name="description" content={metadata.description} />}
      {metadata.keywords && <meta name="keywords" content={metadata.keywords.join(', ')} />}
      {metadata.authors?.map((author) => <meta key={author.name} name="author" content={author.name} />)}
      {robots && <meta name="robots" content={robots} />}
      {metadata.alternates?.canonical && <link rel="canonical" href={metadata.alternates.canonical} />}
      {Object.entries(metadata.alternates?.languages ?? {}).map(([lang, href]) => (
        <link key={lang} rel="alternate" hrefLang={lang} href={href} />
      ))}
      {metadata.icons?.icon && <link rel="icon" href={metadata.icons.icon} />}
      {metadata.icons?.apple && <link rel="apple-touch-icon" href={metadata.icons.apple} />}
      {metadata.manifest && !manifestFile && <link rel="manifest" href={metadata.manifest} />}
      {apple?.capable && <meta name="mobile-web-app-capable" content="yes" />}
      {apple?.title && <meta name="apple-mobile-web-app-title" content={apple.title} />}
      {apple?.statusBarStyle && <meta name="apple-mobile-web-app-status-bar-style" content={apple.statusBarStyle} />}
      {startupImages.map((image, index) => (
        <link key={`${index}:${image.url}`} rel="apple-touch-startup-image" href={image.url} {...(image.media ? { media: image.media } : {})} />
      ))}
      {ogTitle && <meta property="og:title" content={ogTitle} />}
      {ogDescription && <meta property="og:description" content={ogDescription} />}
      {og?.url && <meta property="og:url" content={og.url} />}
      {og?.siteName && <meta property="og:site_name" content={og.siteName} />}
      {og?.type && <meta property="og:type" content={og.type} />}
      {og?.locale && <meta property="og:locale" content={og.locale} />}
      {og?.images?.map((image, index) => (
        <Fragment key={`${index}:${image.url}`}>
          <meta property="og:image" content={image.url} />
          {image.type && <meta property="og:image:type" content={image.type} />}
          {!!image.width && <meta property="og:image:width" content={String(image.width)} />}
          {!!image.height && <meta property="og:image:height" content={String(image.height)} />}
          {!!image.alt && <meta property="og:image:alt" content={image.alt} />}
        </Fragment>
      ))}
      {twitter?.card && <meta name="twitter:card" content={twitter.card} />}
      {twitter?.site && <meta name="twitter:site" content={twitter.site} />}
      {twitter?.creator && <meta name="twitter:creator" content={twitter.creator} />}
      {twitter?.title && <meta name="twitter:title" content={twitter.title} />}
      {twitter?.description && <meta name="twitter:description" content={twitter.description} />}
      {twitter?.images?.map((image, index) => (
        <Fragment key={`${index}:${image.url}`}>
          <meta name="twitter:image" content={image.url} />
          {!!image.alt && <meta name="twitter:image:alt" content={image.alt} />}
        </Fragment>
      ))}
      {Object.entries(metadata.other ?? {})
        .filter(([name]) => !isViewport(name))
        .map(([name, content]) => (
          <meta key={name} name={name} content={content} />
        ))}
    </>
  );
}
