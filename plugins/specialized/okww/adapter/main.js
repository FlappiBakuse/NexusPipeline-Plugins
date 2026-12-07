'use strict';

globalThis.nexusTaskAdapter = defineTaskAdapter('okww', {
  read: okwwRead, tasks: okwwTasks, configuration: okwwConfiguration, observe: okwwObserve,
  structured: { dependencies: null, nativeResumeScope: [] },
  retry(input, _config, tasks) {
    const observations = retryObservations(input, tasks, 'okww_observation_identity_unbound');
    const daily = 'okww:daily';
    return observations.some(row => row.taskId === daily && row.state === 'failed') &&
      !observations.some(row => row.state === 'partial') && tasks.find(task => task.taskId === daily)?.retrySafety === 'safe' ? [daily] : [];
  }
});
