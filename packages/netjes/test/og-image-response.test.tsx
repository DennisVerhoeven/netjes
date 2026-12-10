// @vitest-environment node
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { copyFile, mkdir, mkdtemp, readFile, readdir, rm, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { createInterface } from 'node:readline';
import { build, createServer } from 'vite';
import netjes from '../vite/plugin.mjs';
import { expect, test } from 'vitest';
import { ImageResponse } from '../src/og/index.ts';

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
      export default ({ params, props }) => new ImageResponse(
        <div style={{ display: 'flex', fontFamily: 'Brand' }}>{params.slug} {props.title}</div>,
        { ...size, fonts: [{ name: 'Brand', data: Buffer.from(font.slice(font.indexOf(',') + 1), 'base64') }] });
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
