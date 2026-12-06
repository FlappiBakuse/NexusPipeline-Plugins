import { bindLocale } from '../../../frontend-ui/src/localize.js';
import type { UiElement } from '@nexuspipeline/extension-sdk';
import type { Panel } from '../../../frontend-ui/src/elements.js';
import type { CheckInRun, CheckInState, CheckInTask } from './ports.js';

type Tone = 'neutral' | 'success' | 'info' | 'danger' | 'warning';

interface TaskRow {
  element: HTMLLIElement;
  owner: AbortController;
  fingerprint: string;
  synchronize(): void;
}
const runStatuses: Record<string, { label: string; tone: Tone; mark: string }> = {
  success: { label: '全部成功', tone: 'success', mark: '✓' },
  partial: { label: '部分成功', tone: 'warning', mark: '!' },
  failed: { label: '全部失败', tone: 'danger', mark: '✕' },
  running: { label: '运行中', tone: 'info', mark: '•' },
  cancelled: { label: '已取消', tone: 'neutral', mark: '⊘' },
  interrupted: { label: '程序关闭时中断', tone: 'warning', mark: 'Ⅱ' },
  unknown: { label: '结果待确认', tone: 'warning', mark: '?' },
  idle: { label: '尚未运行', tone: 'neutral', mark: '–' }
};

function gameNames(state: CheckInState, platformId: string, gameCode: string): [string, string] {
  const platform = state.platforms.find(({ id }) => id === platformId);
  return [platform?.name || platformId, platform?.games.find(({ id }) => id === gameCode)?.name || gameCode];
}

function recordSummary(panel: Panel, title: string): HTMLElement {
  const summary = document.createElement('summary');
  const caption = document.createElement('span');
  bindLocale(panel.t, panel.signal, caption, 'textContent', () => {
    caption.textContent = panel.t(title);
  });
  const arrow = document.createElement('nexus-icon') as UiElement<'nexus-icon'>;
  arrow.name = 'chevronRight';
  arrow.setAttribute('aria-hidden', 'true');
  summary.append(caption, arrow);
  return summary;
}

export class TaskRows {
  private readonly rows = new Map<string, TaskRow>();
  private readonly active = new Map<string, string>();
  constructor(
    private readonly panel: Panel,
    private readonly list: HTMLElement,
    private readonly locale: string,
    private readonly actions: {
      edit: (task: CheckInTask) => Promise<void>;
      run: (task: CheckInTask) => Promise<void>;
      remove: (task: CheckInTask) => Promise<void>;
    }
  ) {}

  render(state: CheckInState): void {
    for (const [id, row] of this.rows)
      if (!state.tasks.some((task) => task.id === id)) {
        row.owner.abort();
        row.element.remove();
        this.rows.delete(id);
      }
    state.tasks.forEach((task, index) => {
      const fingerprint = JSON.stringify([task, state.platforms]);
      const old = this.rows.get(task.id);
      const root = this.list.getRootNode() as Document | ShadowRoot;
      const focused = root.activeElement;
      if (old?.fingerprint !== fingerprint) {
        const expanded = new Set(
          Array.from(old?.element.querySelectorAll<HTMLDetailsElement>('details[open]') || []).map(
            (details) => details.dataset.runId || details.className
          )
        );
        const active =
          focused instanceof HTMLElement && old?.element.contains(focused)
            ? { tag: focused.localName, text: focused.textContent, key: focused.dataset.action ?? focused.dataset.game }
            : undefined;
        old?.owner.abort();
        const row = this.create(task, state, old?.element ?? document.createElement('li'));
        row.fingerprint = fingerprint;
        this.rows.set(task.id, row);
        row.element.querySelectorAll('details').forEach((details) => {
          details.open = expanded.has(details.dataset.runId || details.className);
        });
        if (active)
          Array.from(row.element.querySelectorAll<HTMLElement>(active.tag))
            .find((element) => active.key ? (element.dataset.action ?? element.dataset.game) === active.key : element.textContent === active.text)
            ?.focus();
      }
      const element = this.rows.get(task.id)!.element;
      if (this.list.children[index] !== element) {
        const active = root.activeElement;
        this.list.insertBefore(element, this.list.children[index] ?? null);
        if (active instanceof HTMLElement && element.contains(active) && root.activeElement !== active)
          active.focus({ preventScroll: true });
      }
    });
  }

  private badge(
    panel: Panel,
    parent: HTMLElement,
    label: string | (() => string),
    tone: Tone
  ): void {
    const badge = document.createElement('nexus-badge') as UiElement<'nexus-badge'>;
    bindLocale(panel.t, panel.signal, badge, 'label', () => {
      badge.label = typeof label === 'function' ? label() : panel.t(label);
    });
    badge.tone = tone;
    parent.append(badge);
  }

  private date(value: string): string {
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return value;
    const locale = this.panel.t.locale?.() ?? this.locale;
    if (!locale.toLowerCase().startsWith('zh'))
      return new Intl.DateTimeFormat(locale, {
        month: '2-digit',
        day: '2-digit',
        hour: '2-digit',
        minute: '2-digit'
      }).format(date);
    const parts = new Intl.DateTimeFormat('zh-CN', {
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      hour12: true
    }).formatToParts(date);
    const part = (kind: Intl.DateTimeFormatPartTypes) =>
      parts.find((item) => item.type === kind)?.value || '';
    return `${part('month')}-${part('day')} ${part('dayPeriod')}${part('hour')}:${part('minute')}`;
  }

  private create(task: CheckInTask, state: CheckInState, element: HTMLLIElement): TaskRow {
    const owner = new AbortController(),
      signal = AbortSignal.any([this.panel.signal, owner.signal]);
    const panel = { ...this.panel, signal };
    element.replaceChildren();
    element.className = 'checkin-task';
    element.dataset.itemId = task.id;
    const body = document.createElement('div');
    body.className = 'checkin-card-body';
    const head = document.createElement('div');
    head.className = 'checkin-task-head';
    const handle = document.createElement('nexus-drag-handle') as UiElement<'nexus-drag-handle'>;
    handle.itemId = task.id;
    bindLocale(panel.t, panel.signal, handle, 'label', () => {
      handle.label = `${panel.t('调整')} ${task.name} ${panel.t('的顺序')}`;
    });
    const avatar = document.createElement('span');
    avatar.className = 'checkin-avatar';
    avatar.setAttribute('aria-hidden', 'true');
    bindLocale(panel.t, panel.signal, avatar, 'textContent', () => {
      avatar.textContent = Array.from(task.name.trim())[0] || panel.t('签');
    });
    const copy = document.createElement('div');
    copy.className = 'checkin-task-copy';
    const name = document.createElement('h2');
    name.textContent = task.name;
    copy.append(name);
    if (task.remark) {
      const note = document.createElement('p');
      note.className = 'checkin-remark';
      note.textContent = task.remark;
      note.title = task.remark;
      copy.append(note);
    }
    const meta = document.createElement('div');
    meta.className = 'checkin-meta';
    this.badge(panel, meta, task.enabled ? '已启用' : '已停用', task.enabled ? 'success' : 'neutral');
    const status = task.isRunning ? 'running' : task.recentRun?.status ?? 'idle';
    const appearance = runStatuses[status] ?? runStatuses.unknown!;
    if (status !== 'idle') this.badge(panel, meta, appearance.label, appearance.tone);
    this.badge(panel, meta, task.notification.enabled ? '通知已开启' : '通知已关闭', 'info');
    this.badge(
      panel,
      meta,
      () => `${Object.values(task.games).reduce((count, games) => count + games.length, 0)} ${panel.t('个游戏')}`, 'neutral'
    );
    this.badge(
      panel,
      meta,
      () => task.nextRunAt ? `${panel.t('下次')} ${this.date(task.nextRunAt)}` : panel.t('未安排下次运行'),
      'info'
    );
    copy.append(meta);
    const feedback = document.createElement('span');
    feedback.setAttribute('role', 'status');
    feedback.className = 'checkin-task-feedback';
    const feedbackText = () => { feedback.textContent = this.active.get(task.id) === 'run' ? panel.t('正在提交签到…') : ''; };
    bindLocale(panel.t, signal, feedback, 'textContent', feedbackText);
    const actions = document.createElement('div');
    actions.className = 'checkin-task-actions';
    actions.append(feedback);
    const synchronize = () => {
      feedbackText();
      actions.querySelectorAll<UiElement<'nexus-icon-button'>>('nexus-icon-button').forEach(control => {
        control.disabled = this.active.has(task.id) || (task.isRunning && control.dataset.action !== 'delete');
      });
    };
    for (const [id, icon, label, action] of [
      ['run', 'dispatch', '立即签到', this.actions.run],
      ['edit', 'edit', '编辑签到', this.actions.edit],
      ['delete', 'trash', '删除签到', this.actions.remove]
    ] as const) {
      const control = document.createElement('nexus-icon-button') as UiElement<'nexus-icon-button'>;
      control.icon = icon;
      bindLocale(panel.t, signal, control, 'label', () => { control.label = panel.t(label); });
      control.dataset.action = id;
      control.addEventListener('click', () => { void panel.run(async () => {
        if (this.active.has(task.id) || task.isRunning && id !== 'delete') return;
        this.active.set(task.id, id);
        synchronize();
        try {
          await action(task);
        } finally {
          this.active.delete(task.id);
          this.rows.get(task.id)?.synchronize();
        }
      }); }, { signal });
      actions.append(control);
    }
    head.append(handle, avatar, copy);
    body.append(head, this.latest(panel, task, state, status, appearance), actions);
    element.append(body);
    synchronize();
    return { element, owner, fingerprint: '', synchronize };
  }

  private latest(
    panel: Panel, task: CheckInTask, state: CheckInState, status: string, appearance: { label: string; tone: Tone; mark: string }
  ): HTMLElement {
    const latest = document.createElement('div');
    latest.className = 'checkin-latest';
    const ring = document.createElement('span');
    ring.className = 'checkin-status-ring';
    ring.dataset.status = status;
    ring.dataset.tone = appearance.tone;
    ring.setAttribute('role', 'img');
    const symbol = document.createElement('span');
    symbol.setAttribute('aria-hidden', 'true');
    symbol.textContent = appearance.mark;
    ring.append(symbol);
    bindLocale(panel.t, panel.signal, ring, 'title', () => {
      ring.title = panel.t(appearance.label);
      ring.setAttribute('aria-label', ring.title);
    });

    const content = document.createElement('div');
    content.className = 'checkin-outcomes';
    const tiles = document.createElement('div');
    tiles.className = 'checkin-game-strip';
    const run = task.isRunning && task.recentRun?.status !== 'running' ? null : task.recentRun;
    const counts = { success: 0, warning: 0, danger: 0 };
    if (run) {
      for (const result of run.results) {
        const names = gameNames(state, result.platform, result.gameCode);
        const key = `${result.platform}:${result.gameCode}`;
        if (result.code === 'running' || result.code === 'pending') {
          tiles.append(this.gameTile(panel, key, names, 'info', '•', result.code === 'pending' ? '等待签到' : '运行中'));
          continue;
        }
        const uncertain = result.effectState === 'unknown' || result.code === 'cancelled' || result.code === 'not_executed';
        const [tone, mark] = result.success ? ['success', '✓'] as const
          : uncertain ? ['warning', '!'] as const : ['danger', '✕'] as const;
        counts[tone]++;
        tiles.append(this.gameTile(panel, key, names, tone, mark, result.message));
      }
    } else {
      for (const [platform, games] of Object.entries(task.games))
        for (const code of games)
          tiles.append(this.gameTile(panel, `${platform}:${code}`, gameNames(state, platform, code), appearance.tone, appearance.mark, appearance.label));
    }
    if (tiles.childElementCount) content.append(tiles);
    if (status === 'idle') {
      const caption = document.createElement('span');
      caption.className = 'checkin-outcome-stats';
      bindLocale(panel.t, panel.signal, caption, 'textContent', () => {
        caption.textContent = panel.t(appearance.label);
      });
      content.append(caption);
    }
    if (run) {
      const stats = document.createElement('div');
      stats.className = 'checkin-outcome-stats';
      if (Object.values(counts).some(Boolean)) {
        const bar = document.createElement('div');
        bar.className = 'checkin-outcome-bar';
        bar.setAttribute('role', 'img');
        bindLocale(panel.t, panel.signal, bar, 'title', () => {
          bar.title = `${panel.t('成功')} ${counts.success} · ${panel.t('警告')} ${counts.warning} · ${panel.t('失败')} ${counts.danger}`;
          bar.setAttribute('aria-label', bar.title);
        });
        for (const [tone, count] of Object.entries(counts)) {
          if (!count) continue;
          const segment = document.createElement('span');
          segment.dataset.tone = tone;
          segment.style.flex = `${count} 1 0px`;
          bar.append(segment);
        }
        stats.append(bar);
      }
      const time = document.createElement('time');
      time.dateTime = run.completedAt || run.startedAt;
      bindLocale(panel.t, panel.signal, time, 'textContent', () => {
        time.textContent = this.date(time.dateTime);
      });
      stats.append(time);
      content.append(stats);
    }
    if (task.recentRun) content.append(this.record(panel, task.recentRun, state));
    latest.append(ring, content);
    return latest;
  }

  private gameTile(panel: Panel, key: string, [platform, game]: [string, string], tone: Tone, mark: string, message: string): HTMLElement {
    const tile = document.createElement('span');
    tile.className = 'checkin-game-tile';
    tile.dataset.game = key;
    tile.dataset.tone = tone;
    tile.tabIndex = 0;
    tile.setAttribute('role', 'img');
    tile.setAttribute('aria-label', game);
    const initial = document.createElement('span');
    initial.textContent = Array.from(game.trim())[0] || '–';
    const outcome = document.createElement('span');
    outcome.className = 'checkin-game-mark';
    outcome.textContent = mark;
    const tooltip = document.createElement('nexus-tooltip') as UiElement<'nexus-tooltip'>;
    tooltip.anchor = tile;
    tile.append(initial, outcome, tooltip);
    bindLocale(panel.t, panel.signal, tooltip, 'content', () => {
      tooltip.content = `${platform} · ${game} · ${panel.t(message)}`;
    });
    return tile;
  }

  private record(panel: Panel, run: CheckInRun, state: CheckInState): HTMLDetailsElement {
    const details = document.createElement('details');
    details.className = 'checkin-records';
    details.append(recordSummary(panel, '运行记录'));
    const item = document.createElement('div'), heading = document.createElement('div');
    item.className = 'checkin-run';
    heading.className = 'checkin-run-heading';
    const time = document.createElement('time');
    time.dateTime = run.completedAt || run.startedAt;
    bindLocale(panel.t, panel.signal, time, 'textContent', () => {
      time.textContent = this.date(time.dateTime);
    });
    heading.append(time);
    const status = runStatuses[run.status] ?? runStatuses.unknown!;
    this.badge(panel, heading, status.label, status.tone);
    item.append(heading);
    for (const result of run.results) {
      const text = document.createElement('p');
      text.textContent = [...gameNames(state, result.platform, result.gameCode), result.message].join(' · ');
      item.append(text);
    }
    if (run.diagnostics?.length) {
      const diagnostic = document.createElement('details'), raw = document.createElement('pre');
      diagnostic.dataset.runId = run.id || run.startedAt;
      raw.textContent = JSON.stringify(run.diagnostics, null, 2);
      diagnostic.append(recordSummary(panel, '本次脱敏诊断'), raw);
      item.append(diagnostic);
    }
    details.append(item);
    return details;
  }

  dispose(): void {
    for (const row of this.rows.values()) row.owner.abort();
    this.rows.clear();
  }
}
