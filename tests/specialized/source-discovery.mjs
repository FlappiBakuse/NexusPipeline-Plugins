import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import vm from 'node:vm';
import { createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');
const requested = process.argv[2] ?? '';
const output = path.resolve(requested);
const relative = path.relative(root, output);
if (!path.isAbsolute(requested) || (!relative.startsWith('..' + path.sep) && !path.isAbsolute(relative)) || fs.existsSync(output))
  throw Error('Explicit new external output required');
fs.mkdirSync(output, { recursive: true });
const scripts = new Map(), adapters = [], results = [];
let preparationError;
try {
  for (const id of ['baah', 'bettergi', 'march7th', 'oknte', 'okww', 'zzzonedragon', 'maaend', 'maas', 'maa-framework']) {
    const directory = path.join(output, id);
    const assembly = spawnSync(process.env.NEXUS_TEST_PYTHON_EXE || 'python', ['-B',
      path.join(root, 'tests/specialized/assemble.py'), root, id, directory], { encoding: 'utf8', timeout: 30000 });
    if (assembly.status !== 0) throw Error(id + ': ' + (assembly.error || assembly.stderr || assembly.stdout));
    const script = fs.readFileSync(path.join(directory, 'adapter.js'));
    scripts.set(id, new vm.Script(script.toString('utf8'), { filename: id + '/adapter.js' }));
    adapters.push({ extensionId: id, adapterSha256: createHash('sha256').update(script).digest('hex'),
      sourceInputs: JSON.parse(assembly.stdout).records });
  }
} catch (error) {
  preparationError = String(error);
}

function discover(extension, files, purpose) {
  return discoveryRunner(extension)(files, purpose);
}

function discoveryRunner(extension, observeList, observeRead) {
  let entries, files;
  const context = vm.createContext({
    nexusListSource(relative) {
      observeList?.(relative);
      let parent = '';
      for (const name of relative ? relative.split('/') : []) {
        assert.equal(entries.get(parent)?.get(name), 'directory', 'Only observed exact directory names may be listed');
        parent = parent ? parent + '/' + name : name;
      }
      return JSON.stringify([...(entries.get(relative) || [])].map(([name, kind]) => ({ name, kind })));
    },
    nexusReadSource(relative) {
      observeRead?.(relative);
      assert.ok(Object.hasOwn(files, relative));
      const file = files[relative];
      return Buffer.isBuffer(file) ? new TextDecoder('utf-8', { fatal: true }).decode(file) : file;
    }
  }, { codeGeneration: { strings: false, wasm: false } });
  scripts.get(extension).runInContext(context, { timeout: 1000 });
  return (currentFiles, purpose) => {
    files = currentFiles;
    entries = new Map([['', new Map()]]);
    for (const file of Object.keys(files)) {
      const parts = file.split('/');
      for (let index = 0; index < parts.length; index++) {
        const parent = parts.slice(0, index).join('/');
        if (!entries.has(parent)) entries.set(parent, new Map());
        entries.get(parent).set(parts[index], index === parts.length - 1 ? 'file' : 'directory');
      }
    }
    const entry = extension === 'maa-framework' ? 'nexusScriptSource' : 'nexusDiscoverScript';
    const result = vm.runInContext(`JSON.stringify(${entry}(${JSON.stringify({ format: 'nexus.script.source', version: 1,
      direction: 'request', extensionId: extension, operationId: 'cc11af43-7f60-450b-a003-3458bbd197fe', purpose })}))`, context, { timeout: 1000 });
    return JSON.parse(result);
  };
}
function test(name, action) {
  if (preparationError !== undefined) return;
  try {
    action();
    results.push({ name, status: 'PASS' });
  } catch (error) {
    results.push({ name, status: 'FAIL', error: String(error) });
  }
}
function resourcePaths(candidate) {
  return candidate.resources.map(({ resourceId, path }) => [resourceId, path]).sort();
}

const baah = { 'BAAH.exe': '', 'DATA/CONFIGS/software_config.json': '{}', 'BAAH_CONFIGS/one.json': '{}' };
test('BAAH single config uses its explicit filename and software config', () => {
  const result = discover('baah', baah); assert.equal(result.candidates.length, 1);
  assert.deepEqual(result.candidates[0].arguments, ['one.json']);
  assert.deepEqual(resourcePaths(result.candidates[0]), [
    ['main', 'BAAH_CONFIGS/one.json'], ['software-config', 'DATA/CONFIGS/software_config.json']]);
  assert.deepEqual(result.candidates[0].logPaths, ['DATA/LOGS/log_*.txt']);
});
test('BAAH multiple configs remain distinct and no storage file is treated as a task config', () => {
  const result = discover('baah', { ...baah, 'BAAH_CONFIGS/two.json': '{}', 'DATA/USER_STORAGE/STORAGEabcd.json': '{}' });
  assert.deepEqual(result.candidates.map(item => item.candidateId).sort(), ['BAAH_CONFIGS/one.json', 'BAAH_CONFIGS/two.json']);
});
test('BAAH lists each exact directory once per discovery and reads new listings on the next invocation', () => {
  const reads = [];
  const run = discoveryRunner('baah', directory => reads.push(directory));
  const populated = Object.fromEntries(Array.from({ length: 32 }, (_, index) => [`BAAH_CONFIGS/task-${index}.json`, '{}']));
  const inputs = { 'BAAH.exe': '', 'DATA/CONFIGS/software_config.json': '{}', 'DATA/USER_STORAGE/unrelated.json': '{}' };
  assert.equal(run({ ...inputs, ...populated }).candidates.length, 32);
  const first = reads.splice(0);
  assert.deepEqual(run({ ...inputs, 'BAAH_CONFIGS/replaced.json': '{}' }).candidates.map(item => item.candidateId), ['BAAH_CONFIGS/replaced.json']);
  const paths = ['', 'BAAH_CONFIGS', 'DATA', 'DATA/CONFIGS', 'DATA/USER_STORAGE'];
  assert.equal(first.length, paths.length, `first invocation listed ${first.length} directories`);
  assert.deepEqual(first.sort(), paths);
  assert.deepEqual(reads.sort(), paths);
});
test('Missing BAAH executable yields no runnable source', () => {
  const { 'BAAH.exe': ignored, ...files } = baah; assert.equal(discover('baah', files).candidates.length, 0);
});
test('BAAH retains only the selected filename-derived progress storage including Unicode filenames', () => {
  for (const name of ['one.json', '账号 一.json', 'x'.repeat(100) + '.json']) {
    const selected = 'DATA/USER_STORAGE/STORAGE' + createHash('sha1').update(name).digest('hex').slice(0, 8) + '.json';
    const result = discover('baah', { 'BAAH.exe': '', 'DATA/CONFIGS/software_config.json': '{}',
      ['BAAH_CONFIGS/' + name]: '{}', [selected]: '{}', 'DATA/USER_STORAGE/STORAGEffffffff.json': '{}' });
    assert.deepEqual(result.candidates[0].resources.filter(row => row.resourceId === 'progress').map(row => row.path), [selected]);
  }
});
const bettergi = { 'BetterGI.exe': '', 'User/config.json': '{}', 'User/OneDragon/file.json': '{"Name":"显式配置"}' };
test('BetterGI command uses saved config name instead of filename', () => {
  assert.deepEqual(discover('bettergi', bettergi).candidates[0].arguments, ['startOneDragon', '显式配置']);
});
test('BetterGI duplicate names refuse ambiguous command line selection', () => {
  const result = discover('bettergi', { ...bettergi, 'User/OneDragon/duplicate.json': '{"Name":"显式配置"}' });
  assert.equal(result.candidates.length, 0); assert.deepEqual(result.diagnostics, ['bettergi_source_name_ambiguous']);
});
test('BetterGI malformed config is rejected without falling back to another config', () => {
  assert.throws(() => discover('bettergi', { ...bettergi, 'User/OneDragon/broken.json': '{' }), /bettergi_configuration_incomplete/);
});
test('March7th uses launcher and requires separate worker', () => {
  const files = { 'March7th Launcher.exe': '', 'March7th Assistant.exe': '', 'config.yaml': '{}' };
  assert.equal(discover('march7th', files).candidates[0].executable, 'March7th Assistant.exe');
  assert.deepEqual(discover('march7th', files).candidates[0].arguments, ['main', '--non-interactive', '--after-finish', 'Exit']);
  assert.equal(discover('march7th', files, 'edit').editor.executable, 'March7th Launcher.exe');
  delete files['March7th Assistant.exe']; assert.equal(discover('march7th', files).candidates.length, 0);
});
for (const [extension, app, task, version, origin, sourcePaths] of [
  ['oknte', 'ok-nte', 'DailyRoutineTask', 'v1.5.12', 'BnanZ0/ok-nte-update.git',
    ['requirements.txt', 'src/config.py', 'src/tasks/daily/DailyRoutineTask.py']],
  ['okww', 'ok-ww', 'DailyTask', 'v3.8.14', 'ok-oldking/ok-ww-update2.git',
    ['requirements.txt', 'config.py', 'src/task/DailyTask.py']]
]) {
  const layout = 'data/apps/' + app + '/';
  const directory = layout + 'working/configs/';
  const bindings = { main: directory + task + '.json', devices: directory + 'devices.json' };
  if (extension === 'oknte') bindings['routine-configs'] = directory + 'DailyRoutineTaskConfigs.json';
  const files = Object.fromEntries(Object.values(bindings).map(file => [file, '{}']));
  files[app + '.exe'] = '';
  const appJson = { installed: true, current_version: version, current_profile: 'China',
    profiles: [{ name: 'China', main_script: 'main.py', git_url: 'https://cnb.cool/' + origin }] };
  files[layout + 'app.json'] = JSON.stringify(appJson);
  for (const path of sourcePaths) for (const directory of ['working/', 'repo/']) files[layout + directory + path] = 'verified assignment';
  if (extension === 'oknte') files[directory + 'CoffeeTask.json'] = '{}';

  test(extension + ' discovers the daily candidate with one listing per required directory', () => {
    const lists = [];
    const run = discoveryRunner(extension, path => lists.push(path));
    const result = run(files); assert.equal(result.candidates.length, 1);
    const [candidate] = result.candidates;
    assert.equal(candidate.candidateId, 'daily');
    assert.equal(candidate.title, '单账号日常');
    assert.equal(candidate.executable, app + '.exe');
    assert.deepEqual(candidate.arguments, ['-u', 'manual', '-t', task, '-e']);
    assert.deepEqual(candidate.logPaths, [layout + 'working/logs/ok-script.log']);
    assert.deepEqual(resourcePaths(candidate), Object.entries(bindings).sort());
    assert.ok(candidate.resources.every(resource => resource.syntax === 'json'));
    const branches = extension === 'oknte' ? ['src', 'src/tasks', 'src/tasks/daily'] : ['src', 'src/task'];
    assert.deepEqual(lists.splice(0).sort(), ['', 'data', 'data/apps', layout.slice(0, -1),
      ...['repo', 'working'].flatMap(branch => [layout + branch, ...branches.map(dir => layout + branch + '/' + dir)]),
      directory.slice(0, -1)].sort());
    const outdated = run({ ...files, [layout + 'app.json']: JSON.stringify({ ...appJson, current_version: 'v99.0' }) });
    assert.deepEqual(outdated.candidates, []);
    assert.deepEqual(outdated.diagnostics, [extension + '_runtime_profile_unverified']);
    assert.deepEqual(lists, ['', 'data', 'data/apps', layout.slice(0, -1)]);
    const reads = [];
    const incompleteRuntime = { ...files };
    delete incompleteRuntime[layout + 'repo/' + sourcePaths.at(-1)];
    const incomplete = discoveryRunner(extension, undefined, path => reads.push(path))(incompleteRuntime);
    assert.deepEqual(incomplete.candidates, []);
    assert.deepEqual(incomplete.diagnostics, [extension + '_runtime_working_source_unverified']);
    assert.deepEqual(reads, [layout + 'app.json']);
  });

  test(extension + ' rejects altered code and missing required configuration', () => {
    const changed = discover(extension, { ...files, [layout + 'working/' + sourcePaths[1]]: 'different code' });
    assert.deepEqual(changed.candidates, []);
    assert.deepEqual(changed.diagnostics, [extension + '_runtime_working_source_unverified']);
    for (const file of Object.values(bindings)) {
      const incomplete = { ...files };
      delete incomplete[file];
      assert.deepEqual(discover(extension, incomplete).candidates, [], file);
    }
  });
}
const okwwLayout = 'data/apps/ok-ww/';
const okwwConfigs = okwwLayout + 'working/configs/';
const okwwAccounts = okwwConfigs + 'MultiAccountConfig.json';
const okwwMode = okwwConfigs + 'MultiAccountDailyTask.json';
const okwwFiles = {
  'ok-ww.exe': '',
  [okwwLayout + 'app.json']: JSON.stringify({ installed: true, current_version: 'v3.8.14', current_profile: 'China',
    profiles: [{ name: 'China', main_script: 'main.py', git_url: 'https://cnb.cool/ok-oldking/ok-ww-update2.git' }] }),
  ...Object.fromEntries(['working/', 'repo/'].flatMap(directory =>
    ['requirements.txt', 'config.py', 'src/task/DailyTask.py'].map(file => [okwwLayout + directory + file, 'fixture']))),
  [okwwConfigs + 'DailyTask.json']: '{}',
  [okwwConfigs + 'devices.json']: '{}',
  [okwwMode]: '{"Per-account Configuration":true}'
};
const sampleOkwwAccounts = [
  { account_key: 'fixture-account-first', task: { module: 'src.task.DailyTask', class: 'DailyTask' }, config: { private_value: 'do-not-return' } },
  { account_key: 'fixture-account-second', enabled: false, task: null, config: {} },
  { account_key: 'fixture-account-third', enabled: true,
    task: { module: 'src.task.OtherTask', class: 'OtherTask' }, config: { option: 1, other: 2 } }
];
test('OkWW edit discovery exposes only ordered redacted multi-account configuration summaries', () => {
  const files = { ...okwwFiles, [okwwAccounts]: JSON.stringify({ accounts: sampleOkwwAccounts }) };
  const result = discover('okww', files, 'edit');
  assert.deepEqual(result.accountPreview, { state: 'ready', mode: 'enabled', accounts: [
    { enabled: true, task: 'DailyTask', overrideCount: 1 },
    { enabled: false, task: 'loginOnly', overrideCount: 0 },
    { enabled: true, task: 'unknown', overrideCount: 2 }
  ] });
  assert.deepEqual(result.candidates.map(row => row.candidateId), ['daily']);
  assert.ok(!JSON.stringify(result).includes('fixture-account-'));
  assert.ok(!JSON.stringify(result).includes('do-not-return'));
  assert.ok(!Object.hasOwn(discover('okww', files), 'accountPreview'));
});
test('OkWW read-only preview works when the installed version has no runnable candidate', () => {
  const files = { ...okwwFiles,
    [okwwLayout + 'app.json']: okwwFiles[okwwLayout + 'app.json'].replace('v3.8.14', 'v3.8.15'),
    [okwwAccounts]: '{"accounts":[]}', [okwwMode]: '{"Per-account Configuration":false}' };
  const result = discover('okww', files, 'edit');
  assert.deepEqual(result.accountPreview, { state: 'empty', mode: 'disabled', accounts: [] });
  assert.deepEqual(result.candidates, []);
  assert.deepEqual(result.diagnostics, ['okww_runtime_profile_unverified']);
});
test('OkWW keeps daily discovery available for missing or invalid multi-account configuration', () => {
  const missing = discover('okww', okwwFiles, 'edit');
  assert.deepEqual(missing.accountPreview, { state: 'empty', mode: 'enabled', accounts: [] });
  for (const content of ['{', '{"accounts":[],"accounts":[]}',
    JSON.stringify({ accounts: [sampleOkwwAccounts[0], sampleOkwwAccounts[0]] }),
    JSON.stringify({ accounts: [{ ...sampleOkwwAccounts[0], enabled: 'false' }] }),
    JSON.stringify({ accounts: [{ ...sampleOkwwAccounts[0], task: { module: 'src.task.MultiAccountConfigTask', class: 'MultiAccountConfigTask' } }] })
  ]) {
    const result = discover('okww', { ...okwwFiles, [okwwAccounts]: content }, 'edit');
    assert.deepEqual(result.accountPreview, { state: 'invalid', mode: 'enabled', accounts: [] });
    assert.deepEqual(result.candidates.map(row => row.candidateId), ['daily']);
  }
});
test('OkWW preserves daily discovery when optional account files are not valid UTF-8', () => {
  const invalid = Buffer.from([0xff]);
  const result = discover('okww', { ...okwwFiles, [okwwMode]: invalid, [okwwAccounts]: invalid }, 'edit');
  assert.deepEqual(result.accountPreview, { state: 'invalid', mode: 'unknown', accounts: [] });
  assert.deepEqual(result.candidates.map(row => row.candidateId), ['daily']);
});
test('ZZZ explicit two digit instances retain account and group together', () => {
  const files = { 'OneDragon-Launcher.exe': '', 'config/one_dragon.yml': '{}' };
  for (const id of ['01', '02', '3', 'active']) {
    files['config/' + id + '/one_dragon/_group.yml'] = '{}'; files['config/' + id + '/game_account.yml'] = '{}';
  }
  const result = discover('zzzonedragon', files);
  for (const candidate of result.candidates) {
    const id = candidate.candidateId;
    assert.deepEqual(candidate.arguments, ['-o', '-i', id]);
    assert.equal(candidate.resources.find(row => row.resourceId === 'group:' + id)?.path, 'config/' + id + '/one_dragon/_group.yml');
    assert.equal(candidate.resources.find(row => row.resourceId === 'account:' + id)?.path, 'config/' + id + '/game_account.yml');
  }
  assert.deepEqual(result.candidates.map(row => row.candidateId).sort(), ['01', '02']);
});
test('MaaEnd duplicate instance IDs are rejected', () => {
  const result = discover('maaend', { 'MaaEnd.exe': '', 'interface.json': '{}',
    'config/mxu-MaaEnd.json': '{"version":"1.0","settings":{"autoStartInstanceId":"one"},"instances":[{"id":"one"},{"id":"two"},{"id":"two"}]}' });
  assert.equal(result.candidates.length, 0); assert.deepEqual(result.diagnostics, ['maaend_source_instance_ambiguous']);
});
test('MaaEnd offers the configured auto-start instance for each declared interface', () => {
  const result = discover('maaend', { 'MaaEnd.exe': '', 'interface.json': '{}', 'assets/interface.json': '{}',
    'config/mxu-MaaEnd.json': '{"version":"1.0","settings":{"autoStartInstanceId":"one"},"instances":[{"id":"one"},{"id":"two"}]}' });
  assert.deepEqual(result.candidates.map(row => row.candidateId).sort(), ['assets/interface.json:config/mxu-MaaEnd.json:one', 'interface.json:config/mxu-MaaEnd.json:one']);
  for (const row of result.candidates) {
    assert.deepEqual(row.arguments, ['--autostart', '--quit-after-run']);
    assert.equal(row.runIdentity, 'config/mxu-MaaEnd.json:one');
  }
});
test('MaaEnd edit discovery counts selectable instances across a document once', () => {
  const result = discover('maaend', { 'MaaEnd.exe': '', 'interface.json': '{}', 'assets/interface.json': '{}',
    'config/mxu-MaaEnd.json': '{"version":"1.0","settings":{"autoStartInstanceId":"one"},"instances":[{"id":"one"},{"id":"two"}]}' }, 'edit');
  assert.deepEqual(result.candidates.map(row => row.candidateId), ['config/mxu-MaaEnd.json:one', 'config/mxu-MaaEnd.json:two']);
  assert.deepEqual(result.editor.arguments, []);
  assert.equal(result.editor.executable, 'MaaEnd.exe');
  assert.deepEqual(result.editor.scopes, ['config']);
  assert.deepEqual(result.candidates[1].instance, { collection: 'instances', identity: 'id', value: 'two', selection: ['settings', 'autoStartInstanceId'] });
});
test('MaaEnd ignores root MXU files in run and edit discovery', () => {
  const files = { 'MaaEnd.exe': '', 'interface.json': '{}',
    'mxu.json': '{"version":"1.0","settings":{"autoStartInstanceId":"retired"},"instances":[{"id":"retired"}]}' };
  for (const purpose of ['run', 'edit']) {
    const rootOnly = discover('maaend', files, purpose);
    assert.deepEqual(rootOnly.candidates, []);
    if (purpose === 'edit') assert.equal(rootOnly.editor.canCreate, true);
    const both = discover('maaend', { ...files,
      'config/mxu-MaaEnd.json': '{"version":"1.0","settings":{"autoStartInstanceId":"one"},"instances":[{"id":"one"}]}' }, purpose);
    assert.deepEqual(both.candidates.map(row => row.resources[0].path), ['config/mxu-MaaEnd.json']);
  }
});
test('BetterGI can open its editor before the first profile exists', () => {
  const result = discover('bettergi', { 'BetterGI.exe': '' }, 'edit');
  assert.deepEqual(result.candidates, []);
  assert.equal(result.editor.canCreate, true);
  assert.deepEqual(result.editor.arguments, []);
  assert.ok(result.editor.scopes.includes('User/OneDragon'));
});
test('MaaS independent instances ignore active GUI selection and bind named shared config', () => {
  const result = discover('maas', { 'MaaStellaSora.exe': '', 'interface.json': '{}',
    'appsettings.json': '{"DefaultConfig":"saved","Instances.LastActive":"foreign"}', 'config/mfa_saved.json': '{}',
    'config/instances/first.json': '{}', 'config/instances/second.json': '{}' });
  assert.deepEqual(result.candidates.map(row => row.arguments).sort(), [['--instance', 'first'], ['--instance', 'second']]);
  for (const row of result.candidates) {
    assert.equal(row.executable, 'MaaStellaSora.exe');
    assert.equal(row.runIdentity, 'config/instances/' + row.arguments[1] + '.json');
    assert.deepEqual(row.resources.filter(item => item.resourceId === 'global').map(item => item.path), ['config/mfa_saved.json']);
  }
});
test('MaaS unrelated Assets directory is not probed through a lowercase alias', () => {
  const result = discover('maas', { 'MaaStellaSora.exe': '', 'interface.json': '{}', 'Assets/icon.png': '',
    'appsettings.json': '{}', 'config/config.json': '{}', 'config/instances/one.json': '{}' });
  assert.deepEqual(result.candidates.map(row => row.candidateId), ['interface.json:config/instances/one.json']);
});
const maasInstallation = { 'interface.json': '{}', 'appsettings.json': '{}',
  'config/config.json': '{}', 'config/instances/one.json': '{}' };
test('MaaS native editor and edit candidate use the root executable', () => {
  const result = discover('maas', { ...maasInstallation, 'MaaStellaSora.exe': '' }, 'edit');
  assert.deepEqual(result.editor, { executable: 'MaaStellaSora.exe', arguments: [],
    scopes: ['config', 'appsettings.json'], canCreate: false, exclusiveProgram: true });
  assert.deepEqual(result.candidates.map(row => [row.executable, row.arguments, row.resources.map(item => item.path)]),
    [['MaaStellaSora.exe', ['--instance', 'one'], ['config/instances/one.json', 'config/config.json', 'appsettings.json']]]);
});
test('MaaS rejects legacy-only executables for run and edit', () => {
  const files = { ...maasInstallation, 'MFAAvalonia.exe': '' };
  assert.deepEqual(discover('maas', files).candidates, []);
  const edit = discover('maas', files, 'edit');
  assert.deepEqual(edit.candidates, []);
  assert.equal(edit.editor, undefined);
});
test('MaaS discovery requires a unique read-only interface', () => {
  const result = discover('maas', { ...maasInstallation, 'MaaStellaSora.exe': '', 'assets/interface.json': '{}' });
  assert.deepEqual(result.candidates, []);
  assert.deepEqual(result.diagnostics, ['maas_interface_ambiguous_or_missing']);
});
test('MaaFramework compiles the named MXU instance from the observed interface and executable', () => {
  const result = discover('maa-framework', { 'Maa.exe': '', 'interface.json': '{}',
    'mxu.json': '{"version":"1.0","instances":[{"id":"retired"}]}',
    'config/mxu.json': '{"version":"1.0","instances":[{"id":"named","name":"Named"}]}' });
  assert.equal(result.candidates.length, 1);
  const candidate = result.candidates[0];
  assert.equal(candidate.executable, 'Maa.exe');
  assert.deepEqual(candidate.projectSelection, { InterfacePath: 'interface.json', Language: 'zh_cn',
    ClientKind: 'mxu', Source: { Kind: 'mxu', Path: 'config/mxu.json', InstanceId: 'named' } });
});
const prepared = preparationError === undefined;
const passed = prepared && results.length > 0 && results.every(item => item.status === 'PASS');
const receipt = path.join(output, 'receipt.json');
const report = { status: passed ? 'PASS' : 'FAIL', caseCount: results.length,
  scope: 'Source discovery using the production assembler and synthetic source listings',
  preparation: { status: prepared ? 'PASS' : 'FAIL', adapters, ...(prepared ? {} : { error: preparationError }) },
  responsibilities: { lint: 'NOT_RUN', typecheck: 'NOT_RUN', test: prepared ? (passed ? 'PASS' : 'FAIL') : 'NOT_RUN', build: 'NOT_RUN' },
  command: process.argv, results };
fs.writeFileSync(receipt, JSON.stringify(report, null, 2) + '\n', { flag: 'wx' });
console.log(JSON.stringify({ status: report.status, caseCount: report.caseCount, receipt }));
process.exitCode = passed ? 0 : 1;
