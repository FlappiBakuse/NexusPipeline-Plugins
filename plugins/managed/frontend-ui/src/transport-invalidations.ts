import type { FrontendTransport } from '@nexuspipeline/extension-sdk';

interface Subscriber {
  refresh: () => void;
  pending: number;
  notices: number;
  replies: number;
}

export function transportInvalidations(transport: FrontendTransport) {
  const subscribers = new Set<Subscriber>();
  return {
    subscribe(refresh: () => void): () => void {
      const owner = { refresh, pending: 0, notices: 0, replies: 0 };
      const stop = transport.subscribe(() => {
        if (owner.pending) owner.notices++;
        else refresh();
      });
      subscribers.add(owner);
      return () => { subscribers.delete(owner); void stop(); };
    },
    async useReply<T>(command: () => Promise<T>): Promise<T> {
      const active = [...subscribers];
      for (const subscriber of active) subscriber.pending++;
      let succeeded = false;
      try {
        const reply = await command();
        succeeded = true;
        return reply;
      } finally {
        for (const subscriber of active) {
          if (!subscribers.has(subscriber)) continue;
          // InstalledTransport sends one synchronous notice before resolving a successful write.
          if (succeeded) subscriber.replies++;
          if (--subscriber.pending) continue;
          const changed = subscriber.notices > subscriber.replies;
          subscriber.notices = subscriber.replies = 0;
          if (changed) subscriber.refresh();
        }
      }
    }
  };
}

export function createIdentity(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 15) | 64;
  bytes[8] = (bytes[8] & 63) | 128;
  const hex = [...bytes].map(value => value.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

export function subscribeState<T>(
  subscribe: (refresh: () => void) => () => void,
  read: (signal: AbortSignal) => Promise<T>,
  receive: (value: T) => void,
  failed: () => void
): () => void {
  const scope = new AbortController();
  let pending = false, changed = false, stale = false;
  const refresh = async () => {
    changed = true;
    if (pending) return;
    pending = true;
    while (changed && !scope.signal.aborted) {
      changed = false;
      try {
        const value = await read(scope.signal);
        if (scope.signal.aborted) break;
        receive(value);
        stale = false;
      } catch {
        if (!scope.signal.aborted && !stale) {
          stale = true;
          try { failed(); }
          catch { console.warn('plugin_state_failure_listener_failed'); }
        }
      }
    }
    pending = false;
  };
  const stop = subscribe(() => void refresh());
  return () => { scope.abort(); stop(); };
}
