import { AsyncLocalStorage } from 'node:async_hooks';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import path from 'node:path';
import { cloneElement, Fragment, isValidElement } from 'react';
import type { ReactElement, ReactNode } from 'react';
import satori from 'satori';
import type { Font, SatoriOptions } from 'satori';
import { initWasm, Resvg } from '@resvg/resvg-wasm';

export type { MetadataImageProps } from './props.ts';

export type ImageResponseOptions = ResponseInit & {
  width?: number;
  height?: number;
  fonts?: readonly Font[];
  loadAdditionalAsset?: NonNullable<SatoriOptions['loadAdditionalAsset']>;
};

const MAX_PIXELS = 4_194_304;
const rasterData = /^data:image\/(?:png|jpeg|gif|webp);base64,[a-z0-9+/]+=*$/i;
const inlineOnly = 'ImageResponse only accepts inline raster image data URLs.';

let assets: Promise<Buffer> | undefined;

// Vite can reload this module without reloading the external WASM binding. The binding only permits one init.
const wasmKey = Symbol.for('netjes.og.wasm');
const fetchGuardKey = Symbol.for('netjes.og.fetch-guard');
const realm: typeof globalThis & {
  [wasmKey]?: WeakMap<typeof initWasm, Promise<void>>;
  [fetchGuardKey]?: ReturnType<typeof createFetchGuard>;
} = globalThis;
const wasmInitializations = realm[wasmKey] ??= new WeakMap();
const fetchGuard = realm[fetchGuardKey] ??= createFetchGuard();

function createFetchGuard() {
  const scope = new AsyncLocalStorage<{ blocked: boolean }>();
  let pending = 0;
  let restore: (() => void) | undefined;

  return {
    async render(draw: () => Promise<string>): Promise<string> {
      if (pending === 0) {
        // Satori probes fetch at its external image resolver, before DNS. A scoped getter
        // blocks that probe after Satori has applied CSS without intercepting page SSR fetches.
        const descriptor = Object.getOwnPropertyDescriptor(globalThis, 'fetch');
        let fetch = globalThis.fetch;
        Object.defineProperty(globalThis, 'fetch', {
          configurable: true,
          enumerable: descriptor?.enumerable ?? true,
          get() {
            const render = scope.getStore();
            if (render) {
              render.blocked = true;
              throw new Error(inlineOnly);
            }
            return descriptor?.get ? descriptor.get.call(globalThis) : fetch;
          },
          set(value: typeof fetch) {
            if (descriptor?.set) descriptor.set.call(globalThis, value);
            else fetch = value;
          },
        });
        restore = () => {
          if (descriptor && !('value' in descriptor)) Object.defineProperty(globalThis, 'fetch', descriptor);
          else Object.defineProperty(globalThis, 'fetch', { configurable: true, writable: true,
            enumerable: descriptor?.enumerable ?? true, ...descriptor, value: fetch });
        };
      }
      pending++;
      try {
        const render = { blocked: false };
        const svg = await scope.run(render, draw);
        if (render.blocked) throw new Error(inlineOnly);
        return svg;
      } finally {
        if (--pending === 0) {
          restore?.();
          restore = undefined;
        }
      }
    },
    appAsset: <T>(load: () => T): T => scope.exit(load),
  };
}

function defaultFont(): Promise<Buffer> {
  return assets ??= (async () => {
    const entry = process.env.NETJES_SERVER_ENTRY;
    const bundled = process.env.NETJES_MODE === 'production' && entry
      ? path.join(path.dirname(entry), 'netjes-og')
      : undefined;
    const require = createRequire(process.env.NETJES_ROOT
      ? path.join(process.env.NETJES_ROOT, 'package.json')
      : import.meta.url);
    let init = wasmInitializations.get(initWasm);
    if (!init) {
      init = readFile(bundled ? path.join(bundled, 'resvg.wasm') : require.resolve('@resvg/resvg-wasm/index_bg.wasm'))
        .then(wasm => initWasm(wasm));
      wasmInitializations.set(initWasm, init);
    }
    const [font] = await Promise.all([
      readFile(bundled ? path.join(bundled, 'Geist-Regular.ttf') : new URL('../../src/og/Geist-Regular.ttf', import.meta.url)),
      init,
    ]);
    return font;
  })();
}

function checkSource(source: unknown): void {
  if (typeof source !== 'string' || !rasterData.test(source)) {
    throw new Error(inlineOnly);
  }
}

function checkRasterizerImages(svg: string, allowJsxShapes = true): void {
  // Satori serializes attributes with double quotes and escapes XML delimiters in their values.
  const shapePrefix = 'data:image/svg+xml;utf8,';
  for (const [image] of svg.matchAll(/<(?:[^:\s/>]+:)?(?:image|feImage)(?=[\s/>])[^>]*>/g)) {
    for (const [, source] of image.matchAll(/\s(?:[^:\s=]+:)?href="([^"]*)"/g)) {
      // Satori emits JSX <svg> in this encoding, but normalizes SVG image resources from CSS to base64.
      if (allowJsxShapes && source?.startsWith(shapePrefix + '%3Csvg ')) {
        checkRasterizerImages(decodeURIComponent(source.slice(shapePrefix.length)), false);
      } else {
        checkSource(source);
      }
    }
  }
}

// Expand components once, before Satori can resolve images in the host elements they produce. Do not hand it a
// component (or unevaluated children) that could create a second, unchecked tree on its layout pass.
function inlineImages(node: ReactNode): ReactNode {
  if (Array.isArray(node)) return (node as ReactNode[]).map(inlineImages);
  if (!isValidElement<Record<string, unknown>>(node)) {
    if (node == null || ['string', 'number', 'bigint', 'boolean'].includes(typeof node)) return node;
    throw new Error('ImageResponse expects JSX, text, or an array of those.');
  }
  if (typeof node.type === 'function') {
    return inlineImages((node.type as (props: Record<string, unknown>) => ReactNode)(node.props));
  }
  if (typeof node.type !== 'string' && node.type !== Fragment) {
    throw new Error('ImageResponse supports host elements and plain function components.');
  }
  for (const [key, value] of Object.entries(node.props)) {
    if (key === 'children' || value == null) continue;
    if (/^(?:src|href|xlink:?href|poster)$/i.test(key)) checkSource(value);
    if (/^(?:srcset|tw|dangerouslysetinnerhtml)$/i.test(key)) {
      throw new Error(`ImageResponse does not support the '${key}' prop.`);
    }
    const styles = key === 'style' && typeof value === 'object' ? Object.values(value) : [value];
    for (const style of styles) {
      if (typeof style !== 'string') continue;
      if (key === 'style' && (style.includes('\\') || style.includes('/*'))) {
        throw new Error('ImageResponse does not support CSS escapes or comments in styles.');
      }
      for (const [, url] of style.matchAll(/\burl\s*\(\s*([^)]*?)\s*\)/gi)) {
        checkSource(url?.replace(/^(['"])(.*)\1$/, '$2'));
      }
    }
  }
  const children = node.props.children as ReactNode;
  return cloneElement(node, undefined, inlineImages(children));
}

async function render(element: ReactElement, options: ImageResponseOptions, width: number, height: number) {
  const tree = inlineImages(element);
  const font = await defaultFont();
  const load = options.loadAdditionalAsset;
  const svg = await fetchGuard.render(() => satori(tree, {
    width, height,
    fonts: options.fonts?.length ? [...options.fonts] : [{ name: 'Geist', data: font, weight: 400 }],
    ...(load ? { loadAdditionalAsset: async (code, segment) => {
      const asset = await fetchGuard.appAsset(() => load(code, segment));
      if (typeof asset === 'string') checkSource(asset);
      return asset;
    } } : {}),
  }));
  checkRasterizerImages(svg);
  const image = new Resvg(svg, { font: { loadSystemFonts: false } });
  try {
    if (image.imagesToResolve().length) throw new Error(inlineOnly);
    const pixels = image.render();
    try {
      return pixels.asPng();
    } finally {
      pixels.free();
    }
  } finally {
    image.free();
  }
}

/** Draws JSX to a PNG in the Node sidecar. Fonts and pictures are supplied as bytes, not fetched. */
export class ImageResponse extends Response {
  constructor(element: ReactElement, options: ImageResponseOptions = {}) {
    const { width = 1200, height = 630, status = 200, statusText = '' } = options;
    if (!Number.isInteger(width) || !Number.isInteger(height) || width < 1 || height < 1
        || width > 4096 || height > 4096 || width * height > MAX_PIXELS) {
      throw new RangeError('ImageResponse dimensions must be positive integers, at most 4096 per side and 4,194,304 pixels in total.');
    }
    if ('emoji' in options) {
      throw new Error('ImageResponse does not fetch emoji. Use loadAdditionalAsset with inline image data.');
    }
    const headers = new Headers(options.headers);
    headers.set('content-type', 'image/png');
    super(new ReadableStream<Uint8Array>({
      async start(controller) {
        controller.enqueue(await render(element, options, width, height));
        controller.close();
      },
    }), { status, statusText, headers });
  }
}
