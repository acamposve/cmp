/**
 * Puerta de licencias de terceros (Doc 17 §2.3): solo entran dependencias con
 * una licencia de la lista permitida; GPL/AGPL y cualquier licencia desconocida
 * bloquean el PR. Lee package-lock.json y los project.assets.json que genera
 * `dotnet restore` (incluidas las transitivas), sin herramientas externas.
 *
 * Uso: dotnet restore CMP.slnx && node scripts/check-licenses.mjs
 */
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';

const ALLOWED = new Set([
  '0BSD', 'Apache-2.0', 'BlueOak-1.0.0', 'BSD-2-Clause', 'BSD-3-Clause', 'CC-BY-4.0',
  'CC0-1.0', 'ISC', 'MIT', 'PostgreSQL', 'Python-2.0', 'Unlicense', 'Zlib'
]);

/** Paquetes NuGet sin expresión SPDX: licencia verificada a mano para esa versión. */
const REVIEWED = {
  'Isopoh.Cryptography.Argon2/2.0.0': 'CC-BY-4.0',
  'Isopoh.Cryptography.Blake2b/2.0.0': 'CC-BY-4.0',
  'Isopoh.Cryptography.SecureArray/2.0.0': 'CC-BY-4.0',
  'Mono.Cecil/0.11.3': 'MIT',
  'NetArchTest.Rules/1.3.2': 'MIT',
  'xunit.abstractions/2.0.3': 'Apache-2.0'
};

/** "A OR B" basta con una permitida; "A AND B" exige todas. */
function isAllowed(expression) {
  return expression
    .replace(/[()]/g, '')
    .split(/\s+OR\s+/)
    .some((option) => option.split(/\s+AND\s+/).every((id) => ALLOWED.has(id.trim())));
}

function npmPackages() {
  const lock = JSON.parse(readFileSync('src/frontend/package-lock.json', 'utf8'));
  return Object.entries(lock.packages)
    .filter(([path]) => path !== '')
    .map(([path, entry]) => ({
      id: `npm ${path.split('node_modules/').pop()}/${entry.version}`,
      license: entry.license ?? 'sin licencia declarada'
    }));
}

function nugetPackages() {
  const packages = new Map();
  const assets = ['src', 'tests', 'scripts'].flatMap((root) =>
    readdirSync(root, { recursive: true })
      .filter((file) => /[\\/]obj[\\/]project\.assets\.json$/.test(file) && !file.includes('node_modules'))
      .map((file) => join(root, file))
  );
  for (const file of assets) {
    const { libraries, packageFolders } = JSON.parse(readFileSync(file, 'utf8'));
    for (const [id, library] of Object.entries(libraries)) {
      if (library.type === 'package' && !packages.has(id)) {
        packages.set(id, { id: `nuget ${id}`, license: REVIEWED[id] ?? nuspecLicense(library, packageFolders) });
      }
    }
  }
  return [...packages.values()];
}

function nuspecLicense(library, packageFolders) {
  const nuspec = library.files.find((file) => file.endsWith('.nuspec'));
  const path = Object.keys(packageFolders)
    .map((folder) => join(folder, library.path, nuspec))
    .find(existsSync);
  const expression = path && /<license type="expression"[^>]*>([^<]+)</.exec(readFileSync(path, 'utf8'))?.[1];
  return expression || 'sin expresión SPDX: revisar y añadir a REVIEWED';
}

const npm = npmPackages();
const nuget = nugetPackages();
if (nuget.length === 0) {
  console.error('No hay project.assets.json: ejecute antes `dotnet restore CMP.slnx`.');
  process.exit(1);
}

const rejected = [...npm, ...nuget].filter(({ license }) => !isAllowed(license));
for (const { id, license } of rejected) {
  console.error(`::error::Licencia no permitida: ${id} (${license})`);
}
console.log(`Licencias revisadas: ${npm.length} npm, ${nuget.length} NuGet; rechazadas: ${rejected.length}.`);
process.exit(rejected.length === 0 ? 0 : 1);
