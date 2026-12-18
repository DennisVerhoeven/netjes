import assert from 'node:assert/strict';
import { execSync } from 'node:child_process';
import { readFileSync, mkdirSync, writeFileSync } from 'node:fs';
import { dirname } from 'node:path';

const fixture = new URL('../../tests/fixtures/existing-app-netjes/', import.meta.url);
const destinations = [
  [], ['package.json', 'install'], ['vite.config.ts'],
  ['tsconfig.json', 'tsconfig.app.json', 'tsconfig.node.json'],
  ['app/layout.tsx', 'app/page.tsx', 'styles/global.css'], ['Program.cs'], [], [],
];

/** @param {string} guide */
export function steps(guide) {
  const section = guide.split('## Add Netjes to an existing app\n')[1].split('\n## Next')[0];
  const parts = section.split(/^(?=\d+\. )/m).slice(1);
  assert.equal(parts.length, 8);
  return parts.flatMap((part, i) => {
    assert.ok(part.startsWith(`${i + 1}. `));
    const blocks = [...part.matchAll(/^   ```(\w+)\n([\s\S]*?)^   ```$/gm)];
    const names = destinations[i];
    assert.equal(blocks.length, names.length, `step ${i + 1}`);
    assert.equal(part.match(/```/g)?.length ?? 0, blocks.length * 2);
    const files = blocks.map(([, lang, body], j) => {
      const file = names[j];
      if (file !== 'install') assert.ok(part.includes('`' + file + '`'), file);
      assert.equal(lang, file === 'install' ? 'bash' : file === 'Program.cs' ? 'csharp' : file.split('.').pop());
      return [file, body.replace(/^   /gm, '')];
    });
    const prefix = ['dotnet add package Netjes', '', '', '', '', '', 'npx netjes generate', 'npm run dev'][i];
    if (prefix) {
      const command = part.split('`')[1];
      assert.ok(command.startsWith(prefix));
      files.push(['command', command]);
    }
    return files;
  });
}

/** @param {string} source @param {string} group */
export function insert(source, group) {
  const edits = JSON.parse(readFileSync(new URL('program.edits.json', fixture), 'utf8'));
  for (const [anchor, line] of edits[group]) {
    const lines = source.split('\n');
    assert.equal(lines.filter(item => item === anchor).length, 1, anchor);
    lines.splice(lines.indexOf(anchor) + 1, 0, line);
    source = lines.join('\n');
  }
  return source;
}

if (import.meta.main) {
  const [operation, version, feed] = process.argv.slice(2);
  if (operation === 'add') {
    const guide = readFileSync(new URL('../../docs/getting-started.md', import.meta.url), 'utf8');
    for (const [file, body] of steps(guide)) {
      if (file === 'Program.cs') {
        const updated = insert(readFileSync(file, 'utf8'), 'add');
        for (const line of body.split('\n').filter(line => /Netjes\(|MapPages\(|UseAntiforgery\(/.test(line)))
          assert.ok(updated.includes(line.split(' //')[0]), line);
        writeFileSync(file, updated);
      } else if (file === 'install' || file === 'command') {
        if (body === 'npm run dev') {
          writeFileSync('../dev.sh', body + '\n');
          continue;
        }
        execSync('set -e\n' + body.replace(/--version [\d.]+/, '--version ' + version)
          .replace(/netjes@[\d.]+/, feed ? `'${feed}/netjes-${version}.tgz'` : 'netjes@' + version),
        { stdio: 'inherit' });
      } else {
        mkdirSync(dirname(file), { recursive: true });
        writeFileSync(file, body);
      }
    }
  } else {
    writeFileSync('Program.cs', insert(readFileSync('Program.cs', 'utf8'), operation));
  }
}
