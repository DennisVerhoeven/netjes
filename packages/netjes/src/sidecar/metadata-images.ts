type ImageModule = {
  default: (input: { params: Record<string, string>; props: unknown }) => unknown;
  alt?: unknown;
  size?: unknown;
  contentType?: unknown;
};

const defaultSize = { width: 1200, height: 630 };
const png = 'image/png';
const signature = Buffer.from('89504e470d0a1a0a', 'hex');

function record(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function imageInfo(module: ImageModule) {
  const size = module.size ?? defaultSize;
  if (!record(size) || typeof size.width !== 'number' || typeof size.height !== 'number'
      || !Number.isInteger(size.width) || !Number.isInteger(size.height)
      || size.width < 1 || size.height < 1 || size.width > 4096 || size.height > 4096
      || size.width * size.height > 4_194_304) {
    throw new Error('Generated social image size must use positive integers and fit within 4,194,304 pixels.');
  }
  if (module.contentType !== undefined && module.contentType !== png) {
    throw new Error('Generated social images must use image/png.');
  }
  if (module.alt !== undefined && (typeof module.alt !== 'string' || Buffer.byteLength(module.alt) > 1024)) {
    throw new Error('Generated social image alt must be a string of at most 1024 UTF-8 bytes.');
  }
  return { width: size.width, height: size.height, contentType: png, alt: module.alt };
}

async function pngBytes(response: Response, limit: number): Promise<Buffer> {
  const reader = response.body?.getReader();
  if (!reader) throw new Error('The generated image has no body.');
  let size = 0;
  const chunks: Uint8Array[] = [];
  try {
    for (;;) {
      const { value, done } = await reader.read();
      if (done) return Buffer.concat(chunks, size);
      size += value.byteLength;
      if (size > limit) {
        await reader.cancel();
        throw new Error('The generated image is too large.');
      }
      chunks.push(value);
    }
  } finally {
    reader.releaseLock();
  }
}

/** The module map is closed over: a request never supplies an import path. */
export function metadataImages(modules: Record<string, () => Promise<ImageModule>>) {
  return async (kind: 'image' | 'image-info', input: unknown): Promise<{
    status: number;
    type?: string;
    body?: Buffer | string;
  }> => {
    if (!record(input) || typeof input.file !== 'string') return { status: 400 };
    if (!Object.hasOwn(modules, input.file)) return { status: 404 };
    const load = modules[input.file];
    if (!load) return { status: 404 };
    const module = await load();
    const info = imageInfo(module);
    if (kind === 'image-info') return { status: 200, type: 'application/json', body: JSON.stringify(info) };

    const { params, props } = input;
    if (!record(params) || !Object.values(params).every(v => typeof v === 'string')) return { status: 400 };
    if (typeof module.default !== 'function') throw new Error('A generated social image needs a default export.');
    const response = await module.default({ params: params as Record<string, string>, props });
    if (response instanceof Response && response.status === 404) return { status: 404 };
    if (!(response instanceof Response) || response.status !== 200 || response.headers.get('content-type') !== png) {
      throw new Error('The generator must return an ImageResponse with a PNG.');
    }
    const limit = (input.file.split('/').at(-1)?.startsWith('twitter-image.') ? 5 : 8) * 1024 * 1024;
    const bytes = await pngBytes(response, limit);
    if (bytes.length < 33 || !bytes.subarray(0, 8).equals(signature) || bytes.toString('ascii', 12, 16) !== 'IHDR'
        || bytes.readUInt32BE(16) !== info.width || bytes.readUInt32BE(20) !== info.height) {
      throw new Error('The generated PNG dimensions must match the exported size.');
    }
    return { status: 200, type: png, body: bytes };
  };
}
