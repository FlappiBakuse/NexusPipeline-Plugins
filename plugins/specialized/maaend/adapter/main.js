'use strict';

globalThis.nexusTaskAdapter = defineTaskAdapter('maaend', {
  read: maaendRead, tasks: maaendTasks, configuration: maaendConfiguration, observe: maaendObserve,
  diagnostics: config => maaDataDiagnostics(config, 'maaend'),
  fields: ['executionTaskId'], structured: { dependencies: null, projection: null, retryPrerequisites: null },
  retryNotExecuted: true,
  unavailable(phase, error) {
    if (error.message !== 'maaend_auto_start_instance_required' || !['discover', 'configuration'].includes(phase)) return;
    const diagnostics = [{ code: 'mxu_autostart_invalid', severity: 'blocking', resourceId: 'main' }];
    return phase === 'discover' ? { tasks: [], diagnostics } : { configPatches: [], diagnostics };
  }
});
