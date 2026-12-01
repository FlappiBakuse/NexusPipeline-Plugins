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
