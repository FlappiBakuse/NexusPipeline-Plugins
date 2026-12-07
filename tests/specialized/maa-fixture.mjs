import { events as logEvents, resource as fixtureResource } from './protocol-fixture.mjs';
export { patch as intent, request } from './protocol-fixture.mjs';

export const resource = (resourceId, document, relativePath = 'config.json') => ({
  ...fixtureResource(document, resourceId), relativePath
});
export const events = (texts, sourceId, prefix = '', first = 1) =>
  logEvents(texts.map(text => '[2026-10-25 12:00:00.000]' + prefix + text), first, 0, sourceId);
