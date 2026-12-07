'use strict';

globalThis.nexusTaskAdapter = defineTaskAdapter('march7th', {
  read: march7thRead, tasks: march7thTasks, configuration: march7thConfiguration, observe: march7thObserve,
  structured: { dependencies: null, projection: null, retryPrerequisites: [] },
  acceptRetry: (task, _row, tasks) => !tasks.some(child => child.isSelected && child.dependencies.includes(task.taskId))
});
