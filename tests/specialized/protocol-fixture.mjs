import { createHash } from 'node:crypto';

export const runIdentity = { runId: '582d6b9e-afbe-4aa3-860e-dd208e1915de',
  attemptId: '05fe2eaf-95a7-49e1-a631-e7abdf73adfa', planDigest: 'a'.repeat(64) };

export function request(extensionId, phase, resources, extras = {}, operationId = '009ca3c5-6b90-40e2-a981-53a33ab5c43f') {
  return { format: 'nexus.task.adapter', version: 1, direction: 'request', extensionId, phase, operationId, resources,
    ...(['observe', 'retry'].includes(phase) ? runIdentity : {}), ...extras };
}

export function resource(document, resourceId = 'main', revision = 7) {
  const content = typeof document === 'string' ? document : JSON.stringify(document);
  return { resourceId, revision, content, sha256: createHash('sha256').update(content).digest('hex') };
}

export function patch(input, edits, resourceId = 'main') {
  const { sha256, revision } = input.resources.find(item => item.resourceId === resourceId);
  return { format: 'nexus.config.patch', version: 1, operationId: input.operationId, resourceId,
    sourceSha256: sha256, expectedRevision: revision, edits };
}

export function vectors(sourceFiles) {
  const rows = [];
  const add = (name, input, expect, error, sources = sourceFiles) =>
    rows.push({ name, input, ...(sources === undefined ? {} : { sourceFiles: sources }), expect, ...(error ? { error } : {}) });
  return { rows, add };
}

export const events = (lines, first = 1, epoch = 0, sourceId = 'file:0') =>
  lines.map((text, index) => ({ sourceId, epoch, sequence: first + index, text }));

export const okEvents = defaultOwner => (lines, { first = 1, epoch = 0, sourceId = 'file:0',
  thread = 'TaskExecutor', owner = defaultOwner } = {}) => events(lines.map(line =>
  `2026-10-25 12:00:00,123 ${line.level ?? 'INFO'} ${line.thread ?? thread} ${line.owner ?? owner}:${line.text ?? line}`), first, epoch, sourceId);
