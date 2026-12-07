'use strict';

globalThis.nexusTaskAdapter = defineTaskAdapter('zzzonedragon', {
  read: zzzRead, tasks: zzzTasks, configuration: zzzConfiguration, observe: zzzObserve,
  structured: { dependencies: null, nativeResumeScope: [] }, anyRole: true,
  acceptRetry: (_task, _row, _tasks, observations) => !observations.some(row => row.state === 'partial')
});
