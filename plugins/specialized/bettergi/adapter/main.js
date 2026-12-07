'use strict';

globalThis.nexusTaskAdapter = defineTaskAdapter('bettergi', {
  read: readConfiguration, tasks: discoverTasks, configuration: bgiConfiguration, frozen: assertFrozenTasks, retry: retryTasks,
  observe(input, config, tasks) {
    const result = observeTasks(input, tasks);
    if (!config.named) for (const item of result.observations) {
      if (item.state === 'unknown' && ['bettergi_task_terminal_missing', 'adapter_task_missing_terminal'].includes(item.reasonCode) &&
          !BGI_BUILTINS.includes(tasks.find(task => task.taskId === item.taskId).title)) item.reasonCode = 'adapter_task_opaque';
    }
    return result;
  }
});
