// @ts-check
import { existsSync, statSync } from 'node:fs';
import { mkdir, readFile, readdir, stat, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const PACKAGE_ROOT = fileURLToPath(new URL('..', import.meta.url));
const TEMPLATE = path.join(PACKAGE_ROOT, 'template');
/** Skills for coding agents, copied to `.claude/skills/` in an app as they are. */
const SKILLS = path.join(PACKAGE_ROOT, 'skills');
/**
 * Template files stored under another name: ones npm would drop or rename when publishing, and the app's guides for
 * coding agents, which agents working on Netjes would otherwise apply to the template.
 */
const RENAMED = new Map([
  ['_gitignore', '.gitignore'],
  ['_gitattributes', '.gitattributes'],
  ['_AGENTS.md', 'AGENTS.md'],
  ['_CLAUDE.md', 'CLAUDE.md'],
]);

/**
 * The ASCII words in a name, accents dropped (Café gives Cafe).
 * @param {string} value
 */
function words(value) {
  return value
    .normalize('NFD')
    .replace(/\p{M}/gu, '')
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .split(/[^A-Za-z0-9]+/)
    .filter(Boolean);
}

/**
 * Names for a project, from its directory or `--name`: a C# identifier, an npm package name, a title.
 * @param {string} name
 */
export function projectNames(name) {
  const parts = words(name);
  const pascal = parts.map((w) => w[0]?.toUpperCase() + w.slice(1)).join('') || 'App';
  return {
    dotnet: /^[0-9]/.test(pascal) ? `App${pascal}` : pascal,
    npm: parts.map((w) => w.toLowerCase()).join('-') || 'app',
    title: parts.map((w) => w[0]?.toUpperCase() + w.slice(1)).join(' ') || 'App',
  };
}

/** A name `--name` accepts as it is: what the template can use as a file name, a namespace and an assembly name. */
const DOTNET_NAME = /^[A-Za-z][A-Za-z0-9]*$/;

/** The C# reserved keywords, which cannot name a namespace (CS1001). */
const CSHARP_KEYWORDS = new Set(
  ('abstract as base bool break byte case catch char checked class const continue decimal default delegate do double ' +
    'else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal ' +
    'is lock long namespace new null object operator out override params private protected public readonly ref return ' +
    'sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked ' +
    'unsafe ushort using virtual void volatile while').split(' '),
);

// Types the template's C# uses by their simple names, in the app and in its test project, whose namespace starts with
// the app's name. A root namespace of the same name hides the type from that code, and the build fails (CS0118, CS0234);
// Program is the class the top-level statements in Program.cs make (CS0101).
const TEMPLATE_TYPES = new Set([
  'Program',
  'SiteProps',
  'Page',
  'ServerAction',
  'WebApplication',
  'ValueTask',
  'DateTimeOffset',
  'TimeProvider',
  'IEndpointRouteBuilder',
  'FromFormAttribute',
  'IWebHostBuilder',
  'NetjesOptions',
  'ISsrRenderer',
  'Task',
  'CancellationToken',
  'NetjesHeaders',
  'JsonNode',
  'TestContext',
  'Assert',
  'FormUrlEncodedContent',
  'HttpStatusCode',
]);

/**
 * The names for a new app in `target`, or a message saying why there are none: `--name` as given when it is a .NET
 * project name, else derived from the folder name; neither may clash with the template's own type names or with a
 * package the app depends on (npm refuses to install a package into one of the same name).
 * @param {string} target
 * @param {string | undefined} name
 * @returns {Promise<{ names: ReturnType<typeof projectNames> } | { problem: string }>}
 */
export async function namesFor(target, name) {
  if (name !== undefined && !DOTNET_NAME.test(name)) {
    return {
      problem: `--name '${name}' is not a valid .NET project name; use letters and digits, starting with a letter, e.g. --name ${projectNames(name).dotnet}`,
    };
  }
  if (name !== undefined && CSHARP_KEYWORDS.has(name)) {
    return { problem: `--name '${name}' is a C# keyword; choose another name, e.g. --name ${projectNames(name).dotnet}` };
  }
  if (name === undefined && words(path.basename(target)).length === 0) {
    return { problem: `cannot make a project name from the folder name '${path.basename(target)}'; pass --name <Name>` };
  }
  const names = name === undefined ? projectNames(path.basename(target)) : { ...projectNames(name), dotnet: name };
  if (TEMPLATE_TYPES.has(names.dotnet)) {
    return { problem: `'${names.dotnet}' is the name of a type the app's code or its test project uses; choose another name with --name` };
  }
  const manifest = JSON.parse(await readFile(path.join(TEMPLATE, 'package.json'), 'utf8'));
  if (Object.hasOwn({ ...manifest.dependencies, ...manifest.devDependencies }, names.npm)) {
    return { problem: `the app's npm name would be '${names.npm}', a package it depends on; choose another folder name or --name` };
  }
  return { names };
}

/** The repository root when this package runs from a Netjes checkout, else null. */
export function checkoutRoot() {
  const root = path.resolve(PACKAGE_ROOT, '..', '..');
  return existsSync(path.join(root, 'src', 'Netjes', 'Netjes.csproj')) ? root : null;
}

/** @returns {Promise<string>} */
export async function packageVersion() {
  const manifest = JSON.parse(await readFile(path.join(PACKAGE_ROOT, 'package.json'), 'utf8'));
  return String(manifest.version);
}

/**
 * Fills the name placeholders of a template file: `__NAME__` (the C# name), `__name__` (the npm name), `__TITLE__`.
 * @param {string} text
 * @param {ReturnType<typeof projectNames>} names
 */
export function fillNames(text, names) {
  return text.replaceAll('__NAME__', names.dotnet).replaceAll('__name__', names.npm).replaceAll('__TITLE__', names.title);
}

/**
 * Keeps or drops the parts of a template file that apply only to some apps, and removes the markers around them, each
 * on a line of its own: what is between `<!--netjes:if name-->` and `<!--netjes:else-->` or `<!--netjes:end-->` stays
 * when the app has `name`, and what is between `<!--netjes:else-->` and `<!--netjes:end-->` stays when it does not.
 * @param {string} text
 * @param {{ tests: boolean; e2e: boolean; pnpm?: boolean }} has what the app has
 */
export function keepSections(text, has) {
  return text.replace(
    /^<!--netjes:if (tests|e2e|pnpm)-->\n([\s\S]*?)(?:^<!--netjes:else-->\n([\s\S]*?))?^<!--netjes:end-->\n/gm,
    (_, /** @type {'tests' | 'e2e' | 'pnpm'} */ name, /** @type {string} */ kept, /** @type {string | undefined} */ otherwise) =>
      has[name] ? kept : (otherwise ?? ''),
  );
}

/** @param {string} file a path in the template @returns {Promise<string>} */
export const readTemplate = (file) => readFile(path.join(TEMPLATE, file), 'utf8');

/** @param {string} from @param {string} to */
const toPosix = (from, to) => path.relative(from, to).split(path.sep).join('/');

/** @param {string} target @param {'npm' | 'pnpm' | undefined} requested @param {string | undefined} userAgent */
export async function packageSetup(target, requested, userAgent) {
  if (requested === 'npm') return { manager: requested };
  /** @type {'npm' | 'pnpm'} */
  let manager = requested === 'pnpm' || userAgent?.startsWith('pnpm/') ? 'pnpm' : 'npm';
  for (let dir = path.dirname(target); ; dir = path.dirname(dir)) {
    const manifest = path.join(dir, 'pnpm-workspace.yaml');
    if (statSync(manifest, { throwIfNoEntry: false })?.isFile()) {
      const appDir = toPosix(dir, target);
      if (/[\r\n]/.test(appDir)) throw new Error('workspace app folders cannot contain line breaks in the Docker build context');
      return { manager: /** @type {const} */ ('pnpm'), workspaceRoot: dir, appDir, matched: await workspaceIncludes(manifest, appDir) };
    }
    if (statSync(path.join(dir, 'pnpm-lock.yaml'), { throwIfNoEntry: false })?.isFile()) manager = 'pnpm';
    if (path.dirname(dir) === dir) return { manager };
  }
}

/** @param {string} manifest @param {string} appDir */
async function workspaceIncludes(manifest, appDir) {
  const { parse } = await import('yaml');
  /** @type {unknown} */
  const settings = parse(await readFile(manifest, 'utf8'), { merge: true });
  if (settings == null) return false;
  if (typeof settings !== 'object' || Array.isArray(settings)) throw new Error(`${manifest} must contain a YAML mapping`);
  const globs = 'packages' in settings ? settings.packages : undefined;
  if (globs == null) return false;
  if (!Array.isArray(globs) || !globs.every((glob) => typeof glob === 'string' && glob.length > 0)) {
    throw new Error(`${manifest} must list nonempty strings under packages`);
  }
  if (appDir.split('/').some((part) => part === 'node_modules' || part === 'bower_components')) return false;
  // pnpm matches package manifests, so `apps/shop/**` includes `apps/shop/package.json` itself.
  const isExclusion = (/** @type {string} */ glob) => glob.startsWith('!') && !glob.startsWith('!(');
  const patterns = globs.filter((glob) => !isExclusion(glob));
  const excludes = globs.filter((glob) => isExclusion(glob) && (!glob.startsWith('!!') || glob.startsWith('!!(')))
    .map((glob) => glob.slice(1));
  const matches = (/** @type {string} */ glob) =>
    path.posix.matchesGlob(`${appDir}/package.json`, path.posix.join(glob, 'package.json'));
  return patterns.some(matches) && !excludes.some(matches);
}

/**
 * Copies the template into `target`, filling in the names and how Netjes is referenced: the local checkout
 * (ProjectReference + a `file:` dependency) or the published packages.
 * @param {string} target
 * @param {{ name?: string; packages?: boolean; manager?: 'npm' | 'pnpm'; compose?: boolean; workspace?: { root: string; appDir: string; dockerBuild: string } }} options
 */
export async function scaffold(target, options = {}) {
  const found = await namesFor(target, options.name);
  if ('problem' in found) throw new Error(found.problem);
  const { names } = found;
  const existing = await stat(target).catch(() => null);
  if (existing && !existing.isDirectory()) throw new Error(`${target} is a file, not a folder`);
  if (existing && (await readdir(target)).length > 0) throw new Error(`${target} already exists and is not empty; choose a new folder`);

  const version = await packageVersion();
  const root = options.packages ? null : checkoutRoot();
  const references = root
    ? `  <Import Project="${toPosix(target, root)}/src/Netjes/build/Netjes.targets" />\n\n` +
      `  <ItemGroup>\n    <ProjectReference Include="${toPosix(target, root)}/src/Netjes/Netjes.csproj" />\n  </ItemGroup>\n`
    : // Exact versions: the C# and npm halves speak one payload protocol, and a bare NuGet version is a minimum.
      `  <ItemGroup>\n    <PackageReference Include="Netjes" Version="[${version}]" />\n  </ItemGroup>\n`;
  const dependency = root ? `file:${toPosix(target, path.join(root, 'packages', 'netjes'))}` : version;
  const pnpm = options.manager === 'pnpm';
  const workspace = options.workspace;
  const compose = !pnpm || (!workspace && options.compose === true);
  const dockerfile = workspace ? 'Dockerfile.workspace' : pnpm ? 'Dockerfile.pnpm' : 'Dockerfile';
  const rootIgnore = workspace ? await readFile(path.join(workspace.root, '.dockerignore'), 'utf8').catch((error) => {
    if (error.code === 'ENOENT') return '';
    throw error;
  }) : '';

  /** @param {string} text */
  const fill = (text) =>
    fillNames(text.replaceAll('<!--NETJES_REFERENCES-->\n', references).replaceAll('__NETJES_DEPENDENCY__', dependency), names);

  /** @param {string} from @param {string} to */
  async function copy(from, to) {
    await mkdir(to, { recursive: true });
    for (const entry of await readdir(from)) {
      const top = from === TEMPLATE;
      if (top && (entry.startsWith('Dockerfile.') || (!compose && entry.startsWith('docker-compose')))) continue;
      const source = path.join(from, top && entry === 'Dockerfile' ? dockerfile : entry);
      const name = top && workspace && entry === '.dockerignore' ? 'Dockerfile.dockerignore' : (RENAMED.get(entry) ?? entry);
      const destination = path.join(to, fill(name));
      if ((await stat(source)).isDirectory()) await copy(source, destination);
      else {
        const template = name === 'Dockerfile.dockerignore' ? path.join(TEMPLATE, 'Dockerfile.workspace.dockerignore') : source;
        let content = fill(keepSections(await readFile(template, 'utf8'), { tests: true, e2e: true, pnpm }));
        if (workspace && entry === 'Dockerfile') {
          const dir = `"${workspace.appDir.replace(/["\\$]/g, '\\$&')}"`;
          content = content.replaceAll('__APP_DIR__', () => dir);
        }
        if (top && entry === 'Dockerfile' && dockerfile === 'Dockerfile.pnpm') {
          content = content.replace(/^# netjes:if compose\n([\s\S]*?)^# netjes:end\n/m, compose ? '$1' : '');
        }
        if (workspace && name === 'Dockerfile.dockerignore') {
          const dir = workspace.appDir.replace(/[\\*?\[]/g, '\\$&');
          content = content.replaceAll('__APP_DIR__', () => dir);
          // Docker uses this file in place of the root ignore file. Keep the root rules and their order.
          if (rootIgnore) {
            content += `\n${rootIgnore.replace(/^\uFEFF/, '').replaceAll('\r\n', '\n')}`;
            if (!content.endsWith('\n')) content += '\n';
          }
        }
        if (pnpm && top && entry === 'README.md') {
          content = content.replaceAll('npm run dev', 'pnpm dev').replaceAll('npm run ', 'pnpm run ')
            .replaceAll('npm test', 'pnpm test').replaceAll('npx ', 'pnpm exec ')
            .replace(/^dotnet publish -c Release$/m, 'dotnet publish -c Release -p:NetjesBuildCommand="pnpm run build"');
          content = content.replace('__DOCKER_BUILD__', () => workspace?.dockerBuild ?? 'docker build .')
            .replace('__DOCKER_CONTEXT__', workspace ? 'workspace root' : 'app folder')
            .replace('__COMPOSE_SETUP__', compose
              ? 'Use `docker compose up` for development and `docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d` for production. Set `APP_PORT` to move the app from port 8080 and `VITE_PORT` to move Vite from 5173 in development. Compose supplies the volumes for Data Protection keys.'
              : 'Compose files are omitted.');
        }
        await writeFile(destination, content);
      }
    }
  }

  await copy(TEMPLATE, target);
  for (const skill of await skillFiles()) {
    await mkdir(path.dirname(path.join(target, skill.path)), { recursive: true });
    await writeFile(path.join(target, skill.path), skill.text);
  }
  return { names, mode: root ? 'checkout' : 'packages' };
}

/**
 * The skill pack's files, by their path in an app (`.claude/skills/netjes/SKILL.md`, posix).
 * @returns {Promise<{ path: string; text: string }[]>}
 */
export async function skillFiles() {
  const entries = await readdir(SKILLS, { recursive: true, withFileTypes: true });
  const files = entries.filter((entry) => entry.isFile()).map((entry) => path.join(entry.parentPath, entry.name));
  return Promise.all(
    files.sort().map(async (file) => ({
      path: ['.claude', 'skills', ...path.relative(SKILLS, file).split(path.sep)].join('/'),
      text: await readFile(file, 'utf8'),
    })),
  );
}
