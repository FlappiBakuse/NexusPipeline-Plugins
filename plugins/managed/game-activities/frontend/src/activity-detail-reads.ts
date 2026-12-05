import { boundedImage } from '../../../frontend-ui/src/image-bound.js';
import type { ActivityEvent, ActivityFeed, ActivityPorts } from './ports.js';
import { phase } from './time-view.js';

export const activityGroups = [
  ['进行中', 'ongoing'], ['即将开始', 'upcoming'], ['时间待核验', 'unknown'], ['已结束', 'ended']
] as const;

export function firstActivityEvents(feed: ActivityFeed, now: number): ActivityEvent[] {
  const ready: ActivityEvent[] = [];
  for (const [, group] of activityGroups) {
    if (group === 'ended') break;
    for (const event of feed.events) {
      if (phase(event, now) !== group) continue;
      ready.push(event);
      if (ready.length === 2) return ready;
    }
  }
  return ready;
}

export function activityDetailReads(ports: ActivityPorts, feed: ActivityFeed, revision: number, scope: AbortSignal) {
  const owner = new AbortController();
  const signal = AbortSignal.any([scope, owner.signal]);
  let detail: Promise<ActivityFeed> | undefined;
  let local: { id: string; blob: Promise<Blob | undefined> } | undefined;
  const priority = new Map<string, Promise<Blob>>();

  function read(): Promise<ActivityFeed> {
    return detail ??= (async () => {
      signal.throwIfAborted();
      if (!ports.readFeed) return feed;
      const result = await ports.readFeed(feed.id, signal);
      signal.throwIfAborted();
      if (result.feed.id !== feed.id || result.revision < revision) throw new Error('activity_feed_identity_invalid');
      return result.feed;
    })().catch(error => { detail = undefined; throw error; });
  }

  function image(id: string, eager: boolean): Promise<Blob> {
    const pending = priority.get(id);
    if (pending) return pending;
    const result = (async () => {
      const prepared = local;
      const cached = prepared?.id === id ? await prepared.blob : undefined;
      signal.throwIfAborted();
      if (cached) return cached;
      const candidate = await ports.readCover(id, signal);
      signal.throwIfAborted();
      const blob = await boundedImage(candidate, 8 * 1024 * 1024);
      signal.throwIfAborted();
      return blob;
    })();
    if (eager && priority.size < 2) {
      priority.set(id, result);
      void result.catch(() => { if (priority.get(id) === result) priority.delete(id); });
    }
    return result;
  }

  function warm(now: number, intent: boolean): void {
    void read().then(async result => {
      signal.throwIfAborted();
      const id = firstActivityEvents(result, now).find(event => event.coverId)?.coverId;
      if (!id) return;
      if (!local && ports.readCachedCover) {
        local = { id, blob: ports.readCachedCover(id, signal).then(blob => {
          signal.throwIfAborted();
          return boundedImage(blob, 8 * 1024 * 1024);
        }).catch(() => undefined) };
      }
      if (intent) await image(id, true);
    }).catch(() => {});
  }

  return { feedId: feed.id, revision, signal, read, image, warm,
    restart: () => activityDetailReads(ports, feed, revision, scope),
    dispose: () => { owner.abort(); priority.clear(); detail = undefined; local = undefined; } };
}

export type ActivityDetailReads = ReturnType<typeof activityDetailReads>;
