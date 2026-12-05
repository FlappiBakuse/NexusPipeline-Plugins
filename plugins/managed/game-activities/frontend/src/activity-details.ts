import type { UiElement } from '@nexuspipeline/extension-sdk';
import type { Panel } from '../../../frontend-ui/src/elements.js';
import { createModal } from '../../../frontend-ui/src/elements.js';
import { createImageQueue } from '../../../frontend-ui/src/image-bound.js';
import type { ActivityFeed, ActivityState } from './ports.js';
import { activityGroups, firstActivityEvents, type ActivityDetailReads } from './activity-detail-reads.js';
import { gameName } from './messages.js';
import { formatTime, phase } from './time-view.js';
import { bindLocale } from '../../../frontend-ui/src/localize.js';

export function openActivityDetails(
  panel: Panel,
  initial: ActivityDetailReads,
  feed: ActivityFeed,
  state: ActivityState,
  locale: string,
  now: number,
  onClose: () => void
) {
  const urls = new Set<string>();
  let reads: ActivityDetailReads | undefined = initial;
  let queue = createImageQueue(initial.signal, 4);
  let visible = true, rendered = false, needsRefresh = true;
  let contentOwner = new AbortController();
  const loadCovers: (() => void)[] = [];
  const releaseUrls = () => { for (const url of urls) URL.revokeObjectURL(url); urls.clear(); };
  const modal = createModal(panel, '活动详情', false, onClose, releaseUrls, true);
  modal.body.className = 'activity-details';
  modal.signal.addEventListener('abort', () => reads?.dispose(), { once: true });
  const text = (parent: Element, tag: string, value: string | (() => string), className: string, signal: AbortSignal) => {
    const element = document.createElement(tag);
    bindLocale(panel.t, signal, element, 'textContent', () => {
      element.textContent = typeof value === 'function' ? value() : value;
    });
    element.className = className;
    parent.append(element);
    return element;
  };
  const title = document.createElement('div');
  title.className = 'activity-details-title';
  text(title, 'h3', () => gameName(feed.game, panel.t), '', modal.signal);
  const region = document.createElement('nexus-badge') as UiElement<'nexus-badge'>;
  region.label = feed.server;
  region.tone = 'info';
  title.append(region);
  modal.body.append(title);
  const zone = state.displayZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const meta = document.createElement('p');
  meta.className = 'activity-help activity-details-meta';
  text(
    meta,
    'span',
    () => panel.t('以下时间按本机时区') + ' ' + zone + ' ' + panel.t('显示；未核验时间保留来源原值。'), '', modal.signal
  );
  text(meta, 'span', () => panel.t('数据来源：SRA'), '', modal.signal);
  modal.body.append(meta);
  const section = document.createElement('section');
  section.className = 'activity-events';
  modal.body.append(section);
  function clearContent(): void {
    contentOwner.abort();
    contentOwner = new AbortController();
    section.replaceChildren();
    releaseUrls();
    loadCovers.length = 0;
  }
  const contentSignal = () => AbortSignal.any([modal.signal, contentOwner.signal]);
  const status = (key: string) => {
    clearContent();
    text(section, 'p', () => panel.t(key), '', contentSignal());
  };
  const render = (detail: ActivityFeed) => {
    clearContent();
    rendered = true;
    needsRefresh = false;
    const signal = contentSignal();
    const write = (parent: Element, tag: string, value: string | (() => string), className: string) =>
      text(parent, tag, value, className, signal);
    const heading = write(section, 'h4', () => panel.t('活动'), '');
    write(heading, 'span', String(detail.events.length), 'activity-count');
    const priority = new Set(firstActivityEvents(detail, now));
    for (const [label, name] of activityGroups) {
      const events = detail.events.filter((item) => phase(item, now) === name);
      if (!events.length) continue;
      const group = document.createElement('details');
      group.className = 'activity-group activity-' + name;
      group.open = name !== 'ended';
      const summary = document.createElement('summary');
      const caption = document.createElement('span');
      bindLocale(panel.t, signal, caption, 'textContent', () => { caption.textContent = panel.t(label) + ' '; });
      summary.append(caption);
      write(summary, 'span', String(events.length), '');
      group.append(summary);
      section.append(group);
      for (const event of events) {
        const card = document.createElement('article');
        card.className = 'activity-event';
        group.append(card);
        const copy = document.createElement('div');
        copy.className = 'activity-event-copy';
        card.append(copy);
        write(copy, 'h5', event.title, '');
        if (event.kind) write(copy, 'p', event.kind, 'activity-help');
        write(copy, 'p', () => event.summary || panel.t('暂无活动介绍'), 'activity-help activity-event-intro');
        const instant = (value?: string) =>
          value ? { instantUtc: value, rawValue: value, timeBasis: 'explicit', sourceZone: null } : undefined;
        write(
          copy,
          'p',
          () => formatTime(event.start ?? instant(event.startsAt), zone, panel.t.locale?.() ?? locale, panel.t) +
            ' — ' +
            formatTime(event.playEnd ?? instant(event.endsAt), zone, panel.t.locale?.() ?? locale, panel.t),
          'activity-event-time'
        );
        if (!event.coverId) continue;
        const id = event.coverId, image = document.createElement('img');
        image.className = 'activity-event-cover';
        image.alt = event.title;
        const art = document.createElement('div');
        art.className = 'activity-event-art';
        art.hidden = true;
        art.append(image);
        card.append(art);
        const eager = priority.has(event);
        let pending: ActivityDetailReads | undefined;
        const load = () => {
          const request = reads;
          if (!visible || needsRefresh || !request || !group.open || image.hasAttribute('src')) return;
          queue.observe(card, async () => {
            if (pending === request) return;
            pending = request;
            try {
              const blob = await request.image(id, eager);
              if (request.signal.aborted || signal.aborted || !modal.alive() || !group.open) return;
              const url = URL.createObjectURL(blob);
              urls.add(url);
              image.src = url;
              art.hidden = false;
            } finally { if (pending === request) pending = undefined; }
          }, eager);
        };
        group.addEventListener('toggle', () => {
          if (group.open) load();
          else queue.unobserve(card);
        }, { signal });
        loadCovers.push(load);
      }
    }
    for (const load of loadCovers) load();
  };
  function loadDetails() {
    const request = reads;
    if (!request) return;
    void request.read().then(detail => {
      if (!request.signal.aborted && modal.alive()) render(detail);
    }).catch(error => {
      if (request.signal.aborted || !modal.alive() || rendered) return;
      status(error instanceof Error ? error.message : String(error));
    });
  }
  status('加载中…');
  loadDetails();
  return {
    ...modal,
    feedId: initial.feedId,
    replace(next: ActivityDetailReads | undefined, time: number) {
      reads?.dispose();
      reads = next;
      now = time;
      needsRefresh = true;
      if (!reads) { rendered = false; status('活动已取消订阅'); }
      else if (visible) {
        queue = createImageQueue(reads.signal, 4);
        if (!rendered) status('加载中…');
        loadDetails();
      }
    },
    setVisible(shown: boolean) {
      if (!modal.alive() || shown === visible) return;
      visible = shown;
      modal.setVisible(shown);
      if (!shown) { reads?.dispose(); return; }
      if (!reads) return;
      if (reads.signal.aborted) reads = reads.restart();
      queue = createImageQueue(reads.signal, 4);
      if (needsRefresh) loadDetails();
      else for (const load of loadCovers) load();
    }
  };
}
