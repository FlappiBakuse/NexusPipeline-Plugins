'use strict';

function maaObservationTasks(input, tasks, prefix) {
  if (input.selectedTaskIds === undefined) return tasks;
  const ids = input.selectedTaskIds;
  if (!Array.isArray(ids)) throw new Error(prefix + '_observation_selection_unbound');
  const selected = new Set(ids);
  const eligible = new Set(tasks.filter(task => task.isSelected && task.isEnabled).map(task => task.taskId));
  if (selected.size !== ids.length || ids.some(id => !eligible.has(id)))
    throw new Error(prefix + '_observation_selection_unbound');
  return tasks.map(task => ({ ...task, isSelected: task.isSelected && selected.has(task.taskId) }));
}
