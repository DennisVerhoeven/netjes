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

let assets: Promise<Buffer> | undefined;

// Vite can reload this module without reloading the external WASM binding. The binding only permits one init.
const wasmKey = Symbol.for('netjes.og.wasm');
const realm: typeof globalThis & {
  [wasmKey]?: WeakMap<typeof initWasm, Promise<void>>;
} = globalThis;
const wasmInitializations = realm[wasmKey] ??= new WeakMap();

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
    throw new Error('ImageResponse only accepts inline raster image data URLs.');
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
  const svg = await satori(tree, {
    width, height,
    fonts: options.fonts?.length ? [...options.fonts] : [{ name: 'Geist', data: font, weight: 400 }],
    ...(load ? { loadAdditionalAsset: async (code, segment) => {
      const asset = await load(code, segment);
      if (typeof asset === 'string') checkSource(asset);
      return asset;
    } } : {}),
  });
  const image = new Resvg(svg, { font: { loadSystemFonts: false } });
  try {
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
