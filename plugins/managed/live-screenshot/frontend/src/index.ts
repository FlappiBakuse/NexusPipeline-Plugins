import { bindLocale, localize, type Translate } from '../../../frontend-ui/src/localize.js';
import {
  contractFingerprint,
  sdkVersion,
  type FrontendExtension,
  type ExtensionSurface,
  type FrontendTransport,
  type UiElement,
  type SurfaceContext
} from '@nexuspipeline/extension-sdk';
import { createPanel } from '../../../frontend-ui/src/elements.js';
import '../../../frontend-ui/src/style.css';
import './style.css';

function mountPreview(surface: ExtensionSurface, t: Translate, locale: string, ports?: ScreenshotPorts) {
  const panel = createPanel(surface, '实时画面', t);
  panel.card.classList.add('screenshot-panel');
  panel.card.querySelector('h3')?.remove();
  panel.status.remove();
  const heading = document.createElement('div');
  heading.className = 'screenshot-heading';
  const title = document.createElement('strong');
  bindLocale(t, panel.signal, title, 'textContent', () => {
    title.textContent = t('实时画面');
  });
  const source = document.createElement('nexus-badge') as UiElement<'nexus-badge'>;
  bindLocale(t, panel.signal, source, 'label', () => {
    source.label = t('等待');
  });
  heading.append(title, source);
  const stage = document.createElement('div');
  stage.className = 'screenshot-stage';
  const message = document.createElement('span');
  bindLocale(t, panel.signal, message, 'textContent', () => {
    message.textContent = t('等待任务画面');
  });
  let image = document.createElement('img');
  image.className = 'screenshot-image';
  bindLocale(t, panel.signal, image, 'alt', () => {
    image.alt = t('当前游戏画面');
  });
  image.hidden = true;
  stage.append(image, message);
  const footer = document.createElement('div');
  footer.className = 'screenshot-footer';
  const updated = document.createElement('span'),
    frequency = document.createElement('span');
  bindLocale(t, panel.signal, frequency, 'textContent', () => {
    frequency.textContent = t('每 5 秒更新');
  });
  footer.append(updated, frequency);
  panel.body.append(heading, stage, footer);
  let visible = surface.visible && !document.hidden;
  let timer: ReturnType<typeof setInterval> | undefined;
  let request: AbortController | undefined;
  let displayed: PreviewImage | undefined;
  let releaseFrame: (() => void) | undefined;
  let serial = 0;
  const clearImage = () => {
    image.removeAttribute('src');
    image.hidden = true;
    displayed?.release();
    displayed = undefined;
    releaseFrame?.();
    releaseFrame = undefined;
  };
  const show = (frame: ScreenshotFrame, decoded?: PreviewImage) => {
    clearImage();
    bindLocale(t, panel.signal, source, 'label', () => {
      source.label = t(
        frame.source === 'emulator' ? '模拟器' : frame.source === 'pc_game' ? 'PC 游戏' : '等待'
      );
    });
    source.tone = frame.state === 'ready' && frame.blob ? 'success' : 'neutral';
    message.hidden = frame.state === 'ready' && !!frame.blob;
    bindLocale(t, panel.signal, updated, 'textContent', () => {
      updated.textContent = frame.capturedAt ? `${t('最近更新')} ${captureTime(frame.capturedAt, t.locale?.() ?? locale)}` : '';
    });
    if (frame.state === 'ready' && decoded) {
      releaseFrame = frame.release;
      displayed = decoded;
      decoded.element.className = image.className;
      decoded.element.alt = image.alt;
      image.replaceWith(decoded.element);
      image = decoded.element;
      image.hidden = false;
    } else {
      frame.release?.();
      bindLocale(t, panel.signal, message, 'textContent', () => {
        message.textContent = t(
          (
            {
              waiting_run: '等待任务画面',
              waiting_for_game: '正在等待游戏窗口…',
              window_not_ready: '正在等待游戏窗口…',
              emulator_not_ready: '正在等待模拟器画面…',
              unavailable: '暂时无法获取游戏窗口画面',
              ready: '暂时无法获取游戏窗口画面'
            } as const
          )[frame.state]
        );
      });
    }
  };
  const poll = async () => {
    if (!ports || !visible || request || !panel.alive()) return;
    const own = ++serial;
    const nextRequest = new AbortController();
    request = nextRequest;
    let acquired: ScreenshotFrame | undefined;
    let decoded: PreviewImage | undefined;
    try {
      const frame = await ports.readFrame(surface.context, nextRequest.signal);
      acquired = frame;
      if (!panel.alive() || !visible || own !== serial) return;
      if (frame.state === 'ready') {
        if (!frame.blob) throw new Error('media_preview_frame_missing');
        decoded = await decodePreview(frame.blob, nextRequest.signal);
      }
      if (panel.alive() && visible && own === serial) {
        show(frame, decoded); acquired = undefined; decoded = undefined;
      }
    } catch {
      if (panel.alive() && visible && own === serial && !nextRequest.signal.aborted) {
        clearImage();
        source.tone = 'neutral';
        message.hidden = false;
        bindLocale(t, panel.signal, message, 'textContent', () => {
          message.textContent = t('暂时无法获取游戏窗口画面');
        });
      }
    } finally {
      decoded?.release();
      acquired?.release?.();
      if (request === nextRequest) request = undefined;

    }
  };
  const syncVisibility = () => {
    const next = surface.visible && !document.hidden;
    if (next === visible && timer !== undefined) return;
    visible = next;
    if (timer !== undefined) clearInterval(timer);
    timer = undefined;
    serial += 1;
    request?.abort();
    if (!next) clearImage();
    else if (ports && panel.alive()) {
      // lint-allow: PERF_NO_FRONTEND_POLLING - capture has no frame push, and sampling stops when the card or document hides or unmounts
      timer = setInterval(() => { void poll(); }, 5000);
      void poll();
    }
  };
  const visibility = surface.onVisibilityChanged(syncVisibility);
  document.addEventListener('visibilitychange', syncVisibility, { signal: panel.signal });
  if (ports) syncVisibility();
  else bindLocale(t, panel.signal, message, 'textContent', () => {
    message.textContent = t('实时截图服务尚未接入');
  });
  return () => {
    serial += 1;
    if (timer !== undefined) clearInterval(timer);
    request?.abort();
    visibility();
    clearImage();
    panel.cleanup();
  };
}

export function createExtension(ports?: ScreenshotPorts): FrontendExtension {
  return {
    extensionId: 'live-screenshot',
    sdkVersion,
    contractFingerprint,
    activate(context) {
      context.registerSurface({
        id: 'live-screenshot.preview',
        target: 'execution.running.preview',
        mount: (surface) => mountPreview(surface, localize(context, english), context.locale ?? 'zh-CN', ports)
      });
    }
  };
}

function captureTime(value: string, locale: string): string {
  try {
    return new Intl.DateTimeFormat(locale, { timeStyle: 'short', hour12: false }).format(new Date(value));
  } catch {
    return value;
  }
}

export default createExtension();

export function createFrontend(transport: FrontendTransport): FrontendExtension {
  return createExtension({
    async readFrame(context, signal) {
      if (!context.runId || !context.attemptId) return { state: 'waiting_run' };
      const preview = await transport.preview(context, 'current-task', signal);
      return preview.state === 'ready' ? { ...preview.image, state: 'ready', capturedAt: preview.capturedAt } : preview;
    }
  });
}

interface PreviewImage {
  readonly element: HTMLImageElement;
  release(): void;
}

async function decodePreview(blob: Blob, signal: AbortSignal): Promise<PreviewImage> {
  signal.throwIfAborted();
  if (blob.type !== 'image/png' || blob.size < 33 || blob.size > 8 * 1024 * 1024)
    throw new Error('media_preview_format_invalid');
  const bytes = new Uint8Array(await blob.slice(0, 33).arrayBuffer());
  signal.throwIfAborted();
  const header = new DataView(bytes.buffer);
  if (header.getUint32(0) !== 0x89504e47 || header.getUint32(4) !== 0x0d0a1a0a ||
      header.getUint32(8) !== 13 || header.getUint32(12) !== 0x49484452)
    throw new Error('media_preview_format_invalid');
  const width = header.getUint32(16), height = header.getUint32(20);
  if (!width || width > 8192 || !height || height > 360)
    throw new Error('media_preview_dimensions_invalid');
  const element = document.createElement('img');
  const url = URL.createObjectURL(blob);
  let released = false;
  const release = () => {
    if (released) return;
    released = true;
    signal.removeEventListener('abort', release);
    element.removeAttribute('src');
    URL.revokeObjectURL(url);
  };
  signal.addEventListener('abort', release, { once: true });
  element.src = url;
  try {
    await element.decode();
    signal.throwIfAborted();
    if (element.naturalWidth !== width || element.naturalHeight !== height)
      throw new Error('media_preview_dimensions_invalid');
    return { element, release };
  } catch (error) { release(); throw error; }
}

interface ScreenshotFrame {
  readonly state:
    | 'waiting_run'
    | 'waiting_for_game'
    | 'window_not_ready'
    | 'emulator_not_ready'
    | 'unavailable'
    | 'ready';
  readonly blob?: Blob;
  readonly capturedAt?: string;
  readonly source?: 'pc_game' | 'emulator';
  readonly release?: () => void;
}

interface ScreenshotPorts {
  readFrame(context: SurfaceContext, signal: AbortSignal): Promise<ScreenshotFrame>;
}

const english: Readonly<Record<string, string>> = {
  实时画面: 'Live preview',
  当前游戏画面: 'Current game view',
  实时截图: 'Live screenshot',
  等待: 'Waiting',
  等待任务画面: 'Waiting for a run image',
  当前运行截图: 'Current run screenshot',
  '每 5 秒更新': 'Updates every 5 seconds',
  模拟器: 'Emulator',
  'PC 游戏': 'PC game',
  截图已就绪: 'Screenshot ready',
  最近更新: 'Last updated',
  '正在等待游戏窗口…': 'Waiting for game window…',
  '正在等待模拟器画面…': 'Waiting for emulator image…',
  暂时无法获取游戏窗口画面: 'Game window image is temporarily unavailable',
  截图暂时不可用: 'Screenshot temporarily unavailable',
  实时截图服务尚未接入: 'Live screenshot service is not connected'
};
