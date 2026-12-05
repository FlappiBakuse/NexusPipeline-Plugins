export type Observation = 'checking' | 'waiting' | 'offline' | 'permission';

const delays = [0, 250, 1000, 3000];

export function observeOperation(signal: AbortSignal, pending: () => boolean,
  read: (signal: AbortSignal) => Promise<void>, present: (state: Observation) => void) {
  let visible = false;
  let timer: ReturnType<typeof setTimeout> | undefined;
  let active: AbortController | undefined;
  let attempt = 0;
  let lastRead = 0;
  let permission = false;
  let disconnected = false;
  let state: Observation | undefined;

  function show(next: Observation) {
    if (state === next) return;
    state = next;
    present(next);
  }

  function available() {
    return visible && !document.hidden && !signal.aborted && pending() && navigator.onLine;
  }

  function pause() {
    clearTimeout(timer);
    timer = undefined;
    active?.abort();
  }

  function schedule(wake: boolean) {
    if (!available()) {
      pause();
      if (visible && pending() && !navigator.onLine) show('offline');
      return;
    }
    if (active || permission) return;
    if (timer !== undefined && !wake) return;
    clearTimeout(timer);
    const delay = wake ? Math.max(0, lastRead + 250 - Date.now()) : delays[attempt] ?? 30_000;
    if (attempt === 0) show('checking');
    timer = setTimeout(() => { timer = undefined; void observe(); }, delay);
  }

  async function observe() {
    if (!available()) return;
    const controller = active = new AbortController();
    const reading = AbortSignal.any([signal, controller.signal, AbortSignal.timeout(5000)]);
    lastRead = Date.now();
    try {
      await read(reading);
      disconnected = false;
    } catch (error) {
      if (!controller.signal.aborted && !signal.aborted) {
        const status = (error as { status?: number } | null)?.status;
        permission = status === 401 || status === 403;
        disconnected = status === 0;
      }
    } finally {
      active = undefined;
      if (!controller.signal.aborted && available()) {
        attempt++;
        if (permission) show('permission');
        else if (attempt >= delays.length) show(disconnected ? 'offline' : 'waiting');
      }
      schedule(false);
    }
  }

  function resume() {
    attempt = 0;
    permission = false;
    disconnected = false;
    if (!pending()) state = undefined;
    schedule(true);
  }

  window.addEventListener('online', resume, { signal });
  window.addEventListener('offline', () => schedule(false), { signal });
  document.addEventListener('visibilitychange', resume, { signal });
  signal.addEventListener('abort', pause, { once: true });
  return {
    setVisible(value: boolean) { visible = value; resume(); },
    resume,
    wake() { permission = false; schedule(true); }
  };
}
