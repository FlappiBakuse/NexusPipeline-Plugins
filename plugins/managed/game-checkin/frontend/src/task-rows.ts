import { bindLocale } from '../../../frontend-ui/src/localize.js';
import type { UiElement } from '@nexuspipeline/extension-sdk';
import type { Panel } from '../../../frontend-ui/src/elements.js';
import type { CheckInState, CheckInTask } from './ports.js';
import { gameNames, gameOutcome, runOutcome, runTime } from './run-outcomes.js';
import { openRunRecords } from './run-records-modal.js';
import { locales } from '../../locale.js';

type Tone = 'neutral' | 'success' | 'info' | 'danger' | 'warning';
const shortOutcomes: Readonly<Record<string, keyof typeof locales['zh-CN']['diagnostics']>> = {
  success: 'checkin_card_success', partial: 'checkin_card_partial', failed: 'checkin_card_failed', idle: 'checkin_card_idle',
  running: 'checkin_card_running', cancelled: 'checkin_card_cancelled', interrupted: 'checkin_card_interrupted'
};

interface TaskRow {
  element: HTMLLIElement;
  owner: AbortController;
  fingerprint: string;
  synchronize(): void;
}
export class TaskRows {
  private readonly rows = new Map<string, TaskRow>();
  private readonly active = new Map<string, string>();
  private records?: ReturnType<typeof openRunRecords>;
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
        const active =
          focused instanceof HTMLElement && old?.element.contains(focused)
            ? { tag: focused.localName, text: focused.textContent, key: focused.dataset.action ?? focused.dataset.game }
            : undefined;
        old?.owner.abort();
        const row = this.create(task, state, old?.element ?? document.createElement('li'));
        row.fingerprint = fingerprint;
        this.rows.set(task.id, row);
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
    const records = this.records;
    if (records) {
      const task = state.tasks.find(item => item.id === records.taskId);
      if (task) records.update(task, state);
      else records.close();
    }
  }

  private badge(
    panel: Panel,
    parent: HTMLElement,
    label: () => string,
    tone: Tone
  ): void {
    const badge = document.createElement('nexus-badge') as UiElement<'nexus-badge'>;
    bindLocale(panel.t, panel.signal, badge, 'label', () => {
      badge.label = label();
      badge.title = badge.label;
    });
    badge.tone = tone;
    parent.append(badge);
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
    const meta = document.createElement('div');
    meta.className = 'checkin-meta';
    const locale = () => panel.t.locale?.() ?? this.locale;
    const cardLabels = () => locales[locale() === 'en-US' ? 'en-US' : 'zh-CN'].diagnostics;
    this.badge(panel, meta, () => cardLabels()[task.enabled ? 'checkin_card_enabled' : 'checkin_card_disabled'],
      task.enabled ? 'success' : 'neutral');
    const status = task.isRunning ? 'running' : (task.recentRun ?? task.runs?.[0])?.status ?? 'idle';
    const appearance = runOutcome(status);
    const shortOutcome = Object.hasOwn(shortOutcomes, status) ? shortOutcomes[status]! : 'checkin_card_unknown';
    this.badge(panel, meta, () => cardLabels()[shortOutcome], appearance.tone);
    const nextRun = task.nextRunAt ? new Date(task.nextRunAt) : undefined;
    if (nextRun && !Number.isNaN(nextRun.getTime())) this.badge(panel, meta, () => {
      const clock = new Intl.DateTimeFormat(locale(), { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(nextRun);
      return cardLabels().checkin_card_next.replace('{time}', clock);
    }, 'info');
    copy.append(meta);
    const feedback = document.createElement('span');
    feedback.setAttribute('role', 'status');
    feedback.className = 'checkin-task-feedback';
    const feedbackText = () => { feedback.textContent = this.active.get(task.id) === 'run' ? panel.t('正在提交签到…') : ''; };
    bindLocale(panel.t, signal, feedback, 'textContent', feedbackText);
    const actions = document.createElement('div');
    actions.className = 'checkin-task-actions';
    const left = document.createElement('div');
    left.className = 'checkin-footer-left';
    const remark = task.remark.trim() ? taskRemark(task.remark, signal) : undefined;
    left.append(feedback);
    if (remark) left.append(remark);
    const controls = document.createElement('div');
    controls.className = 'checkin-footer-controls';
    actions.append(left, controls);
    const synchronize = () => {
      feedbackText();
      if (remark) remark.hidden = this.active.get(task.id) === 'run';
      controls.querySelectorAll<UiElement<'nexus-icon-button'>>('nexus-icon-button').forEach(control => {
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
      controls.append(control);
    }
    head.append(handle, avatar, copy);
    body.append(head, this.latest(panel, task, state, status, appearance, element), actions);
    element.append(body);
    synchronize();
    return { element, owner, fingerprint: '', synchronize };
  }

  private latest(
    panel: Panel, task: CheckInTask, state: CheckInState, status: string, appearance: ReturnType<typeof runOutcome>, row: HTMLElement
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
    const games = document.createElement('div');
    games.className = 'checkin-game-strip';
    const configured = Object.entries(task.games).flatMap(([platform, codes]) =>
      codes.map(code => ({ platform, code })));
    const latestRun = task.recentRun ?? task.runs?.[0];
    const run = task.isRunning && latestRun?.status !== 'running' ? undefined : latestRun;
    const named = run ? run.results.length < 3 : configured.length <= 4;
    const counts = { success: 0, warning: 0, danger: 0 };
    if (run) {
      for (const result of run.results) {
        const { label, tone, mark } = gameOutcome(result);
        if (tone === 'success' || tone === 'warning' || tone === 'danger') counts[tone]++;
        const key = `${result.platform}:${result.gameCode}`;
        const names = gameNames(state, result.platform, result.gameCode);
        games.append(this.gameChip(panel, key, names, tone, mark, label, named));
      }
    } else {
      for (const { platform, code } of configured) {
        games.append(this.gameChip(panel, `${platform}:${code}`, gameNames(state, platform, code),
          appearance.tone, appearance.mark, status === 'idle' ? '待签到' : appearance.label, named, status === 'idle'));
      }
    }
    if (games.childElementCount) content.append(games);
    const stats = document.createElement('div');
    stats.className = 'checkin-outcome-stats';
    if (status === 'idle') {
      const label = configured.length ? '点击右下角立即运行测试签到' : '暂未配置签到游戏';
      bindLocale(panel.t, panel.signal, stats, 'textContent', () => {
        stats.textContent = panel.t(label);
      });
    }
    if (run) {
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
      const total = document.createElement('span');
      const time = document.createElement('time');
      time.dateTime = run.completedAt || run.startedAt;
      bindLocale(panel.t, panel.signal, time, 'textContent', () => {
        time.textContent = runTime(time.dateTime, panel.t.locale?.() ?? this.locale, true);
      });
      total.append(`${counts.success}/${run.results.length} · `, time);
      stats.append(bar, total);
    }
    if (latestRun) {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'checkin-records-button';
      button.dataset.action = 'records';
      button.setAttribute('aria-haspopup', 'dialog');
      bindLocale(panel.t, panel.signal, button, 'textContent', () => {
        button.textContent = `${panel.t('运行记录')} ▸`;
        button.setAttribute('aria-label', panel.t('运行记录'));
      });
      button.addEventListener('click', () => {
        this.records ??= openRunRecords(this.panel, task, state, button, row, () => {
          this.records = undefined;
        });
      }, { signal: panel.signal });
      stats.append(button);
    }
    if (status === 'idle' || stats.childElementCount) content.append(stats);
    latest.append(ring, content);
    return latest;
  }

  private gameChip(
    panel: Panel, key: string, [platform, game]: [string, string], tone: Tone, mark: string,
    message: string, named: boolean, idle?: boolean
  ): HTMLElement {
    const chip = document.createElement('span');
    chip.className = named ? 'checkin-game-chip' : 'checkin-game-tile';
    chip.dataset.game = key;
    chip.dataset.tone = tone;
    chip.tabIndex = 0;
    chip.setAttribute('role', 'img');
    chip.setAttribute('aria-label', game);
    const name = document.createElement('span');
    const outcome = document.createElement('span');
    outcome.className = 'checkin-game-mark';
    outcome.textContent = mark;
    if (named && !idle) chip.append(outcome);
    chip.append(name);
    if (!named && !idle) chip.append(outcome);
    const tooltip = document.createElement('nexus-tooltip') as UiElement<'nexus-tooltip'>;
    tooltip.anchor = chip;
    chip.append(tooltip);
    bindLocale(panel.t, panel.signal, tooltip, 'content', () => {
      name.textContent = named ? (idle ? `${game} · ${panel.t(message)}` : game) : Array.from(game.trim())[0] || '–';
      tooltip.content = `${platform} · ${game} · ${panel.t(message)}`;
    });
    return chip;
  }

  dispose(): void {
    for (const row of this.rows.values()) row.owner.abort();
    this.rows.clear();
  }
}

function taskRemark(text: string, signal: AbortSignal): HTMLElement {
  const remark = document.createElement('div');
  remark.className = 'checkin-remark';
  remark.title = text;

  const namespace = 'http://www.w3.org/2000/svg';
  const icon = document.createElementNS(namespace, 'svg');
  icon.setAttribute('viewBox', '0 0 16 16');
  icon.setAttribute('aria-hidden', 'true');
  const path = document.createElementNS(namespace, 'path');
  path.setAttribute('d', 'M4.5 2.5h4.75l2.25 2.25v8.75h-7zM9 2.5V5h2.5M6.25 7.5h3.5m-3.5 2.25h3.5');
  icon.append(path);

  const viewport = document.createElement('div');
  viewport.className = 'checkin-remark-viewport';
  const track = document.createElement('span');
  track.className = 'checkin-remark-track';
  const original = document.createElement('span');
  original.className = 'checkin-remark-text';
  const normalized = text.trim().replace(/\s+/g, ' ');
  const clipped = /^(.{239}).{2}/u.exec(normalized);
  original.textContent = clipped ? `${clipped[1]}…` : normalized;
  const duplicate = document.createElement('span');
  duplicate.className = 'checkin-remark-duplicate';
  duplicate.textContent = original.textContent;
  duplicate.setAttribute('aria-hidden', 'true');
  track.append(original, duplicate);
  viewport.append(track);
  remark.append(icon, viewport);

  const observer = new ResizeObserver(() => {
    const width = original.scrollWidth;
    const overflowing = viewport.clientWidth > 0 && width > viewport.clientWidth;
    viewport.classList.toggle('scrolling', overflowing);
    if (overflowing) {
      viewport.tabIndex = 0;
      // Movement occupies the middle 80% of the cycle, between the two holds.
      const distance = original.getBoundingClientRect().width + 36;
      viewport.style.setProperty('--remark-duration', `${distance / 32 / .8}s`);
    }
    else viewport.removeAttribute('tabindex');
  });
  observer.observe(viewport);
  observer.observe(original);
  signal.addEventListener('abort', () => observer.disconnect(), { once: true });
  return remark;
}
