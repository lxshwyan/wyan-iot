import { existsSync } from 'node:fs';
import { readdir, readFile } from 'node:fs/promises';
import { dirname, extname, isAbsolute, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const repositoryRoot = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const ignoredDirectories = new Set(['.git', '.planning', '.local', 'node_modules', 'dist', 'bin', 'obj', 'artifacts']);
const markdownFiles = [];

async function collect(directory) {
  for (const entry of await readdir(directory, { withFileTypes: true })) {
    if (entry.isDirectory() && ignoredDirectories.has(entry.name)) {
      continue;
    }

    const path = join(directory, entry.name);
    if (entry.isDirectory()) {
      await collect(path);
    } else if (extname(entry.name).toLowerCase() === '.md') {
      markdownFiles.push(path);
    }
  }
}

await collect(repositoryRoot);

const missing = [];
const linkPattern = /!?\[[^\]]*]\((<[^>]+>|[^)\s]+)(?:\s+"[^"]*")?\)/g;

for (const file of markdownFiles) {
  const content = await readFile(file, 'utf8');
  for (const match of content.matchAll(linkPattern)) {
    const rawTarget = match[1].replace(/^<|>$/g, '');
    if (!rawTarget || rawTarget.startsWith('#') || /^[a-z][a-z0-9+.-]*:/i.test(rawTarget)) {
      continue;
    }

    const fileTarget = decodeURIComponent(rawTarget.split('#', 1)[0]);
    const absoluteTarget = isAbsolute(fileTarget) ? fileTarget : resolve(dirname(file), fileTarget);
    if (!existsSync(absoluteTarget)) {
      missing.push(`${file.slice(repositoryRoot.length + 1)} -> ${rawTarget}`);
    }
  }
}

if (missing.length > 0) {
  console.error('Missing local Markdown targets:');
  for (const item of missing) {
    console.error(`- ${item}`);
  }
  process.exit(1);
}

console.log(`Validated local links in ${markdownFiles.length} Markdown files.`);
