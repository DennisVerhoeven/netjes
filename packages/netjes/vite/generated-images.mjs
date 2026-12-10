// @ts-check
import { createHash } from 'node:crypto';
import { existsSync, readdirSync } from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';
import { normalizePath } from 'vite';
import { CONVENTION_EXTENSIONS } from './packages.mjs';

export const imageModule = 'virtual:netjes/metadata-images';
export const imageSource = /^(?:opengraph-image|twitter-image)\.(?:tsx|jsx)$/;

/** @param {string[]} parts */
export const urlParts = parts => parts.filter(part => !(part.length > 2 && part.startsWith('(') && part.endsWith(')')));

/** @param {string} root @param {string} appDir */
export function generatedImageFiles(root, appDir) {
  const app = path.join(root, appDir);
  if (!existsSync(app)) return { files: [], routes: [] };
  const pages = new Set();
  const pageFolders = new Set();
  /** @type {Map<string, string[]>} */
  const candidates = new Map();
  for (const entry of readdirSync(app, { recursive: true, withFileTypes: true })) {
    if (!entry.isFile() && !entry.isSymbolicLink()) continue;
    const relativeFolder = path.relative(app, entry.parentPath);
    const folder = relativeFolder ? normalizePath(relativeFolder) : '';
    if (folder.split('/').some(part => /^[_@.]|[:\\]/.test(part) || part === 'node_modules')) continue;
    if (CONVENTION_EXTENSIONS.some(extension => entry.name === 'page' + extension)) {
      pages.add(folder);
      let parent = folder;
      for (;;) {
        pageFolders.add(parent);
        if (!parent) break;
        parent = path.posix.dirname(parent);
        if (parent === '.') parent = '';
      }
    }
    if (imageSource.test(entry.name) && !folder.split('/').some(part => /^\[\[?\.\.\./.test(part))) {
      const list = candidates.get(folder) ?? [];
      list.push(entry.name);
      candidates.set(folder, list);
    }
  }
  /** @type {string[]} */
  const result = [];
  for (const [folder, files] of candidates) {
    if (!pageFolders.has(folder)) continue;
    for (const file of files) {
      const stem = file.slice(0, -4);
      const relative = folder ? `${folder}/${file}` : file;
      if (files.some(other => other !== file && other.startsWith(stem + '.'))) {
        throw new Error(`netjes: keep only one generator for ${appDir}/${folder ? folder + '/' : ''}${stem}.`);
      }
      if (['png', 'jpg', 'jpeg', 'gif'].some(ext => existsSync(path.join(app, folder, `${stem}.${ext}`)))) {
        throw new Error(`netjes: ${appDir}/${relative} conflicts with a static social image. Keep the generator or the static image.`);
      }
      result.push(relative);
    }
  }
  const files = result.sort();
  const routes = files.flatMap(file => {
    const folders = file.split('/').slice(0, -1);
    const folder = folders.join('/');
    const parts = urlParts(folders);
    const hash = '-' + createHash('sha256').update(folder).digest('hex').slice(0, 12);
    return [...pages].filter(page => !folder || page === folder || page.startsWith(folder + '/'))
      .map(page => ({
        source: file.slice(0, -4) + '.png',
        pattern: urlParts(page ? page.split('/') : []),
        name: path.posix.basename(file).slice(0, -4)
          + (page !== folder || folders.length !== parts.length || parts.some(part => part.startsWith('[')) ? hash : '') + '.png',
      }));
  });
  return { files, routes };
}

/** @param {string} root @param {string[]} files @param {string} appDir */
export function requireImagePeers(root, files, appDir) {
  if (!files.length) return undefined;
  const require = createRequire(path.join(root, 'package.json'));
  try {
    require.resolve('satori');
    require.resolve('@resvg/resvg-wasm');
    return require.resolve('@resvg/resvg-wasm/index_bg.wasm');
  } catch {
    throw new Error(`netjes: ${appDir}/${files[0]} needs the optional social image peers. Install satori and @resvg/resvg-wasm in this app (npm install satori @resvg/resvg-wasm).`);
  }
}
