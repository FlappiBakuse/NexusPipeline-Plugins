import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import vm from 'node:vm';

export function discoverAdapters(root) {
  return ['managed', 'specialized'].flatMap(kind => {
    const directory = path.join(root, 'plugins', kind);
    return fs.readdirSync(directory, { withFileTypes: true }).filter(entry => entry.isDirectory())
      .map(entry => path.join(directory, entry.name, 'extension.json'))
      .filter(file => fs.existsSync(file)).map(file => JSON.parse(fs.readFileSync(file)))
      .filter(manifest => manifest.specialized);
  });
}

export function assembleProbe(root, extensionId, output) {
  const result = spawnSync(process.env.NEXUS_TEST_PYTHON_EXE || 'python',
    ['-B', path.join(root, 'tests/specialized/assemble.py'), root, extensionId, output],
    { encoding: 'utf8', timeout: 30000 });
  if (result.status !== 0) throw result.error ?? Error(extensionId + ': ' + (result.stderr || result.stdout || 'assembly failed'));
  const script = fs.readFileSync(path.join(output, 'adapter.js'));
  const program = new vm.Script(script.toString('utf8'), { filename: extensionId + '/adapter.js' });
  return { program, adapterSha256: createHash('sha256').update(script).digest('hex'),
    sourceInputs: JSON.parse(result.stdout).records };
}

export function taskProbe(program) {
  return (input, sources = {}) => {
    const context = vm.createContext({ input: structuredClone(input), nexusReadSource: name =>
      Object.hasOwn(sources, name) ? JSON.stringify(sources[name]) : 'null' },
    { codeGeneration: { strings: false, wasm: false } });
    program.runInContext(context, { timeout: 2000 });
    return JSON.parse(JSON.stringify(vm.runInContext('nexusTaskAdapter(input)', context, { timeout: 2000 })));
  };
}
