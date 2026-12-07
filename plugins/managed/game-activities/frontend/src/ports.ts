import type { FrontendTransport } from '@nexuspipeline/extension-sdk';
import { createIdentity, subscribeState, transportInvalidations } from '../../../frontend-ui/src/transport-invalidations.js';

export interface TimePoint {
  readonly instantUtc: string | null;
  readonly rawValue: string;
  readonly timeBasis: string;
  readonly sourceZone: string | null;
}

export interface ActivityEvent {
  readonly id: string;
  readonly title: string;
  readonly summary?: string;
  readonly startsAt?: string;
  readonly endsAt?: string;
  readonly coverId?: string;
  readonly link?: string;
  readonly kind?: string;
  readonly start?: TimePoint | null;
  readonly playEnd?: TimePoint | null;
}

export interface ActivityFeed {
  readonly id: string;
  readonly game: string;
  readonly server: string;
  readonly progressionId: string;
  readonly contentLocale: string;
  readonly enabled: boolean;
  readonly overview: {
    readonly title: string;
    readonly number?: string;
    readonly coverId?: string;
    readonly start?: TimePoint | null;
    readonly end?: TimePoint | null;
  };
  readonly refreshedAt?: string;
  readonly events: readonly ActivityEvent[];
  readonly cacheState?: 'fresh' | 'stale' | 'missing' | 'failed';
  readonly lastGoodAt?: string;
  readonly diagnostics?: readonly string[];
  readonly lastCheckedAt?: string;
  readonly nextCheckAt?: string;
}

export interface ActivityState {
  readonly revision: number;
  readonly settingsRevision?: number;
  readonly feeds: readonly ActivityFeed[];
  readonly selectedFeedIds: readonly string[];
  readonly rotationSeconds: number;
  readonly pauseOnHover: boolean;
  readonly pauseWhenHidden: boolean;
  readonly gameOrder?: readonly string[];
  readonly pauseOnInteraction?: boolean;
  readonly refreshStatus?: 'idle' | 'partial' | 'failed';
  readonly refreshing?: boolean;
  readonly refreshOperation?: {
    readonly status: 'queued' | 'running' | 'partial' | 'failed' | 'succeeded';
    readonly checkedFeedCount: number;
    readonly changedFeedCount: number;
    readonly failedFeedCount: number;
    readonly imageFailureCount: number;
  };
  readonly serverNowUtc?: string;
  readonly displayZone?: string;
  readonly progressionOptions?: Readonly<Record<string, readonly { value: string; label: string }[]>>;
  readonly progressions?: Readonly<Record<string, string>>;
}

export interface ActivityPorts {
  readState(signal: AbortSignal): Promise<ActivityState>;
  readFeed?(feedId: string, signal: AbortSignal): Promise<{ revision: number; feed: ActivityFeed }>;
  readCachedCover?(coverId: string, signal: AbortSignal): Promise<Blob>;
  readSettingsResult?(operationId: string, signal: AbortSignal): Promise<boolean>;
  saveSettings(state: ActivityState, signal: AbortSignal, operationId?: string): Promise<ActivityState>;
  refreshAll(signal: AbortSignal): Promise<ActivityState>;
  readCover(coverId: string, signal: AbortSignal): Promise<Blob>;
  subscribe(listener: (state: ActivityState) => void, readFailed: () => void): () => void;
}

export function transportPorts(transport: FrontendTransport): ActivityPorts {
  const invalidations = transportInvalidations(transport);
  const decode = (state: ActivityState): ActivityState =>
    ({ ...state, feeds: state.feeds.map(feed => ({ ...feed, events: feed.events ?? [] })) });
  const readImage = async (operation: string, id: string, signal: AbortSignal): Promise<Blob> => {
    const image = await transport.image(operation, id, signal);
    try { return image.blob.slice(0, image.blob.size, image.blob.type); }
    finally { image.release(); }
  };
  const readState = async (signal: AbortSignal): Promise<ActivityState> => {
    const value = await transport.invoke('read-state', {}, signal);
    signal.throwIfAborted(); return decode(value as ActivityState);
  };

  return {
    readState,
    async readSettingsResult(operationId, signal) {
      const result = await transport.invoke('read-settings-result', { operationId }, signal) as { operationId: string; committed: boolean };
      return result.committed;
    },
    async readFeed(feedId, signal) {
      const result = await transport.invoke('read-feed', { feedId }, signal) as { revision: number; feed: ActivityFeed };
      return { revision: result.revision, feed: { ...result.feed, events: result.feed.events ?? [] } };
    },
    readCachedCover: (id, signal) => readImage('read-cached-cover', id, signal),
    async saveSettings(state, signal, id?: string) {
      if (id === undefined) id = createIdentity();
      if (!Number.isSafeInteger(state.settingsRevision)) throw new Error('activity_settings_revision_required');
      const selected = state.selectedFeedIds.map((id) => {
        const feed = state.feeds.find((item) => item.id === id);
        if (!feed) throw new Error('activity_feed_unknown');
        return feed.game;
      });
      const result = await transport.invoke('save-settings', { expectedRevision: state.settingsRevision, settings: {
        formatVersion: 1, selectedGames: selected, gameOrder: state.gameOrder,
        progressions: state.progressions, rotationSeconds: state.rotationSeconds, pauseOnInteraction: true
      } }, signal, id);
      try { signal.throwIfAborted(); return decode(result as ActivityState); }
      catch (error) { throw Object.assign(error instanceof Error ? error : new Error('activity_save_outcome_unknown'), { uncertain: true }); }
    },
    refreshAll: signal => invalidations.useReply(async () => {
      const value = await transport.invoke('refresh-all', {}, signal, createIdentity());
      signal.throwIfAborted();
      return decode(value as ActivityState);
    }),
    readCover: (id, signal) => readImage('read-cover', id, signal),
    subscribe: (listener, readFailed) => subscribeState(invalidations.subscribe, readState, listener, readFailed)
  };
}
