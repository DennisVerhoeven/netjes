// @vitest-environment node
import { existsSync } from 'node:fs';
import { mkdir, mkdtemp, readdir, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { PassThrough } from 'node:stream';
import { fileURLToPath } from 'node:url';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { parse } from 'yaml';
import { run } from '../cli/main.mjs';
import { terminalPrompt } from '../cli/process-io.mjs';
import { namesFor } from '../cli/scaffold.mjs';
import { recordingIo } from './cli-io.ts';

const TEMPLATE = fileURLToPath(new URL('../template', import.meta.url));

let temp = '';
beforeEach(async () => {
  temp = await mkdtemp(path.join(tmpdir(), 'netjes-cli-new-'));
});
afterEach(async () => {
  await rm(temp, { recursive: true, force: true });
});

async function fails(args: string[]) {
  const { io, out, err, calls } = recordingIo(temp);
  expect(await run(args, io)).toBe(1);
  expect(out()).toBe('');
  expect(calls).toEqual([]);
  expect(err().trimEnd().split('\n')).toHaveLength(1);
  return err().trimEnd();
}

describe('netjes new names', () => {
  it.each([
    ['my-shop', 'MyShop'],
    ['1Shop', 'App1Shop'],
    ['My Shop', 'MyShop'],
    ['Shop_Front', 'ShopFront'],
    ['Café', 'Cafe'],
  ])('rejects --name %s, which is not a .NET project name, and suggests %s', async (name, suggestion) => {
    const message = await fails(['new', 'app', '--name', name, '--skip-install']);

    expect(message).toBe(
      `netjes new: --name '${name}' is not a valid .NET project name; use letters and digits, starting with a letter, e.g. --name ${suggestion}`,
    );
    expect(existsSync(path.join(temp, 'app'))).toBe(false);
  });

  it.each([['System'], ['HomePage']])('accepts %s, which builds', async (name) => {
    const { io } = recordingIo(temp);

    expect(await run(['new', 'app', '--name', name, '--skip-install'], io)).toBe(0);
  });

  it('uses --name as given', async () => {
    const { io } = recordingIo(temp);

    expect(await run(['new', 'app', '--name', 'myShop2', '--skip-install'], io)).toBe(0);

    expect(existsSync(path.join(temp, 'app', 'myShop2.csproj'))).toBe(true);
  });

  it('makes the names from a folder name with accents without them', async () => {
    const { io, out } = recordingIo(temp);

    expect(await run(['new', 'Mijn Café', '--skip-install'], io)).toBe(0);

    expect(out()).toMatch(/^Created MijnCafe in /);
    expect(existsSync(path.join(temp, 'Mijn Café', 'MijnCafe.csproj'))).toBe(true);
    expect(JSON.parse(await readFile(path.join(temp, 'Mijn Café', 'package.json'), 'utf8')).name).toBe('mijn-cafe');
    expect(await readFile(path.join(temp, 'Mijn Café', 'README.md'), 'utf8')).toMatch(/^# Mijn Cafe\n/);
  });

  it('needs --name when the folder name has nothing to make a name from', async () => {
    expect(await fails(['new', 'ウェブ', '--skip-install'])).toBe(
      "netjes new: cannot make a project name from the folder name 'ウェブ'; pass --name <Name>",
    );
    expect(existsSync(path.join(temp, 'ウェブ'))).toBe(false);

    const { io } = recordingIo(temp);
    expect(await run(['new', 'ウェブ', '--name', 'Web', '--skip-install'], io)).toBe(0);
  });

  it.each([['react'], ['vite'], ['zod'], ['netjes']])('rejects %s, a package the app depends on, as its npm name', async (name) => {
    const message = await fails(['new', name, '--skip-install']);

    expect(message).toContain(`'${name}'`);
    expect(message).toContain('choose another');
    expect(existsSync(path.join(temp, name))).toBe(false);
  });

  it.each([
    ['class', 'Class'],
    ['event', 'Event'],
    ['namespace', 'Namespace'],
  ])('rejects --name %s, a C# keyword, and suggests %s', async (name, suggestion) => {
    expect(await fails(['new', 'app', '--name', name, '--skip-install'])).toBe(
      `netjes new: --name '${name}' is a C# keyword; choose another name, e.g. --name ${suggestion}`,
    );
  });

  // A root namespace of the same name hides the type from the app's code, and the build fails (CS0101, CS0118, CS0234).
  it.each([
    ['SiteProps'],
    ['Program'],
    ['Page'],
    ['ServerAction'],
    ['WebApplication'],
    ['ValueTask'],
    ['TimeProvider'],
    ['FromFormAttribute'],
    // The test project's namespace starts with the app's name, so the same goes for what the tests use.
    ['IWebHostBuilder'],
    ['NetjesOptions'],
    ['ISsrRenderer'],
    ['Task'],
    ['CancellationToken'],
    ['NetjesHeaders'],
    ['JsonNode'],
    ['TestContext'],
    ['Assert'],
    ['FormUrlEncodedContent'],
    ['HttpStatusCode'],
  ])('rejects %s, a type name the app uses', async (name) => {
    const message = await fails(['new', 'app', '--name', name, '--skip-install']);

    expect(message).toBe(`netjes new: '${name}' is the name of a type the app's code or its test project uses; choose another name with --name`);
  });

  it('rejects a folder whose name is a type name the app uses', async () => {
    expect(await fails(['new', 'page', '--skip-install'])).toBe(
      "netjes new: 'Page' is the name of a type the app's code or its test project uses; choose another name with --name",
    );
    expect(existsSync(path.join(temp, 'page'))).toBe(false);
  });

  it("rejects every type name the template's C# uses by its simple name, apart from the ones that build", async () => {
    // Each of these, as the root namespace, was built with the template: it hides nothing the app's code looks up.
    const builds = new Set([
      'Microsoft',
      'HomePage',
      'MapHomePage',
      'HomeProps',
      'GreetInput',
      'Greeting',
      'FromForm',
      'AppFactory',
      'ConfigureWebHost',
      'WebApplicationFactory',
      'FixedHtml',
      'RenderAsync',
      'System',
      'HomePageTests',
      'IClassFixture',
      'Fact',
      'Greet',
    ]);
    const parameters = new Set(['Message', 'RenderedAt', 'Name', 'Text', 'SiteName']);
    const used = new Set<string>();
    for (const file of await readdir(TEMPLATE, { recursive: true })) {
      if (!file.endsWith('.cs')) continue;
      const code = (await readFile(path.join(TEMPLATE, file), 'utf8')).replace(/\/\/.*$/gm, '').replace(/"(?:[^"\\]|\\.)*"/g, '""');
      for (const [name] of code.matchAll(/(?<![\w.])[A-Z]\w*/g)) used.add(name);
    }

    const unchecked = [];
    for (const name of used) {
      if (builds.has(name) || parameters.has(name)) continue;
      if (!('problem' in (await namesFor(path.join(temp, 'app'), name)))) unchecked.push(name);
    }

    expect(used).toContain('Page');
    expect(unchecked, 'build the template with each of these as --name, then refuse it or list it as one that builds').toEqual([]);
  });
});

describe('netjes new folders', () => {
  it('refuses a file', async () => {
    await writeFile(path.join(temp, 'taken'), 'x');

    expect(await fails(['new', 'taken', '--skip-install'])).toBe(`netjes new: ${path.join(temp, 'taken')} is a file, not a folder`);
  });

  it('refuses a folder that is not empty, and leaves it alone', async () => {
    await mkdir(path.join(temp, 'taken'));
    await writeFile(path.join(temp, 'taken', 'notes.txt'), 'x');

    expect(await fails(['new', 'taken', '--skip-install'])).toBe(
      `netjes new: ${path.join(temp, 'taken')} already exists and is not empty; choose a new folder`,
    );
    expect(await readdir(path.join(temp, 'taken'))).toEqual(['notes.txt']);
  });

  it('uses an empty folder', async () => {
    await mkdir(path.join(temp, 'empty'));
    const { io } = recordingIo(temp);

    expect(await run(['new', 'empty', '--skip-install'], io)).toBe(0);
  });
});

describe('netjes new output', () => {
  it('says what it created, where everything lives, and what to run next', async () => {
    const { io, out, err } = recordingIo(temp);

    expect(await run(['new', 'my-shop'], io)).toBe(0);

    const text = out();
    expect(err()).toBe('');
    expect(text).toMatch(/^Created MyShop in my-shop/);
    // Each path it points out exists.
    const listed = [...text.matchAll(/^ {2}(\S+)\s{2,}/gm)].map((match) => match[1] as string);
    expect(listed).toEqual(expect.arrayContaining(['app/', 'Features/', 'components/', 'generated/netjes.ts', 'Program.cs', 'tests/MyShop.Tests/', 'e2e/']));
    for (const entry of listed) expect(existsSync(path.join(temp, 'my-shop', entry)), entry).toBe(true);
    expect(text).toMatch(/Next:\n {2}cd my-shop\n {2}npm run dev .*http:\/\/localhost:5080/);
    expect(text).not.toContain('npm install');
  });

  it('gives the app a launch profile, so dotnet run and an IDE start it in Development where npm run dev does', async () => {
    const { io, out } = recordingIo(temp);

    expect(await run(['new', 'my-shop', '--skip-install'], io)).toBe(0);

    const settings = JSON.parse(await readFile(path.join(temp, 'my-shop', 'Properties', 'launchSettings.json'), 'utf8'));
    const profiles = Object.values(settings.profiles) as { commandName: string; applicationUrl: string; environmentVariables: Record<string, string> }[];
    // dotnet run takes the first one.
    expect(profiles[0]?.commandName).toBe('Project');
    expect(profiles[0]?.environmentVariables.ASPNETCORE_ENVIRONMENT).toBe('Development');
    expect(out()).toContain(`npm run dev    then open ${profiles[0]?.applicationUrl}\n`);
  });

  it('lists npm install among the next steps after --skip-install', async () => {
    const { io, out } = recordingIo(temp);

    await run(['new', 'my-shop', '--skip-install'], io);

    expect(out()).toMatch(/Next:\n {2}cd my-shop\n {2}npm install\n {2}npm run dev/);
  });

  it.skipIf(process.platform === 'win32')('quotes a folder a shell would split', async () => {
    const { io, out } = recordingIo(temp);

    expect(await run(['new', 'my shop!', '--skip-install'], io)).toBe(0);

    expect(out()).toContain("  cd 'my shop!'\n");
  });

  it('says where the app is when npm install fails, and passes its exit code on', async () => {
    const { io, out, err } = recordingIo(temp, () => 7);

    expect(await run(['new', 'my-shop'], io)).toBe(7);

    expect(out()).toMatch(/^Created MyShop/);
    expect(out()).not.toContain('npm run dev');
    expect(err()).toBe(
      `netjes new: npm install failed (exit code 7). The app is in ${path.join(temp, 'my-shop')}: fix what npm reported, then run \`npm install\` there.\n`,
    );
  });
});

describe('netjes new with pnpm', () => {
  it('installs with pnpm when launched by pnpm dlx and writes an app-folder Dockerfile', async () => {
    const { io, calls, out, err } = recordingIo(temp);
    io.env.npm_config_user_agent = 'pnpm/10.28.2 npm/? node/v22.22.2 linux x64';

    expect(await run(['new', 'my-shop'], io)).toBe(0);

    expect(calls.map(({ command, args, cwd }) => ({ command, args, cwd }))).toEqual([
      { command: 'pnpm', args: ['install'], cwd: path.join(temp, 'my-shop') },
    ]);
    expect(err()).toBe('');
    expect(out()).toContain('pnpm dev    then open http://localhost:5080');
    expect(out()).toContain('pnpm run build');
    expect(out()).toContain('docker build .');
    expect(out()).toContain('Compose files were omitted. Pass --compose to include them');
    const app = path.join(temp, 'my-shop');
    const dockerfile = await readFile(path.join(app, 'Dockerfile'), 'utf8');
    expect(dockerfile).toContain('COPY package.json pnpm-lock.yaml ./');
    expect(dockerfile).toContain('pnpm install --frozen-lockfile');
    expect(dockerfile).not.toContain('package-lock.json');
    expect(dockerfile).not.toMatch(/^FROM .* AS dev$/m);
    expect((await readdir(app)).filter((file) => file.startsWith('docker-compose') || file.startsWith('Dockerfile'))).toEqual(['Dockerfile']);
    const readme = await readFile(path.join(app, 'README.md'), 'utf8');
    expect(readme).toContain('pnpm dev');
    expect(readme).toContain('`docker build .`');
    expect(readme).toContain('Compose files are omitted');
  });

  it('includes Compose and a pnpm development stage when requested for a standalone app', async () => {
    const { io, calls, out, err } = recordingIo(temp);
    const code = await run(['new', 'my-shop', '--package-manager', 'pnpm', '--compose'], io);

    expect(code, err()).toBe(0);
    const app = path.join(temp, 'my-shop');
    expect(calls.map(({ command, args, cwd }) => ({ command, args, cwd }))).toEqual([
      { command: 'pnpm', args: ['install'], cwd: app },
    ]);
    expect(out()).toContain('`docker compose up` runs the dev stack. You can also develop on the host with `pnpm dev`.');
    expect(out()).not.toContain('Compose files were omitted');
    expect((await readdir(app)).filter((file) => file.startsWith('docker-compose') || file.startsWith('Dockerfile')).sort())
      .toEqual(['Dockerfile', 'docker-compose.override.yml', 'docker-compose.prod.yml', 'docker-compose.yml']);

    const dockerfile = await readFile(path.join(app, 'Dockerfile'), 'utf8');
    const devStage = dockerfile.match(/^FROM .* AS dev\n([\s\S]*?)(?=^FROM )/m)?.[1] ?? '';
    expect(dockerfile).toContain('RUN pnpm install --frozen-lockfile');
    expect(dockerfile).not.toMatch(/package-lock\.json|npm ci\b/);
    expect(devStage).toContain('COPY --from=deps /src ./');
    expect(devStage).toContain('COPY --from=deps /usr/local/lib/node_modules/pnpm');
    expect(devStage).toContain('ASPNETCORE_URLS=http://+:8080');
    expect(devStage).toContain('NETJES_VITE_HOST=0.0.0.0');
    const cmd = [...devStage.matchAll(/^CMD[ \t]+(.+)$/gim)].at(-1)?.[1];
    const imageCommand: unknown = JSON.parse(cmd ?? 'null');
    expect(imageCommand).toEqual(['pnpm', 'dev']);

    const override = await readFile(path.join(app, 'docker-compose.override.yml'), 'utf8');
    expect(override).toContain('target: dev');
    expect(override).toContain('Netjes__ViteDevPort: "${VITE_PORT:-5173}"');
    expect(override).toContain('127.0.0.1:${VITE_PORT:-5173}:${VITE_PORT:-5173}');
    for (const mount of ['.:/src', '/src/node_modules', '/src/bin', '/src/obj']) {
      expect(override.split('\n')).toContain(`      - ${mount}`);
    }
    const base = await readFile(path.join(app, 'docker-compose.yml'), 'utf8');
    expect(base).toContain('target: production');
    expect(await readFile(path.join(app, 'docker-compose.prod.yml'), 'utf8'))
      .toContain('dataprotection:/home/app/.aspnet/DataProtection-Keys');

    const baseService: { command?: unknown } = parse(base).services.app;
    const devService: { command?: unknown; volumes: string[] } = parse(override).services.app;
    const sourceMountTarget = devService.volumes.find((mount) => mount.startsWith('.:/'))?.split(':')[1];
    const workdir = [...devStage.matchAll(/^WORKDIR[ \t]+(.+)$/gim)].at(-1)?.[1]?.trim();
    expect(sourceMountTarget, 'Compose source mount target').toBeDefined();
    expect(workdir, 'dev WORKDIR must match the Compose source mount target').toBe(sourceMountTarget);

    const command = { ...baseService, ...devService }.command ?? imageCommand;
    expect(typeof command === 'string' ? command.trim().split(/\s+/) : command, 'effective Compose dev command')
      .toEqual(['pnpm', 'dev']);

    const readme = await readFile(path.join(app, 'README.md'), 'utf8');
    expect(readme).toContain('Develop on the host with `pnpm dev`.');
    expect(readme).toContain('`docker compose up`');
    expect(readme).toContain('`docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d`');
    expect(readme).not.toContain('Compose files are omitted');
  });

  it('installs in a workspace and writes a Dockerfile for the workspace root context', async () => {
    await writeFile(path.join(temp, 'pnpm-workspace.yaml'), `packages: ['./{apps,packages}/*', '!apps/archived']\n`);
    const { io, calls, out, err } = recordingIo(temp);

    expect(await run(['new', 'apps/my-shop'], io)).toBe(0);

    const app = path.join(temp, 'apps', 'my-shop');
    expect(calls.map(({ command, args, cwd }) => ({ command, args, cwd }))).toEqual([
      { command: 'pnpm', args: ['install'], cwd: app },
    ]);
    expect(err()).toBe('');
    expect(out()).toContain('docker build -f apps/my-shop/Dockerfile .');
    expect(out()).toContain('Compose files were omitted');
    const dockerfile = await readFile(path.join(app, 'Dockerfile'), 'utf8');
    expect(dockerfile).toContain('COPY . .');
    expect(dockerfile).toContain('ARG APP_DIR="apps/my-shop"');
    expect(dockerfile).toContain('pnpm install --frozen-lockfile --filter "{./${APP_DIR}}..."');
    expect(dockerfile).not.toContain('__APP_DIR__');
    const ignore = await readFile(path.join(app, 'Dockerfile.dockerignore'), 'utf8');
    expect(ignore).toContain('**/node_modules');
    expect(ignore).toContain('apps/my-shop/tests');
    expect((await readdir(app)).filter((file) => file.startsWith('docker-compose') || file.startsWith('Dockerfile')).sort())
      .toEqual(['Dockerfile', 'Dockerfile.dockerignore']);
    const readme = await readFile(path.join(app, 'README.md'), 'utf8');
    expect(readme).toContain('`docker build -f apps/my-shop/Dockerfile .` from the workspace root');
    expect(readme).toContain('Compose files are omitted');
  });

  it('rejects --compose in a pnpm workspace before creating files or installing packages', async () => {
    await writeFile(path.join(temp, 'pnpm-workspace.yaml'), `packages: ['apps/*']\n`);

    expect(await fails(['new', 'apps/my-shop', '--compose']))
      .toBe('netjes new: --compose is supported only for standalone pnpm apps, not pnpm workspace apps');
    expect(existsSync(path.join(temp, 'apps'))).toBe(false);
  });

  it('carries the root Docker ignore rules into the workspace app in order', async () => {
    await writeFile(path.join(temp, 'pnpm-workspace.yaml'), `packages: ['apps/*']\n`);
    await writeFile(path.join(temp, 'root-only.txt'), 'This fixture should stay outside the build context.');
    await writeFile(path.join(temp, '.dockerignore'), '\uFEFFroot-only.txt\r\nfixtures/**\r\n!fixtures/keep.txt');
    const { io } = recordingIo(temp);

    expect(await run(['new', 'apps/my-shop', '--skip-install'], io)).toBe(0);

    const ignore = await readFile(path.join(temp, 'apps', 'my-shop', 'Dockerfile.dockerignore'), 'utf8');
    expect(ignore).toContain('**/node_modules\n');
    expect(ignore.trimEnd().split('\n').slice(-3)).toEqual(['root-only.txt', 'fixtures/**', '!fixtures/keep.txt']);
  });

  it('limits bin, obj and dist exclusions to the workspace app', async () => {
    await writeFile(path.join(temp, 'pnpm-workspace.yaml'), `packages: ['apps/*', 'packages/*']\n`);
    const { io } = recordingIo(temp);

    expect(await run(['new', 'apps/my-shop', '--skip-install'], io)).toBe(0);

    const ignore = await readFile(path.join(temp, 'apps', 'my-shop', 'Dockerfile.dockerignore'), 'utf8');
    expect(ignore.split('\n').filter((rule) => /\/(bin|obj|dist)$/.test(rule))).toEqual([
      'apps/my-shop/bin', 'apps/my-shop/obj', 'apps/my-shop/dist',
    ]);
  });

  it.each(['apps/archived', 'demos/my-shop'])('warns when the workspace packages globs omit %s', async (dir) => {
    await writeFile(path.join(temp, 'pnpm-workspace.yaml'), `packages:\n  - 'apps/**'\n  - '!apps/archived'\n`);
    const { io, calls, out, err } = recordingIo(temp);

    expect(await run(['new', dir, '--skip-install'], io)).toBe(0);

    expect(err()).toContain(`${dir} is not matched by the packages globs in pnpm-workspace.yaml`);
    expect(out()).toContain('  pnpm install\n  pnpm dev');
    expect(calls).toEqual([]);
  });

  it.each([
    ['a leading negated extglob', `packages: ['!(archive)/*']\n`],
    ['a YAML merge', `defaults: &defaults\n  packages: ['apps/*']\n<<: *defaults\n`],
  ])('counts an app matched by %s as part of the workspace', async (_description, manifest) => {
    await writeFile(path.join(temp, 'pnpm-workspace.yaml'), manifest);
    const { io, err } = recordingIo(temp);

    expect(await run(['new', 'apps/my-shop', '--skip-install'], io)).toBe(0);

    expect(err()).toBe('');
  });

  it('detects pnpm from an ancestor lockfile and keeps the app-folder Dockerfile', async () => {
    await writeFile(path.join(temp, 'pnpm-lock.yaml'), '');
    const { io, calls } = recordingIo(temp);

    expect(await run(['new', 'apps/my-shop'], io)).toBe(0);

    expect(calls[0]?.command).toBe('pnpm');
    expect(await readFile(path.join(temp, 'apps', 'my-shop', 'Dockerfile'), 'utf8')).toContain('COPY package.json pnpm-lock.yaml ./');
  });

  it('uses npm and the original template when explicitly requested inside a pnpm workspace', async () => {
    await writeFile(path.join(temp, 'pnpm-workspace.yaml'), `packages: ['apps/*']\n`);
    const { io, calls, err } = recordingIo(temp);
    io.env.npm_config_user_agent = 'pnpm/10.28.2';

    expect(await run(['new', 'apps/my-shop', '--package-manager', 'npm'], io)).toBe(0);

    expect(calls[0]?.command).toBe('npm');
    expect(err()).toBe('');
    const app = path.join(temp, 'apps', 'my-shop');
    expect(await readFile(path.join(app, 'Dockerfile'), 'utf8')).toBe(
      (await readFile(path.join(TEMPLATE, 'Dockerfile'), 'utf8')).replaceAll('__NAME__', 'MyShop'),
    );
    expect((await readdir(app)).filter((file) => file.startsWith('docker-compose') || file.startsWith('Dockerfile')).sort())
      .toEqual(['Dockerfile', 'docker-compose.override.yml', 'docker-compose.prod.yml', 'docker-compose.yml']);
  });

  it('generates the same npm scaffold with or without --compose', async () => {
    const defaultRoot = path.join(temp, 'default');
    const composeRoot = path.join(temp, 'compose');
    await mkdir(defaultRoot);
    await mkdir(composeRoot);
    const baseline = recordingIo(defaultRoot);
    const optedIn = recordingIo(composeRoot);
    const args = ['new', 'my-shop', '--package-manager', 'npm', '--packages', '--skip-install'];

    expect(await run(args, baseline.io), baseline.err()).toBe(0);
    const code = await run([...args, '--compose'], optedIn.io);
    expect(code, optedIn.err()).toBe(0);
    expect(optedIn.out()).toBe(baseline.out());
    const defaultApp = path.join(defaultRoot, 'my-shop');
    const composeApp = path.join(composeRoot, 'my-shop');
    const entries = await readdir(defaultApp, { recursive: true, withFileTypes: true });
    expect((await readdir(composeApp, { recursive: true })).sort())
      .toEqual((await readdir(defaultApp, { recursive: true })).sort());
    for (const entry of entries.filter((entry) => entry.isFile())) {
      const file = path.relative(defaultApp, path.join(entry.parentPath, entry.name));
      expect((await readFile(path.join(composeApp, file))).equals(await readFile(path.join(defaultApp, file))), file).toBe(true);
    }
  });

  it('rejects an unsupported package manager before creating files', async () => {
    expect(await fails(['new', 'my-shop', '--package-manager', 'yarn'])).toBe('netjes new: --package-manager must be npm or pnpm');
    expect(existsSync(path.join(temp, 'my-shop'))).toBe(false);
  });
});

describe('netjes new tests', () => {
  async function newShop() {
    const { io } = recordingIo(temp);
    expect(await run(['new', 'my-shop', '--skip-install'], io)).toBe(0);
    return path.join(temp, 'my-shop');
  }

  it("gives the app a C# test project that runs under dotnet test's default runner", async () => {
    const app = await newShop();

    const tests = path.join(app, 'tests', 'MyShop.Tests');
    const project = await readFile(path.join(tests, 'MyShop.Tests.csproj'), 'utf8');
    expect(project).toContain('<ProjectReference Include="../../MyShop.csproj" />');
    for (const name of ['xunit.v3.mtp-off', 'xunit.runner.visualstudio', 'Microsoft.NET.Test.Sdk', 'Microsoft.AspNetCore.Mvc.Testing']) {
      expect(project, name).toContain(`<PackageReference Include="${name}" `);
    }
    // xunit.v3 itself runs only under Microsoft.Testing.Platform, which needs a global.json, and that would shadow the
    // SDK pin of a repository the app sits in.
    expect(project).not.toContain('Include="xunit.v3"');
    expect(existsSync(path.join(app, 'global.json'))).toBe(false);
    // The package's build targets, which add this to the app, do not reach the test project.
    expect(project).toContain('<Using Include="Netjes" />');
    const factory = await readFile(path.join(tests, 'AppFactory.cs'), 'utf8');
    expect(factory).toContain('namespace MyShop.Tests;');
    expect(factory).toContain('WebApplicationFactory<Program>');
    expect(factory).toContain('UseEnvironment("Testing")');
    // A test run must not rewrite generated/netjes.ts, or `netjes generate --check` after it would pass on stale types.
    expect(factory).toContain('TypesFile = null');
    const pageTests = await readFile(path.join(tests, 'HomePageTests.cs'), 'utf8');
    expect(pageTests).toContain('Hello from C#');
    expect(pageTests).toContain('Tell us your name.');
  });

  it("type-checks Node-side TypeScript with Node's types, and everything else without them", async () => {
    const app = await newShop();
    const json = async (file: string) => JSON.parse(await readFile(path.join(app, file), 'utf8'));

    expect(await json('tsconfig.json')).toEqual({ files: [], references: [{ path: './tsconfig.app.json' }, { path: './tsconfig.node.json' }] });
    const browser = await json('tsconfig.app.json');
    expect(browser.compilerOptions.types).toEqual(['vite/client']);
    expect(browser.include).toEqual(['**/*.ts', '**/*.tsx']);
    expect(browser.exclude).toEqual(expect.arrayContaining(['node_modules', 'dist', 'e2e', 'scripts', 'vite.config.ts', 'playwright.config.ts']));
    // A .ts file next to the C# tests is checked like any other, and bin/ and obj/ are left out wherever they are.
    expect(browser.exclude).not.toContain('tests');
    expect(browser.exclude).toEqual(expect.arrayContaining(['**/bin', '**/obj']));
    const node = await json('tsconfig.node.json');
    expect(node.extends).toBe('./tsconfig.app.json');
    expect(node.compilerOptions).toEqual({ types: ['node'] });
    expect(node.include).toEqual(['vite.config.ts', 'playwright.config.ts', 'e2e', 'scripts']);
    expect(node.exclude).toEqual(['node_modules']);
    const manifest = await json('package.json');
    expect(manifest.scripts.typecheck).toBe('tsc -p tsconfig.app.json --noEmit && tsc -p tsconfig.node.json --noEmit');
    expect(manifest.devDependencies['@types/node']).toBe('^22.20.5');
  });

  it('gives the app a Playwright suite against a development and a production server', async () => {
    const app = await newShop();

    const config = await readFile(path.join(app, 'playwright.config.ts'), 'utf8');
    expect(config).toContain("testDir: './e2e'");
    expect(config).toContain("name: 'development'");
    expect(config).toContain("name: 'production'");
    expect(config).toContain("ASPNETCORE_ENVIRONMENT: 'Development'");
    expect(config).toContain("ASPNETCORE_ENVIRONMENT: 'Production'");
    expect(config).toContain('/healthz');
    // So that several runs can share a machine.
    for (const port of ['E2E_DEV_PORT', 'E2E_PROD_PORT', 'E2E_VITE_PORT']) expect(config, port).toContain(port);
    const spec = await readFile(path.join(app, 'e2e', 'home.spec.ts'), 'utf8');
    expect(spec).toContain('javaScriptEnabled: false');
    const manifest = JSON.parse(await readFile(path.join(app, 'package.json'), 'utf8'));
    expect(manifest.scripts['test:e2e']).toBe('dotnet build && playwright test');
    expect(manifest.devDependencies['@playwright/test']).toBe('^1.64.1');
  });

  it("lists the C# and end-to-end tests in the new app's AGENTS.md, with no section markers left", async () => {
    const app = await newShop();

    const agents = await readFile(path.join(app, 'AGENTS.md'), 'utf8');
    expect(agents).toContain('| `tests/MyShop.Tests/` |');
    expect(agents).toContain('| `e2e/` |');
    expect(agents).toContain('npm test && npm run typecheck && dotnet build && dotnet test tests/MyShop.Tests && npx netjes generate --check');
    expect(agents).toContain('npm run test:e2e');
    expect(agents).toContain('npx playwright install chromium');
    // A plain `dotnet test` at the root builds the app's project, finds no tests and exits 0.
    expect(agents).toContain("a plain dotnet test here finds only the app's project and runs none");
    expect(agents).not.toContain('<!--');
    // The line for an app without the test project stays out.
    expect(agents).not.toContain('npm run typecheck && dotnet build && npx netjes generate --check');
  });

  it("keeps the app's C# tests out of its build and its image", async () => {
    const app = await newShop();

    expect(await readFile(path.join(app, 'MyShop.csproj'), 'utf8')).toContain(
      '<DefaultItemExcludes>$(DefaultItemExcludes);tests/**;e2e/**</DefaultItemExcludes>',
    );
    expect((await readFile(path.join(app, '.dockerignore'), 'utf8')).split('\n')).toEqual(expect.arrayContaining(['tests', 'e2e']));
  });

  it("keeps what the app's suites leave behind out of its image's build context", async () => {
    const app = await newShop();

    expect((await readFile(path.join(app, '.dockerignore'), 'utf8')).split('\n')).toEqual(
      expect.arrayContaining(['**/test-results', '**/playwright-report']),
    );
  });

});

describe('netjes new without a folder', () => {
  /** netjes new with the terminal prompt on these streams, and `keys` typed once it asks. */
  async function typed(keys: string) {
    const input = new PassThrough();
    const output = new PassThrough();
    let shown = '';
    output.on('data', (chunk) => {
      if (!shown) setImmediate(() => input.write(keys));
      shown += chunk;
    });
    const recorded = recordingIo(temp);
    recorded.io.prompt = terminalPrompt(input, output);
    const code = await run(['new', '--skip-install'], recorded.io);
    return { code, shown, err: recorded.err() };
  }

  it('asks for one in a terminal', async () => {
    const recorded = recordingIo(temp);
    const questions: string[] = [];
    recorded.io.prompt = async (question) => {
      questions.push(question);
      return 'from-prompt';
    };

    expect(await run(['new', '--skip-install'], recorded.io)).toBe(0);

    expect(questions).toEqual(['Folder for the new app: ']);
    expect(existsSync(path.join(temp, 'from-prompt', 'FromPrompt.csproj'))).toBe(true);
  });

  it('takes the folder typed at the terminal prompt', async () => {
    const { code } = await typed('typed-app\r');

    expect(code).toBe(0);
    expect(existsSync(path.join(temp, 'typed-app', 'TypedApp.csproj'))).toBe(true);
  });

  it('ends the prompt line, then fails, when input ends (Ctrl+D)', async () => {
    const { code, shown, err } = await typed('\x04');

    expect(code).toBe(1);
    expect(shown).toMatch(/^.*Folder for the new app: .*\n$/s);
    expect(err).toBe('netjes new: which folder? e.g. `netjes new my-app`\n');
  });

  it('ends the prompt line and stops with exit code 130 on Ctrl+C', async () => {
    const { code, shown, err } = await typed('\x03');

    expect(code).toBe(130);
    expect(shown).toMatch(/\n$/);
    expect(err).toBe('');
    expect(await readdir(temp)).toEqual([]);
  });

  it('fails when the answer is empty', async () => {
    const recorded = recordingIo(temp);
    recorded.io.prompt = async () => '  ';

    expect(await run(['new', '--skip-install'], recorded.io)).toBe(1);

    expect(recorded.err()).toContain('netjes new: which folder?');
  });

  it('fails without a terminal to ask in', async () => {
    expect(await fails(['new', '--skip-install'])).toBe('netjes new: which folder? e.g. `netjes new my-app`');
  });
});
