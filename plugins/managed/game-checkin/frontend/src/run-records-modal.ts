import { bindLocale } from '../../../frontend-ui/src/localize.js';
import { button, createModal, type Panel } from '../../../frontend-ui/src/elements.js';
import type { UiElement } from '@nexuspipeline/extension-sdk';
import type { CheckInRun, CheckInState, CheckInTask } from './ports.js';
import { gameNames, gameOutcome, recentRuns, runOutcome, runTime } from './run-outcomes.js';

function badge(label: string): HTMLSpanElement {
  const element = document.createElement('span');
  element.className = 'checkin-record-badge';
  element.dataset.tone = 'neutral';
  element.textContent = label;
  return element;
}

function chevron(): HTMLElement {
  const arrow = document.createElement('nexus-icon') as UiElement<'nexus-icon'>;
  arrow.name = 'chevronRight';
  arrow.setAttribute('aria-hidden', 'true');
  return arrow;
}

function gameRow(panel: Panel, state: CheckInState, result: CheckInRun['results'][number]): HTMLLIElement {
  const [platform, name] = gameNames(state, result.platform, result.gameCode);
  const outcome = gameOutcome(result);
  const row = document.createElement('li');
  const mark = document.createElement('span');
  mark.className = 'checkin-record-mark';
  mark.dataset.tone = outcome.tone;
  mark.textContent = outcome.mark;
  const body = document.createElement('div');
  const top = document.createElement('div');
  top.className = 'checkin-record-game';
  const game = document.createElement('strong');
  game.textContent = name;
  top.append(game, badge(platform));
  const message = document.createElement('p');
  message.textContent = panel.t(outcome.label);
  body.append(top, message);
  row.append(mark, body);
  return row;
}

function createRecord(panel: Panel, expanded: boolean) {
  const owner = new AbortController();
  const signal = AbortSignal.any([panel.signal, owner.signal]);
  const item = document.createElement('details');
  item.className = 'checkin-record-run';
  item.open = expanded;
  const summary = document.createElement('summary');
  const left = document.createElement('span');
  left.className = 'checkin-record-left';
  const number = document.createElement('span');
  number.className = 'checkin-record-index';
  const time = document.createElement('time');
  const trigger = badge('');
  left.append(number, time, trigger);
  const right = document.createElement('span');
  right.className = 'checkin-record-right';
  const statusBadge = badge('');
  const count = badge('');
  right.append(statusBadge, count, chevron());
  summary.append(left, right);

  const games = document.createElement('ul');
  games.className = 'checkin-record-games';
  item.append(summary, games);
  const diagnostic = document.createElement('details');
  diagnostic.className = 'checkin-record-diagnostic';
  const header = document.createElement('summary');
  const caption = document.createElement('span');
  header.append(caption, chevron());
  const raw = document.createElement('pre');
  diagnostic.append(header, raw);

  const update = (run: CheckInRun, state: CheckInState, index: number) => {
    const status = runOutcome(run.status);
    number.textContent = String(index + 1);
    time.dateTime = run.completedAt || run.startedAt;
    trigger.hidden = !run.trigger;
    statusBadge.dataset.tone = status.tone;
    count.textContent = `${run.results.filter(result => result.success).length}/${run.results.length}`;
    games.hidden = !run.results.length;
    const diagnosticCount = run.diagnostics?.length ?? 0;
    if (diagnosticCount) {
      if (!diagnostic.parentElement) item.append(diagnostic);
      raw.textContent = JSON.stringify(run.diagnostics, null, 2);
    } else diagnostic.remove();
    bindLocale(panel.t, signal, item, 'content', () => {
      time.textContent = runTime(time.dateTime, panel.t.locale?.() ?? 'zh-CN', false);
      trigger.textContent = panel.t(run.trigger === 'manual' ? '手动' : '定时');
      statusBadge.textContent = panel.t(status.label);
      games.replaceChildren(...run.results.map(result => gameRow(panel, state, result)));
      caption.textContent = `${panel.t('查看本次脱敏诊断')} (${diagnosticCount})`;
    });
  };
  const dispose = () => {
    owner.abort();
    item.remove();
  };
  return { item, update, dispose };
}

export function openRunRecords(
  panel: Panel, task: CheckInTask, state: CheckInState, invoker: HTMLButtonElement, row: HTMLElement,
  onDisposed: () => void
) {
  const owner = new AbortController();
  let closed = false;
  const scope = { ...panel, signal: AbortSignal.any([panel.signal, owner.signal]) };
  const modal = createModal(scope, '运行记录', true, () => { closed = true; }, () => {
    owner.abort();
    onDisposed();
    if (closed && row.isConnected && !invoker.isConnected)
      row.querySelector<HTMLButtonElement>('.checkin-records-button')?.focus({ preventScroll: true });
  }, false);
  modal.element.className = 'checkin-records-modal';
  modal.element.size = 'normal';
  modal.element.locked = false;
  const records = { ...panel, signal: modal.signal };
  modal.body.className = 'checkin-records-body';
  modal.footer.classList.add('checkin-records-footer');
  const caption = document.createElement('span');
  bindLocale(panel.t, modal.signal, caption, 'textContent', () => {
    caption.textContent = panel.t('最多显示最近 3 次记录');
  });
  modal.footer.append(caption);
  const closeButton = button(records, modal.footer, '关闭', () => modal.close(), modal.signal);
  modal.element.append(modal.footer);

  const entries = new Map<string, ReturnType<typeof createRecord>>();
  const update = (nextTask: CheckInTask, nextState: CheckInState) => {
    if (!modal.alive()) return;
    bindLocale(panel.t, modal.signal, modal.element, 'title', () => {
      modal.element.title = `${panel.t('运行记录')} · ${nextTask.name}`;
    });
    const root = modal.body.getRootNode() as Document | ShadowRoot;
    const active = root.activeElement;
    const focused = active instanceof HTMLElement && modal.body.contains(active) ? active : undefined;
    const runSummary = focused?.closest('.checkin-record-run')?.querySelector<HTMLElement>(':scope > summary');
    const runs = recentRuns(nextTask).map(run => ({ key: run.id || run.startedAt, run }));
    const keys = new Set(runs.map(({ key }) => key));
    const firstRead = entries.size === 0;
    for (const [key, entry] of entries) {
      if (keys.has(key)) continue;
      entry.dispose();
      entries.delete(key);
    }
    runs.forEach(({ key, run }, index) => {
      const entry = entries.get(key) ?? createRecord(records, firstRead && index === 0);
      entries.set(key, entry);
      entry.update(run, nextState, index);
      const current = modal.body.children[index];
      if (current !== entry.item) modal.body.insertBefore(entry.item, current ?? null);
    });
    if (focused && root.activeElement !== focused) {
      const fallback = runSummary?.isConnected ? runSummary : modal.body.querySelector<HTMLElement>('summary');
      (focused.isConnected ? focused : fallback ?? closeButton).focus({ preventScroll: true });
    }
  };
  update(task, state);
  invoker.focus({ preventScroll: true });
  modal.setVisible(true);
  return { taskId: task.id, update, close: () => modal.close() };
}
