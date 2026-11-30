#!/usr/bin/env node
// @ts-check
// Renders the PNGs in this folder, and the Blog example's apple-icon.png, from their SVG sources, with the Chromium that Playwright installs for the examples'
// end-to-end tests (`npx playwright install chromium`), and copies the mark into the app template as its icon. The
// PNGs are committed, so packing needs no browser; run this from the repository root after changing an SVG, and commit
// what it writes:
//
//   node assets/render.mjs
import { chromium } from '@playwright/test';
import { copyFile, readFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';

/** Each PNG, its SVG source and its size in pixels; an opaque one has white where the SVG draws nothing. */
const RENDERS = [
  { svg: 'netjes.svg', png: 'icon.png', width: 128, height: 128 }, // the NuGet packages' icon
  { svg: 'social-preview.svg', png: 'social-preview.png', width: 1280, height: 640 }, // GitHub's social preview
  // The Blog's home screen icon, from its icon: iOS rounds the corners itself and shows transparency as black.
  { svg: '../examples/Blog/app/icon.svg', png: '../examples/Blog/app/apple-icon.png', width: 180, height: 180, opaque: true },
];

/** @param {string} file a path relative to this folder */
const here = (file) => fileURLToPath(new URL(file, import.meta.url));

// A new app's icon is the mark as it is, until the app replaces app/icon.svg with its own.
await copyFile(here('netjes.svg'), here('../packages/netjes/template/app/icon.svg'));
console.log('packages/netjes/template/app/icon.svg  from netjes.svg');

const browser = await chromium.launch();
try {
  const page = await browser.newPage({ deviceScaleFactor: 1 });
  for (const { svg, png, width, height, opaque = false } of RENDERS) {
    const source = (await readFile(here(svg))).toString('base64');
    await page.setViewportSize({ width, height });
    await page.setContent(
      `<body style="margin:0"><img src="data:image/svg+xml;base64,${source}" width="${width}" height="${height}" style="display:block"></body>`,
    );
    await page.locator('img').evaluate((img) => /** @type {HTMLImageElement} */ (img).decode());
    // Transparent where the SVG draws nothing (the mark's rounded corners), unless the PNG is opaque.
    await page.screenshot({ path: here(png), omitBackground: !opaque });
    console.log(`${png}  ${width}x${height}  from ${svg}`);
  }
} finally {
  await browser.close();
}
