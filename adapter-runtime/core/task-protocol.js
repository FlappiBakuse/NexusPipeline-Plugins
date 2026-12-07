'use strict';

function adapterResponse(input, extensionId) {
  if (input?.format !== 'nexus.task.adapter' || input.version !== 1 || input.direction !== 'request' ||
      input.extensionId !== extensionId || !['discover', 'configuration', 'observe', 'retry'].includes(input.phase))
    throw new Error(extensionId + '_adapter_contract_unsupported');
  const response = { format: input.format, version: 1, direction: 'response', phase: input.phase,
    extensionId, operationId: input.operationId };
  for (const key of ['runId', 'attemptId', 'planDigest']) if (input[key] !== undefined) response[key] = input[key];
  return response;
}

function requireRetryIdentity(input, extensionId) {
  if (typeof input.idempotencyKey !== 'string' || !input.idempotencyKey)
    throw new Error(extensionId + '_retry_identity_required');
}

function retryObservations(input, tasks, errorCode) {
  const observations = input.observations ?? [];
  const taskIds = new Set(tasks.map(task => task.taskId));
  if (!Array.isArray(observations) || new Set(observations.map(item => item.taskId)).size !== observations.length ||
      observations.some(item => !taskIds.has(item.taskId))) throw new Error(errorCode);
  return observations;
}

function configPatch(input, resource, edits) {
  return { format: 'nexus.config.patch', version: 1, operationId: input.operationId,
    resourceId: resource.resourceId, sourceSha256: resource.sha256, expectedRevision: resource.revision, edits };
}

function matchesConfigPatch(input, resource, patch, maximumEdits) {
  return resource && patch?.format === 'nexus.config.patch' && patch.version === 1 && patch.operationId === input.operationId &&
    patch.resourceId === resource.resourceId && Number.isSafeInteger(resource.revision) && resource.revision > 0 &&
    patch.expectedRevision === resource.revision && patch.sourceSha256 === resource.sha256 &&
    Array.isArray(patch.edits) && patch.edits.length > 0 && patch.edits.length <= maximumEdits;
}

function visitConfigPatches(input, id, maximum, visit, options = {}) {
  const patches = input.configurationIntents ?? [];
  if (!Array.isArray(patches) || patches.length > maximum ||
      options.duplicateError && new Set(patches.map(item => item.resourceId)).size !== patches.length)
    throw new Error(id + '_configuration_' + (options.duplicateError ?? 'intent_identity'));
  const seen = new Set();
  for (const patch of patches) {
    const resource = options.resource ?? input.resources.find(item => item.resourceId === patch.resourceId);
    if (!matchesConfigPatch(input, resource, patch, options.maximumEdits ?? 256) || seen.has(patch.resourceId))
      throw new Error(id + '_configuration_intent_unbound');
    seen.add(patch.resourceId);
    visit(patch, resource);
  }
  return patches;
}

function visitConfigEdits(patch, id, allowed, visit, stepKey = step => step) {
  const seen = [];
  for (const edit of patch.edits) {
    if (!allowed(edit.selector, edit.value)) throw new Error(id + '_configuration_edit_not_supported');
    const path = edit.selector.map(step => stepKey(step));
    if (seen.some(other => other.slice(0, path.length).every((step, index) => step === path[index])))
      throw new Error(id + '_configuration_edit_not_supported');
    visit(edit);
    seen.push(path);
  }
}

function resolveConfigSelector(value, selector, id) {
  for (const step of selector) {
    if (typeof step === 'string' || Number.isInteger(step)) {
      if (value == null || !Object.prototype.hasOwnProperty.call(value, step)) throw new Error(id + '_selector_missing');
      value = value[step];
    } else if (Array.isArray(value) && step?.match && typeof step.match === 'object' && !Array.isArray(step.match)) {
      const matches = value.filter(item => item?.[step.match.property] === step.match.value);
      if (matches.length !== 1) throw new Error(id + '_selector_ambiguous');
      value = matches[0];
    } else throw new Error(id + '_selector_invalid');
  }
  return value;
}

function requireFrozenTasks(input, tasks, extensionId, extraFields, structuredFields) {
  const fields = ['taskId', 'title', 'isSelected', 'isEnabled', 'retrySafety', 'workflowRole', ...extraFields];
  if (!Array.isArray(input.tasks) || input.tasks.length !== tasks.length || input.tasks.some((task, index) => {
    const expected = tasks[index];
    return fields.some(key => task[key] !== expected[key]) || !nexusTitleEquals(task.titleLocales, expected.titleLocales) ||
      Object.entries(structuredFields).some(([key, absent]) =>
        JSON.stringify(task[key] ?? absent) !== JSON.stringify(expected[key] ?? absent));
  })) throw new Error(extensionId + '_frozen_tasks_changed');
}

function taskProjection(resource, selector) {
  return { resourceId: resource.resourceId, relativePath: resource.relativePath ?? '', selector };
}

function isLogEvent(event, sourceId, extensionId) {
  if (event.sourceId !== sourceId) return false;
  if (!Number.isSafeInteger(event.sequence) || event.sequence < 1 || typeof event.text !== 'string')
    throw new Error(extensionId + '_log_event_invalid');
  return true;
}

function okScriptLog(text) {
  const match = /^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2},\d{3} (DEBUG|INFO|WARNING|ERROR|CRITICAL) (\S+) ([A-Za-z_][A-Za-z_0-9]*):(.*)$/.exec(text);
  return match ? { level: match[1], thread: match[2], owner: match[3], message: match[4] } : null;
}

function defineTaskAdapter(id, rules) {
  return input => {
    const response = adapterResponse(input, id);
    const early = rules.beforeRead?.(input);
    if (early) return { ...response, ...early };
    let config;
    try { config = rules.read(input); }
    catch (error) {
      const recovery = rules.unavailable?.(input.phase, error);
      if (recovery) return { ...response, ...recovery };
      throw error;
    }
    const tasks = rules.tasks(config);
    if (input.phase === 'discover') return { ...response, tasks,
      diagnostics: rules.diagnostics ? rules.diagnostics(config) : rules.configuration(input, config).diagnostics };
    if (input.phase === 'configuration') return { ...response, ...rules.configuration(input, config) };

    if (rules.frozen) rules.frozen(input, tasks);
    else requireFrozenTasks(input, tasks, id, rules.fields ?? [], rules.structured);
    if (input.phase === 'observe') return { ...response, ...rules.observe(input, config, tasks) };

    requireRetryIdentity(input, id);
    const selectedTaskIds = rules.retry ? rules.retry(input, config, tasks) : retrySelectedTasks(tasks,
      retryObservations(input, tasks, rules.observationError ?? id + '_observation_identity_unbound'), rules);
    return { ...response, selectedTaskIds, idempotencyKey: input.idempotencyKey };
  };
}

function retrySelectedTasks(tasks, observations, rules) {
  const byId = new Map(observations.map(row => [row.taskId, row]));
  const failed = observations.some(row => row.state === 'failed');
  return tasks.filter(task => {
    if (!task.isSelected || !task.isEnabled || task.retrySafety !== 'safe' ||
        (!rules.anyRole && task.workflowRole !== 'business')) return false;
    const row = byId.get(task.taskId);
    if (!row || rules.acceptRetry && !rules.acceptRetry(task, row, tasks, observations)) return false;
    return row.state === 'failed' || rules.retryNotExecuted && failed && row.state === 'unknown' && row.completionKind === 'notExecuted';
  }).map(task => task.taskId);
}
