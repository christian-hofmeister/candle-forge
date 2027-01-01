import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';

const baseline = readFileSync(new URL('../.nvmrc', import.meta.url), 'utf8').trim();
const manifest = JSON.parse(readFileSync(new URL('../package.json', import.meta.url), 'utf8'));

test('Node.js baseline, engine range and type definitions use the same major version', () => {
  const major = baseline.split('.')[0];
  assert.equal(manifest.engines.node, `>=${baseline} <${Number(major) + 1}`);
  assert.equal(process.versions.node.split('.')[0], major);
  assert.equal(manifest.devDependencies['@types/node'].split('.')[0], major);
});
