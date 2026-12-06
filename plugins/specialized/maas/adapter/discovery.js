'use strict';

globalThis.nexusDiscoverScript = discoverFromSource(input => {
  const candidates = [], diagnostics = [];
  const executable = 'MaaStellaSora.exe';
  if (!sourceExists(executable, 'file')) return sourceResult(input, [], []);
  const editor = sourceEditor(input, executable, ['config', 'appsettings.json'], false, true);
  if (!sourceExists('appsettings.json', 'file')) return sourceResult(input, [], ['maas_source_settings_missing'], editor);
  const settings = sourceConfiguration(input, 'appsettings.json', 'maas_source_global_invalid', diagnostics,
    content => strictConfigurationJson(content, 'maas'));
  if (!settings) return sourceResult(input, [], diagnostics, editor);
  const name = settings.DefaultConfig ?? 'Default';
  if (typeof name !== 'string' || !name || name.length > 128 || /[\\/:\u0000-\u001f]/.test(name))
    return sourceResult(input, [], ['maas_source_global_invalid'], editor);
  let globalPath = name === 'Default' ? 'config/config.json' : 'config/mfa_' + name + '.json';
  if (!sourceExists(globalPath, 'file')) globalPath = 'config/config.json';
  const interfaces = ['interface.json', 'interface.jsonc', 'assets/interface.json', 'assets/interface.jsonc'].filter(path => sourceExists(path, 'file'));
  if (interfaces.length !== 1) return sourceResult(input, [], ['maas_interface_ambiguous_or_missing'], editor);
  const [pi] = interfaces;
  for (const path of sourceFiles('config/instances', /\.json$/)) {
    const id = path.slice('config/instances/'.length, -5);
    if (!/^[A-Za-z0-9_-]{1,128}$/.test(id)) { diagnostics.push('maas_source_instance_invalid'); continue; }
    const candidate = sourceCandidate(input.purpose === 'edit' ? path : pi + ':' + path, id + ' · ' + pi, executable, ['--instance', id],
      [sourceResource('main', path, 'json'), sourceResource('global', globalPath, 'json'), sourceResource('settings', 'appsettings.json', 'json')],
      ['logs/log-*.log', 'debug/maafw*.log']);
    if (candidate) {
      candidate.exclusiveProgram = true;
      if (input.purpose !== 'edit') candidate.runIdentity = path;
    }
    else if (input.purpose === 'edit') diagnostics.push('maas_source_global_missing');
    candidates.push(candidate);
  }
  return sourceResult(input, candidates, [...new Set(diagnostics)], editor);
});
