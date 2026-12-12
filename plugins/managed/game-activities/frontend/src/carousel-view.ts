import { bindLocale } from '../../../frontend-ui/src/localize.js';
import type { ExtensionSurface } from '@nexuspipeline/extension-sdk';
import type { Panel } from '../../../frontend-ui/src/elements.js';
import { boundedImage, loadedImages } from '../../../frontend-ui/src/image-bound.js';
import type { ActivityFeed, ActivityPorts, ActivityState } from './ports.js';
import { formatTime, remaining } from './time-view.js';
import { gameName } from './messages.js';

export function createCarousel(
  panel: Panel,
  surface: ExtensionSurface,
  ports: ActivityPorts,
  locale: string,
  now: () => number,
  actions: {
    select: (index: number) => void;
    details: (feed: ActivityFeed) => void;
    detailIntent: (feed: ActivityFeed) => void;
    settings: () => void;
    refresh: () => void;
    pause: () => void;
  },
  prepared: ReadonlyMap<string, Blob>
) {
  const stage = document.createElement('div');
  stage.className = 'activity-carousel';
  stage.tabIndex = 0;
  stage.setAttribute('role', 'region');
  stage.setAttribute('aria-roledescription', 'carousel');
  bindLocale(panel.t, panel.signal, stage, 'aria-label', () => {
    stage.setAttribute('aria-label', panel.t('游戏活动轮播'));
  });
  const viewport = document.createElement('div');
  viewport.className = 'activity-viewport';
  const track = document.createElement('div');
  track.className = 'activity-track';
  viewport.append(track);
  const tools = document.createElement('div');
  tools.className = 'activity-tools';
  const indicators = document.createElement('div');
  indicators.className = 'activity-indicators';
  const owner = new AbortController();
  const signal = AbortSignal.any([panel.signal, owner.signal]);
  let contentOwner = new AbortController(),
    imageOwner = new AbortController();
  const urls = new Map<string, string>();
  const loading = new WeakMap<HTMLImageElement, AbortSignal>();
  let generation = 0,
    items: ActivityFeed[] = [],
    state: ActivityState | undefined,
    selected = 0;
  let visible = surface.visible,
    paused = false;
  const timings = new Map<string, HTMLElement>();
  const icon = (label: () => string, drawing: string, action: () => void) => {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'activity-tool';
    const updateLabel = () => {
      button.title = panel.t(label());
      button.setAttribute('aria-label', button.title);
    };
    bindLocale(panel.t, signal, button, 'aria-label', updateLabel);
    const content = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    content.setAttribute('viewBox', '0 0 24 24');
    content.setAttribute('fill', 'none');
    content.setAttribute('stroke', 'currentColor');
    content.setAttribute('stroke-width', '2');
    content.setAttribute('stroke-linecap', 'round');
    content.setAttribute('stroke-linejoin', 'round');
    content.setAttribute('aria-hidden', 'true');
    const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
    path.setAttribute('d', drawing);
    content.append(path);
    button.append(content);
    button.addEventListener(
      'click',
      () => {
        void panel.run(async () => action());
      },
      { signal }
    );
    tools.append(button);
    return { button, path, updateLabel };
  };
  const collapsedIcon = 'M3 8V3H8M3 3 10 10M16 21H21V16M21 21 14 14';
  const pauseIcon = 'M9 5v14M15 5v14';
  let size: 'compact' | 'wide' | 'tall' = 'compact';
  const canShare = () => getComputedStyle(stage).getPropertyValue('--nx-dashboard-compact').trim() === '1';
  const currentSize = () => size === 'compact' && !canShare() ? 'wide' : size;
  const { button: expandButton, path: resizePath, updateLabel: labelExpand } =
    icon(() => currentSize() === 'compact' ? '放大至整行' : size !== 'tall' ? '整行加高' :
      canShare() ? '缩为小卡片' : '恢复整行', collapsedIcon, resize);
  function syncSize() {
    const current = currentSize();
    if (stage.dataset.size === current && stage.dataset.share === String(canShare())) return;
    stage.dataset.size = current;
    stage.dataset.share = String(canShare());
    resizePath.setAttribute('d', current === 'tall' ? 'M3 10H10V3M10 10 3 3M21 14H14V21M14 14 21 21' :
      current === 'wide' ? 'M12 3v18m-5-13 5-5 5 5M7 16l5 5 5-5' : collapsedIcon);
    labelExpand();
  }
  function fullRow(value: boolean) {
    stage.dispatchEvent(new CustomEvent('nexus-dashboard-full-row', { bubbles: true, composed: true, detail: value }));
  }
  let motion: Animation | undefined;
  function resize() {
    const before = stage.getBoundingClientRect();
    motion?.cancel();
    const current = currentSize();
    size = current === 'compact' ? 'wide' : current === 'wide' ? 'tall' : 'compact';
    fullRow(size !== 'compact');
    syncSize();
    // Measure the new row after the dashboard has applied its grid spans, before paint.
    queueMicrotask(() => {
      if (signal.aborted || !before.width || matchMedia('(prefers-reduced-motion: reduce)').matches) return;
      const duration = getComputedStyle(stage).getPropertyValue('--nx-motion-duration-normal');
      if (duration && parseFloat(duration) === 0) return;
      const after = stage.getBoundingClientRect();
      if (!after.width) return;
      // Animate the crop box, never scale the artwork, text or controls.
      const frame = (rect: DOMRect) => ({
        width: rect.width + 'px', height: rect.height + 'px', minHeight: '0', zIndex: '1',
        transform: 'translateX(' + (rect.left - after.left) + 'px)'
      });
      motion = stage.animate([frame(before), frame(after)], { duration: 320, easing: 'cubic-bezier(.22,.8,.25,1)' });
    });
  }
  const { button: pauseButton, path: pausePath, updateLabel: labelPause } =
    icon(() => paused ? '继续轮播' : '暂停轮播', pauseIcon, actions.pause);
  const { button: refreshButton } = icon(() => '刷新', 'M20 9A8 8 0 1 0 20 15M20 4v5h-5', actions.refresh);
  const { button: settingsButton } = icon(() => '活动设置',
    'M4 7h16M4 17h16M9 4v6m6 4v6', actions.settings);
  const pageButton = (direction: 'previous' | 'next', label: string, offset: number) => {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'activity-' + direction;
    bindLocale(panel.t, signal, button, 'aria-label', () => button.setAttribute('aria-label', panel.t(label)));
    button.append(pageChevron(direction));
    button.addEventListener('click', () => actions.select(selected + offset), { signal });
    stage.append(button);
    return button;
  };
  const previous = pageButton('previous', '上一款游戏', -1);
  const next = pageButton('next', '下一款游戏', 1);
  stage.append(viewport, tools, indicators);
  panel.body.append(stage);
  syncSize();
  const observer = new ResizeObserver(syncSize);
  observer.observe(panel.body);
  for (const button of [expandButton, pauseButton, refreshButton]) button.hidden = true;
  settingsButton.disabled = true;
  previous.hidden = next.hidden = indicators.hidden = true;
  stage.setAttribute('aria-busy', 'true');
  stage.addEventListener(
    'keydown',
    (event) => {
      if (event.target !== stage || !['ArrowLeft', 'ArrowRight'].includes(event.key)) return;
      event.preventDefault();
      actions.select(selected + (event.key === 'ArrowLeft' ? -1 : 1));
    },
    { signal }
  );

  function select(index: number): void {
    selected = items.length ? (index + items.length) % items.length : 0;
    track.style.transform = `translateX(${-selected * 100}%)`;
    Array.from(track.children).forEach((element, position) => {
      (element as HTMLElement).inert = position !== selected;
      element.setAttribute('aria-hidden', String(position !== selected));
    });
    Array.from(indicators.children).forEach((element, position) => {
      element.setAttribute('aria-current', String(position === selected));
    });
  }

  function tick(): void {
    if (!state) return;
    for (const feed of items) {
      const timing = timings.get(feed.id);
      if (!timing) continue;
      const end = feed.overview.end;
      if (!timing.childElementCount) timing.append(document.createElement('span'),
        document.createElement('time'), document.createElement('strong'));
      const [label, date, left] = Array.from(timing.children) as HTMLElement[];
      label.textContent = panel.t('本期截止');
      date.textContent = formatTime(
        end,
        state.displayZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone,
        panel.t.locale?.() ?? locale,
        panel.t
      );
      left.textContent = remaining(end, now(), panel.t).replace(panel.t('距离结束') + ' ', '');
      timing.hidden = !end;
    }
  }

  async function loadCover(feed: ActivityFeed, image: HTMLImageElement, own: number): Promise<void> {
    if (!feed.overview.coverId || image.hasAttribute('src') || loading.get(image)?.aborted === false) return;
    const initial = prepared.get(feed.overview.coverId);
    if (initial && !urls.has(feed.overview.coverId)) urls.set(feed.overview.coverId, URL.createObjectURL(initial));
    const cached = urls.get(feed.overview.coverId);
    if (cached) { image.src = cached; image.hidden = false; return; }
    if (!visible) return;
    const active = AbortSignal.any([signal, imageOwner.signal]);
    loading.set(image, active);
    try {
      const candidate = await ports.readCover(
        feed.overview.coverId,
        active
      );
      if (!panel.alive() || own !== generation || !visible) return;
      const blob = await boundedImage(candidate, 8 * 1024 * 1024);
      if (!panel.alive() || own !== generation || !visible) return;
      const url = URL.createObjectURL(blob);
      urls.set(feed.overview.coverId, url);
      image.src = url;
      image.hidden = false;
    } catch {
      if (own === generation) image.hidden = true;
    } finally { if (loading.get(image) === active) loading.delete(image); }
  }

  function retryCovers(): void {
    for (const [index, feed] of items.entries()) {
      const image = track.children[index]?.querySelector('img');
      if (image) void loadCover(feed, image, generation);
    }
  }
  function release(retain: boolean): void {
    generation++;
    imageOwner.abort();
    imageOwner = new AbortController();
    const retained = new Set(retain ? items.map(feed => feed.overview.coverId) : []);
    for (const [id, url] of urls) if (!retained.has(id)) { URL.revokeObjectURL(url); urls.delete(id); }
  }

  function render(nextState: ActivityState, feeds: ActivityFeed[], index: number): void {
    state = nextState;
    items = feeds;
    release(true);
    timings.clear();
    track.replaceChildren();
    indicators.replaceChildren();
    contentOwner.abort();
    contentOwner = new AbortController();
    const contentSignal = AbortSignal.any([signal, contentOwner.signal]);
    const own = generation;
    for (const [position, feed] of feeds.entries()) {
      const slide = document.createElement('article');
      slide.className = 'activity-slide';
      const image = document.createElement('img');
      image.alt = feed.overview.title;
      image.className = 'activity-cover';
      image.hidden = true;
      slide.append(image);
      void loadCover(feed, image, own);
      const copy = document.createElement('div');
      copy.className = 'activity-copy';
      const meta = document.createElement('div');
      meta.className = 'activity-meta';
      const name = document.createElement('strong');
      bindLocale(panel.t, contentSignal, name, 'textContent', () => {
        name.textContent = gameName(feed.game, panel.t);
      });
      meta.append(name);
      for (const value of [
        () => feed.overview.number ? panel.t('版本') + ' ' + feed.overview.number : panel.t('版本待核验'),
        () => feed.server
      ]) {
        const badge = document.createElement('span');
        bindLocale(panel.t, contentSignal, badge, 'textContent', () => { badge.textContent = value(); });
        meta.append(badge);
      }
      const title = document.createElement('h3');
      bindLocale(panel.t, contentSignal, title, 'textContent', () => {
        title.textContent = feed.overview.title || panel.t('当前活动概览');
      });
      const timing = document.createElement('div');
      timing.className = 'activity-deadline';
      timings.set(feed.id, timing);
      copy.append(meta, title, timing);
      slide.append(copy);
      const hit = document.createElement('button');
      hit.type = 'button';
      hit.className = 'activity-hit';
      bindLocale(panel.t, contentSignal, hit, 'aria-label', () => {
        hit.setAttribute('aria-label', panel.t('查看') + gameName(feed.game, panel.t) + panel.t('活动详情'));
      });
      hit.addEventListener('click', () => actions.details(feed), { signal: contentSignal });
      hit.addEventListener('pointerenter', event => {
        if (event.pointerType === 'mouse') actions.detailIntent(feed);
      }, { signal: contentSignal });
      hit.addEventListener('focus', () => {
        if (hit.matches(':focus-visible')) actions.detailIntent(feed);
      }, { signal: contentSignal });
      slide.append(hit);
      track.append(slide);
      const indicator = document.createElement('button');
      indicator.type = 'button';
      indicator.className = 'activity-indicator';
      bindLocale(panel.t, contentSignal, indicator, 'aria-label', () => {
        indicator.setAttribute('aria-label', panel.t('显示') + ' ' + gameName(feed.game, panel.t));
      });
      indicator.addEventListener('click', () => actions.select(position), { signal: contentSignal });
      indicators.append(indicator);
    }
    if (!feeds.length) {
      const empty = document.createElement('p');
      empty.className = 'activity-empty';
      bindLocale(panel.t, contentSignal, empty, 'textContent', () => {
        empty.textContent = panel.t('请选择要订阅的游戏。');
      });
      track.append(empty);
    }
    previous.hidden = next.hidden = indicators.hidden = feeds.length < 2;
    expandButton.hidden = refreshButton.hidden = !feeds.length;
    pauseButton.hidden = nextState.rotationSeconds < 0 || feeds.length <= 1;
    settingsButton.disabled = false;
    status(nextState);
    select(index);
    tick();
  }

  function appearance(isPaused: boolean): void {
    paused = isPaused;
    labelPause();
    pauseButton.setAttribute('aria-pressed', String(paused));
    pausePath.setAttribute('d', paused ? 'M8 5l11 7-11 7z' : pauseIcon);
  }
  function status(value: ActivityState): void {
    const refreshing =
      !!value.refreshing || ['queued', 'running'].includes(value.refreshOperation?.status ?? '');
    refreshButton.disabled = refreshing;
    stage.setAttribute('aria-busy', String(refreshing));
  }
  panel.t.watch?.(tick, signal);
  return {
    async ready() {
      signal.throwIfAborted();
      await loadedImages(track, signal);
    },
    render,
    select,
    tick,
    appearance,
    status,
    retryCovers,
    refreshing(value: boolean) {
      refreshButton.disabled = value;
    },
    setVisible(value: boolean) {
      if (visible === value) return;
      visible = value;
      release(true);
      if (value)
        for (const [index, feed] of items.entries())
          void loadCover(feed, track.children[index]!.querySelector('img')!, generation);
    },
    dispose() {
      observer.disconnect();
      motion?.cancel();
      if (size !== 'compact') fullRow(false);
      release(false);
      contentOwner.abort();
      owner.abort();
      stage.remove();
    }
  };
}

function pageChevron(direction: 'previous' | 'next'): SVGSVGElement {
  const icon = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  icon.setAttribute('viewBox', '0 0 14 26');
  icon.setAttribute('fill', 'none');
  icon.setAttribute('stroke', 'currentColor');
  icon.setAttribute('stroke-width', '2.75');
  icon.setAttribute('stroke-linecap', 'round');
  icon.setAttribute('stroke-linejoin', 'round');
  icon.setAttribute('aria-hidden', 'true');
  const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
  path.setAttribute('d', direction === 'previous' ? 'M10 3 4 13 10 23' : 'M4 3 10 13 4 23');
  icon.append(path);
  return icon;
}
