import {
  contractFingerprint,
  sdkVersion,
  type FrontendExtension,
  type FrontendTransport,
  type ExtensionSurface
} from '@nexuspipeline/extension-sdk';
import { SettingsWrites } from '../../../frontend-ui/src/settings-writes.js';
import { boundedImage } from '../../../frontend-ui/src/image-bound.js';
import { createPanel } from '../../../frontend-ui/src/elements.js';
import { localize, type Translate } from '../../../frontend-ui/src/localize.js';
import type { PluginModal } from '../../../frontend-ui/src/elements.js';
import { transportPorts, type ActivityFeed, type ActivityPorts, type ActivityState } from './ports.js';
import { createCarousel } from './carousel-view.js';
import { openActivityDetails } from './activity-details.js';
import { activityDetailReads, type ActivityDetailReads } from './activity-detail-reads.js';
import { openActivitySettings, type ActivitySettingsDraft } from './activity-settings.js';
import { english } from './messages.js';
import '../../../frontend-ui/src/style.css';
import './style.css';

async function mountCarousel(surface: ExtensionSurface, t: Translate, locale: string, covers: ReadonlyMap<string, Blob>, ports?: ActivityPorts, prepared?: ActivityState, commands?: SettingsWrites<ActivityState>) {
  const panel = createPanel(surface, '游戏活动', t);
  panel.card.classList.add('activity-panel');
  if (!ports) {
    panel.say('活动服务尚未接入', false);
    return panel.cleanup;
  }
  let state: ActivityState | undefined,
    active = 0,
    hovered = false,
    focused = false;
  let paused = false,
    expanded = false,
    visible = surface.visible,
    refreshing = false;
  let details: ReturnType<typeof openActivityDetails> | undefined, settings: ReturnType<typeof openActivitySettings> | undefined;
  const tray = surface.drafts.retain<{ restored?: ActivitySettingsDraft; capture?: () => ActivitySettingsDraft | undefined }>(
    'tray:ordinary', () => ({}));
  tray.capture = () => settings?.capture() ?? tray.restored;
  const stopGuard = surface.drafts.guardCancel(() => !commands?.busy && !commands?.unknown);
  let preview: ActivityDetailReads | undefined;
  let serverNow = Date.now(),
    origin = performance.now(),
    nextSlideAt = performance.now();
  let rotation: ReturnType<typeof setTimeout> | undefined;
  const reducedMotion = matchMedia('(prefers-reduced-motion: reduce)');
  const now = () => serverNow + performance.now() - origin;
  const feeds = (): ActivityFeed[] =>
    [...(state?.feeds ?? [])]
      .filter((feed) => state?.selectedFeedIds.includes(feed.id) && feed.enabled)
      .sort((a, b) => (state?.gameOrder?.indexOf(a.game) ?? -1) - (state?.gameOrder?.indexOf(b.game) ?? -1));
  const reset = () => {
    nextSlideAt = performance.now() + (state?.rotationSeconds ?? 30) * 1000;
    scheduleRotation();
  };
  function canRotate() {
    return state && state.rotationSeconds >= 0 && visible && !document.hidden && !paused &&
      !details && !settings && !reducedMotion.matches && !(hovered && state.pauseOnHover) &&
      !(focused && state.pauseOnInteraction) && feeds().length > 1;
  }
  function scheduleRotation() {
    clearTimeout(rotation);
    rotation = undefined;
    if (!canRotate()) return;
    rotation = setTimeout(() => {
      rotation = undefined;
      if (!canRotate()) return;
      if (performance.now() < nextSlideAt) scheduleRotation();
      else select(active + 1);
    }, Math.max(1, Math.ceil(nextSlideAt - performance.now())));
  }
  const clearPreview = () => { preview?.dispose(); preview = undefined; };
  function detailReads(feed: ActivityFeed, revision: number): ActivityDetailReads {
    if (preview?.feedId === feed.id && preview.revision === revision) return preview;
    clearPreview();
    return preview = activityDetailReads(ports!, feed, revision, panel.signal);
  }
  function prepareDetails(intent: boolean, target?: ActivityFeed): void {
    const feed = feeds()[active];
    if (!state || !feed || !visible || document.hidden || details || settings) { clearPreview(); return; }
    if (!target || target.id === feed.id) detailReads(feed, state.revision).warm(now(), intent);
  }
  const select = (index: number) => {
    const size = feeds().length;
    active = size ? (index + size) % size : 0;
    view.select(active);
    reset();
    prepareDetails(false);
  };
  const showDetails = (feed: ActivityFeed) => {
    if (details || settings || !state || feeds()[active]?.id !== feed.id) return;
    const owned = detailReads(feed, state.revision);
    preview = undefined;
    details = openActivityDetails(panel, owned, feed, state, locale, now(), () => {
      details = undefined;
      reset();
      prepareDetails(false);
    });
    scheduleRotation();
  };
  const showSettings = () => {
    if (settings || details || !state) return;
    clearPreview();
    settings = openActivitySettings(panel, state, locale, commands!, update, () => {
      settings = undefined;
      reset();
      prepareDetails(false);
    }, tray.restored, visible && !document.hidden);
    delete tray.restored;
    scheduleRotation();
  };
  const view = createCarousel(panel, surface, ports, locale, now, {
    select,
    details: showDetails,
    detailIntent: feed => prepareDetails(true, feed),
    settings: showSettings,
    refresh: () => {
      if (refreshing) return;
      refreshing = true;
      view.refreshing(true);
      void panel.run(async () => {
        try {
          update(await ports.refreshAll(panel.signal));
          view.retryCovers();
        } finally {
          refreshing = false;
          if (state) view.status(state);
          else view.refreshing(false);
        }
      });
    },
    pause: () => {
      paused = !paused;
      view.appearance(expanded, paused);
      reset();
    },
    expand: () => {
      expanded = !expanded;
      view.appearance(expanded, paused);
    }
  }, covers);
  function update(next: ActivityState): void {
    if (!panel.alive() || (state && next.revision < state.revision)) return;
    const selected = feeds()[active]?.id,
      changed = !state || next.revision !== state.revision;
    state = next;
    commands?.observe(next);
    const parsed = next.serverNowUtc ? Date.parse(next.serverNowUtc) : NaN;
    serverNow = Number.isFinite(parsed) ? parsed : Date.now();
    origin = performance.now();
    if (changed) {
      const index = feeds().findIndex((feed) => feed.id === selected);
      active = Math.max(0, index);
      view.render(next, feeds(), active);
      view.appearance(expanded, paused);
      if (details) {
        const opened = feeds().find(feed => feed.id === details?.feedId);
        details.replace(opened ? activityDetailReads(ports!, opened, next.revision, panel.signal) : undefined, now());
      }
      reset();
    }
    scheduleCountdown();
    prepareDetails(false);
    view.status(next);
    const refresh = next.refreshStatus ?? next.refreshOperation?.status;
    const failure =
      refresh === 'partial' ? '部分失败，保留原数据' : refresh === 'failed' ? '刷新失败，保留原数据' : '';
    panel.status.setAttribute('role', failure ? 'alert' : 'status');
    panel.say(failure, !!failure);
  }
  let countdown: ReturnType<typeof setTimeout> | undefined;
  function scheduleCountdown(): void {
    clearTimeout(countdown);
    if (!visible || document.hidden) return;
    view.tick();
    const current = now();
    const remaining = feeds().map(feed => Date.parse(feed.overview.end?.instantUtc ?? '') - current)
      .filter(time => time > 0);
    if (remaining.length) countdown = setTimeout(scheduleCountdown, Math.ceil(Math.min(1000, ...remaining)));
  }
  let unsubscribe: (() => void) | undefined;
  let reading: AbortController | undefined;
  reducedMotion.addEventListener('change', reset, { signal: panel.signal });
  panel.card.addEventListener(
    'pointerenter',
    () => {
      hovered = true;
      if (state?.pauseOnHover) reset();
    },
    { signal: panel.signal }
  );
  panel.card.addEventListener(
    'pointerleave',
    () => {
      hovered = false;
      if (state?.pauseOnHover) reset();
    },
    { signal: panel.signal }
  );
  panel.card.addEventListener(
    'focusin',
    () => {
      focused = true;
      if (state?.pauseOnInteraction) reset();
    },
    { signal: panel.signal }
  );
  panel.card.addEventListener(
    'focusout',
    (event) => {
      focused = panel.card.contains(event.relatedTarget as Node | null);
      if (state?.pauseOnInteraction) reset();
    },
    { signal: panel.signal }
  );
  const stopDisplay = () => {
    clearTimeout(rotation); rotation = undefined;
    clearTimeout(countdown); countdown = undefined;
    unsubscribe?.(); unsubscribe = undefined;
    reading?.abort(); reading = undefined;
  };
  const initial = commands?.snapshot ?? prepared;
  let initialSnapshot = !!initial;
  const stopCommands = commands?.listen(() => update(commands.snapshot));
  const syncDisplay = () => {
    const shown = visible && !document.hidden;
    view.setVisible(shown);
    details?.setVisible(shown);
    settings?.setVisible(shown);
    reset();
    if (!shown) { clearPreview(); stopDisplay(); return; }
    if (unsubscribe) return;
    const owner = new AbortController(); reading = owner;
    unsubscribe = ports.subscribe(update, () => {
      if (!panel.alive() || owner.signal.aborted || reading !== owner) return;
      panel.status.setAttribute('role', 'alert');
      panel.say('刷新失败，保留原数据', true);
    });
    scheduleCountdown();
    if (initialSnapshot) { initialSnapshot = false; prepareDetails(false); return; }
    void panel.run(async () => {
      const next = await ports.readState(AbortSignal.any([panel.signal, owner.signal]));
      if (!owner.signal.aborted && reading === owner) update(next);
    });
  };
  const visibility = surface.onVisibilityChanged((value) => { visible = value; syncDisplay(); });
  document.addEventListener('visibilitychange', syncDisplay, { signal: panel.signal });
  if (initial) update(initial);
  await view.ready();
  if (!panel.alive()) { stopGuard(); view.dispose(); panel.cleanup(); return; }
  if (tray.restored) showSettings();
  syncDisplay();
  return () => {
    stopGuard();
    delete tray.capture;
    stopDisplay();
    stopCommands?.();
    visibility();
    clearPreview();
    details?.dispose();
    settings?.dispose();
    view.dispose();
    panel.cleanup();
  };
}

export function createExtension(ports?: ActivityPorts): FrontendExtension {
  return {
    extensionId: 'game-activities',
    sdkVersion,
    contractFingerprint,
    async activate(context) {
      const state = ports ? await ports.readState(context.scope.signal) : undefined;
      const commands = state && ports ? new SettingsWrites(state, { signal: context.scope.signal,
        read: () => ports.readState(context.scope.signal),
        write: (value, before, id) => ports.saveSettings({ ...value, settingsRevision: before.settingsRevision }, context.scope.signal, id),
        inspect: id => ports.readSettingsResult?.(id, context.scope.signal) ?? Promise.resolve(false)
      }) : undefined;
      const covers = new Map<string, Blob>();
      const pending = state?.feeds.filter(feed => state.selectedFeedIds.includes(feed.id) && feed.overview.coverId) ?? [];
      let next = 0;
      await Promise.all(Array.from({ length: Math.min(4, pending.length) }, async () => {
        while (next < pending.length && !context.scope.signal.aborted) {
          const id = pending[next++]!.overview.coverId!;
          if (!ports?.readCachedCover) continue;
          try { covers.set(id, await boundedImage(await ports.readCachedCover(id, context.scope.signal), 8 * 1024 * 1024)); }
          catch (error) { if (context.scope.signal.aborted) throw error; }
        }
      }));
      context.scope.signal.throwIfAborted();
      await context.scope.own(() => covers.clear());
      context.registerSurface({
        id: 'game-activities.carousel',
        target: 'overview.cards',
        dashboard: { key: 'game-activities', get title() { return localize(context, english)('游戏活动'); },
          get description() { return localize(context, english)('查看订阅游戏的版本与活动。'); }, defaultVisible: true, order: -100 },
        mount: (surface) => mountCarousel(surface, localize(context, english), context.locale, covers, ports, state, commands)
      });
    }
  };
}
export function createFrontend(transport: FrontendTransport): FrontendExtension {
  return createExtension(transportPorts(transport));
}
export default createExtension();
