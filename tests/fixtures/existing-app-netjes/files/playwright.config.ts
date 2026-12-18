import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: './e2e',
  use: { baseURL: process.env.DEPOT_URL },
  workers: 1,
  projects: [
    { name: 'scripts' },
    { name: 'no-scripts', use: { javaScriptEnabled: false } },
  ],
});
