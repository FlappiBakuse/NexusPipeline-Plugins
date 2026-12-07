'use strict';

globalThis.nexusTaskAdapter = defineTaskAdapter('maas', {
  read: maasRead, tasks: maasTasks, configuration: maasConfiguration, observe: maasObserve,
  diagnostics: config => maaDataDiagnostics(config, 'maas'),
  fields: ['executionTaskId', 'repetitionLimit'], structured: { dependencies: null, projection: null, retryPrerequisites: null },
  retryNotExecuted: true,
  acceptRetry: (task, row) => task.repetitionLimit === undefined || Number.isSafeInteger(row.completedRepetitions)
    && row.completedRepetitions >= 0 && row.completedRepetitions < task.repetitionLimit,
  beforeRead(input) {
    if (input.phase !== 'configuration' || !['editPrepare', 'editCommit'].includes(input.purpose)) return;
    const [resource] = maaDataResources(input, 'maas', 'settings');
    const settings = strictConfigurationJson(resource.content, 'maas');
    const exists = protocolOwn(settings, 'NoAutoStart'), value = input.purpose === 'editPrepare' ? 'True' : 'False';
    return { diagnostics: [], configPatches: [configPatch(input, resource, [
      { selector: ['NoAutoStart'], expected: exists ? settings.NoAutoStart : null,
        ...(exists ? {} : { expectedExists: false }), value }
    ])] };
  }
});
