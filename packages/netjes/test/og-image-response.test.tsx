// @vitest-environment node
import { spawn, spawnSync } from 'node:child_process';
import { once } from 'node:events';
import { copyFile, mkdir, mkdtemp, readFile, readdir, rm, writeFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import path from 'node:path';
import { createInterface } from 'node:readline';
import { build, createServer } from 'vite';
import netjes from '../vite/plugin.mjs';
import { expect, test, vi } from 'vitest';
import { ImageResponse } from '../src/og/index.ts';

test('the documented font decoding type-checks in the scaffold app', async () => {
  const root = await mkdtemp(path.join(import.meta.dirname, '.og-'));
  try {
    const guide = await readFile(new URL('../../../docs/guides/metadata.md', import.meta.url), 'utf8');
    const snippet = /```tsx\n(import brandFont[\s\S]*?)```/.exec(guide)?.[1];
    expect(snippet).toBeDefined();
    await copyFile(new URL('../template/tsconfig.app.json', import.meta.url), path.join(root, 'tsconfig.json'));
    await mkdir(path.join(root, 'app'));
    await writeFile(path.join(root, 'app', 'opengraph-image.tsx'), snippet ?? '');
    const tsc = path.join(path.dirname(createRequire(import.meta.url).resolve('typescript/package.json')), 'bin', 'tsc');
    const { status, stdout, stderr } = spawnSync(process.execPath, [tsc, '-p', root, '--pretty', 'false'], { encoding: 'utf8' });
    expect(status, stdout + stderr).toBe(0);
  } finally {
    await rm(root, { force: true, recursive: true });
  }
}, 15_000);

test('the build rejects public files that shadow a generated image at an inherited address', async () => {
  const root = await mkdtemp(path.join(import.meta.dirname, '.og-'));
  try {
    const folder = path.join(root, 'app', '[slug]');
    const publicFolder = path.join(root, 'public', 'welcome', 'details');
    await mkdir(path.join(folder, 'details'), { recursive: true });
    await mkdir(publicFolder, { recursive: true });
    await writeFile(path.join(root, 'package.json'), '{"type":"module"}');
    await writeFile(path.join(folder, 'details', 'page.tsx'), 'export default function Page() { return null; }');
    await writeFile(path.join(folder, 'opengraph-image.tsx'), 'export default function Image() { return null; }');
    await writeFile(path.join(publicFolder, 'opengraph-image-2dded012b9e7.png'), '');
    await expect(build({ root, configFile: false, logLevel: 'silent',
      plugins: netjes({ tailwind: false, query: false }), build: { ssr: true } }).then(() => null))
      .rejects.toThrow('generated social image app/[slug]/opengraph-image.png conflicts with');
  } finally {
    await rm(root, { force: true, recursive: true });
  }
}, 15_000);

test('ImageResponse rasterizes JSX and text to a PNG at the requested size', async () => {
  const response = new ImageResponse(
    <div style={{ display: 'flex', color: 'white', background: 'black' }}>A share card</div>,
    { width: 320, height: 180 },
  );
  expect(response.headers.get('content-type')).toBe('image/png');
  const png = Buffer.from(await response.arrayBuffer());
  expect(png.subarray(0, 8).toString('hex')).toBe('89504e470d0a1a0a');
  expect([png.readUInt32BE(16), png.readUInt32BE(20)]).toEqual([320, 180]);
});

test('ImageResponse rejects external image sources returned by JSX components or hidden in CSS', async () => {
  function Picture() {
    return <img alt="" src="//images.example.test/photo.png" />;
  }
  for (const element of [
    <Picture />,
    <div style={{ backgroundImage: 'url("https://images.example.test/photo.png")' }} />,
  ]) {
    await expect(new ImageResponse(element).arrayBuffer()).rejects.toThrow('inline raster image data URLs');
  }
  expect(() => new ImageResponse(<div />, { width: 8000 })).toThrow(RangeError);
});

test('ImageResponse rejects stylesheet image resources before they reach fetch', async () => {
  const fetch = vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(null, { status: 404 }));
  try {
    const response = new ImageResponse(
      <div style={{ display: 'flex' }}>
        <style>{'.card { background-image: url("https://192.0.2.1/picture.png"); }'}</style>
        <div className="card">A share card</div>
      </div>,
      { width: 120, height: 63 },
    );
    await expect(response.arrayBuffer()).rejects.toThrow('inline raster image data URLs');
    expect(fetch).not.toHaveBeenCalled();
    expect(globalThis.fetch).toBe(fetch);
  } finally {
    fetch.mockRestore();
  }
});

test('ImageResponse rejects SVG image data from stylesheets while allowing raster data and JSX shapes', async () => {
  const withBackground = (source: string) => new ImageResponse(
    <div style={{ display: 'flex' }}>
      <style>{`.card { background-image: url("${source}"); }`}</style>
      <div className="card" style={{ display: 'flex', width: 120, height: 63 }}>
        <svg width="20" height="20" viewBox="0 0 20 20"><rect width="20" height="20" fill="green" /></svg>
      </div>
    </div>,
    { width: 120, height: 63 },
  );
  const svg = Buffer.from('<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"><rect width="10" height="10" fill="red"/></svg>');
  await expect(withBackground(`data:image/svg+xml;base64,${svg.toString('base64')}`).arrayBuffer())
    .rejects.toThrow('inline raster image data URLs');
  const png = Buffer.from(await new ImageResponse(<div style={{ background: 'red' }} />, { width: 2, height: 2 }).arrayBuffer());
  await expect(withBackground(`data:image/png;base64,${png.toString('base64')}`).arrayBuffer())
    .resolves.toBeInstanceOf(ArrayBuffer);
});

test('the SSR build sends a real PNG through the authenticated sidecar without putting it in the client build', async () => {
  const root = await mkdtemp(path.join(import.meta.dirname, '.og-'));
  const server = path.join(root, 'dist', 'server');
  const source = path.join(root, 'app', 'posts', '[slug]');
  const file = 'app/posts/[slug]/opengraph-image.tsx';
  try {
    await mkdir(source, { recursive: true });
    await writeFile(path.join(root, 'package.json'), '{"type":"module"}');
    await writeFile(path.join(source, 'page.tsx'), 'export default function Page() { return null; }');
    await copyFile(new URL('../src/og/Geist-Regular.ttf', import.meta.url), path.join(source, 'Brand.ttf'));
    await writeFile(path.join(root, file), `
      import font from './Brand.ttf?inline';
      import { ImageResponse } from 'netjes/og';
      export const size = { width: 320, height: 180 };
      export const alt = 'A post card';
      const bytes = Uint8Array.from(atob(font.slice(font.indexOf(',') + 1)), char => char.charCodeAt(0));
      export default ({ params, props }) => new ImageResponse(
        <div style={{ display: 'flex', fontFamily: 'Brand' }}>{params.slug} {props.title}</div>,
        { ...size, fonts: [{ name: 'Brand', data: bytes.buffer }] });
    `);
    const options = { root, configFile: false as const, logLevel: 'silent' as const };
    const dev = await createServer({
      ...options,
      plugins: netjes({ tailwind: false, query: false }),
      server: { middlewareMode: true, ws: false },
    });
    try {
      const entry = await dev.ssrLoadModule('netjes/server-entry') as typeof import('../src/server-entry.tsx');
      const preview = await entry.renderMetadataImage?.('image', { file, params: { slug: 'welcome' }, props: { title: 'Preview' } });
      expect(preview).toMatchObject({ status: 200, type: 'image/png' });
    } finally {
      await dev.close();
    }

    await build({ ...options, plugins: netjes({ tailwind: false, query: false }) });
    await build({ ...options, plugins: netjes({ tailwind: false, query: false }), build: { ssr: true } });
    const inventory: unknown = JSON.parse(await readFile(path.join(server, 'metadata-images.json'), 'utf8'));
    expect(inventory).toMatchObject({ files: ['posts/[slug]/opengraph-image.tsx'] });
    const client = path.join(root, 'dist', 'client');
    expect((await readdir(client, { recursive: true })).every(name => !/opengraph-image|netjes-og|wasm/.test(name))).toBe(true);
    expect((await readFile(path.join(server, 'netjes-og', 'resvg.wasm'))).subarray(0, 4).toString('hex')).toBe('0061736d');

    const sidecar = spawn(process.execPath, [path.join(server, 'netjes-sidecar.mjs')], {
      cwd: root,
      stdio: ['pipe', 'pipe', 'pipe'],
      env: {
        ...process.env,
        NETJES_MODE: 'production',
        NETJES_ROOT: root,
        NETJES_TOKEN: 'test-token',
        NETJES_SERVER_ENTRY: path.join(server, 'server-entry.js'),
      },
    });
    let errors = '';
    sidecar.stderr.on('data', chunk => { errors += String(chunk); });
    const exited = once(sidecar, 'exit');
    try {
      const lines = createInterface({ input: sidecar.stdout });
      const port = await Promise.race([
        (async () => {
          for await (const line of lines) {
            const match = /^NETJES_READY .*"port":(\d+)/.exec(line);
            if (match) return Number(match[1]);
          }
          throw new Error(`Sidecar did not start: ${errors}`);
        })(),
        exited.then(() => { throw new Error(`Sidecar stopped: ${errors}`); }),
      ]);
      const send = (route: string, input: unknown, token = 'test-token') => fetch(`http://127.0.0.1:${port}/${route}`, {
        method: 'POST',
        headers: { 'content-type': 'application/json', 'x-netjes-token': token },
        body: JSON.stringify(input),
      });
      const first = await send('image', { file, params: { slug: 'welcome' }, props: { title: 'One title' } });
      expect(first.status, errors).toBe(200);
      const png = Buffer.from(await first.arrayBuffer());
      expect([png.readUInt32BE(16), png.readUInt32BE(20)]).toEqual([320, 180]);
      const second = await send('image', { file, params: { slug: 'welcome' }, props: { title: 'A different title' } });
      expect(Buffer.from(await second.arrayBuffer())).not.toEqual(png);
      const info = await send('image-info', { file });
      await expect(info.json()).resolves.toMatchObject({ width: 320, height: 180, alt: 'A post card', contentType: 'image/png' });
      expect((await send('image-info', { file: file.replace('app/', 'app/../app/') })).status).toBe(404);
      expect((await send('image-info', { file }, 'wrong-token')).status).toBe(403);
    } finally {
      sidecar.stdin.end();
      await exited;
    }
  } finally {
    await rm(root, { force: true, recursive: true });
  }
}, 30_000);

test('the sidecar exits for supervision when an image never settles after the caller disconnects', async () => {
  const root = await mkdtemp(path.join(import.meta.dirname, '.og-'));
  try {
    const entry = path.join(root, 'server-entry.mjs');
    await writeFile(entry, `
      export async function renderMetadataImage() {
        process.stdout.write('image started\\n');
        return new Promise(() => {});
      }
    `);
    const sidecar = spawn(process.execPath, [path.join(import.meta.dirname, '../sidecar/server.mjs')], {
      cwd: root,
      stdio: ['pipe', 'pipe', 'pipe'],
      env: {
        ...process.env,
        NETJES_MODE: 'production',
        NETJES_ROOT: root,
        NETJES_TOKEN: 'test-token',
        NETJES_SERVER_ENTRY: entry,
        NETJES_RENDER_TIMEOUT_MS: '500',
      },
    });
    const exited = once(sidecar, 'exit');
    const caller = new AbortController();
    try {
      const output = createInterface({ input: sidecar.stdout })[Symbol.asyncIterator]();
      const ready = await output.next();
      const port = /^NETJES_READY .*"port":(\d+)/.exec(ready.value ?? '')?.[1];
      expect(port).toBeDefined();
      const request = fetch(`http://127.0.0.1:${port}/image`, {
        method: 'POST',
        headers: { 'content-type': 'application/json', 'x-netjes-token': 'test-token' },
        body: JSON.stringify({ file: 'app/opengraph-image.tsx', params: {}, props: {} }),
        signal: caller.signal,
      }).catch(() => undefined);
      expect((await output.next()).value).toBe('image started');
      caller.abort();
      await request;
      await expect.poll(() => sidecar.exitCode, { timeout: 2_000 }).toBe(1);
    } finally {
      caller.abort();
      sidecar.stdin.end();
      await exited;
    }
  } finally {
    await rm(root, { force: true, recursive: true });
  }
});
