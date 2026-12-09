import { bindLocale } from '../../../frontend-ui/src/localize.js';
import { fieldHelp } from '../../../frontend-ui/src/elements.js';
import type { ScheduleChangeDetail, UiElement } from '@nexuspipeline/extension-sdk';
import { field, type Panel, button } from '../../../frontend-ui/src/elements.js';
import type { CredentialFields } from './credential-fields.js';
import type { CheckInState, TaskDraft, CheckInSchedule } from './ports.js';
import { createIdentity } from '../../../frontend-ui/src/transport-invalidations.js';
import { draftPresentation } from '../../../frontend-ui/src/draft-presentation.js';

function selection(
  panel: Panel,
  parent: HTMLElement,
  title: string | (() => string),
  values: string[],
  options: { id: string; label: string }[] | (() => { id: string; label: string }[]),
  change: (values: string[]) => void
) {
  const wrapper = label(panel, parent, title),
    control = document.createElement('nexus-select') as UiElement<'nexus-select'>;
  control.multiple = true;
  bindLocale(panel.t, panel.signal, control, 'options', () => {
    control.options = typeof options === 'function' ? options() : options;
  });
  control.value = values;
  bindLocale(panel.t, panel.signal, control, 'aria-label', () => {
    control.setAttribute('aria-label', typeof title === 'function' ? title() : panel.t(title));
  });
  bindLocale(panel.t, panel.signal, control, 'placeholder', () => {
    control.setAttribute('placeholder', panel.t('请选择'));
  });
  control.addEventListener(
    'nexus-change',
    (event) => change((event as CustomEvent<{ value: string[] }>).detail.value),
    { signal: panel.signal }
  );
  wrapper.append(control);
  return control;
}

export function taskBasicFields(
  panel: Panel,
  parent: HTMLElement,
  draft: TaskDraft,
  enabledChanged: () => void
) {
  const main = document.createElement('div');
  main.className = 'checkin-main-fields';
  parent.append(main);
  const name = field(panel, main, '任务名称', draft.name, (value) => {
    draft.name = value;
    name.removeAttribute('aria-invalid');
  }, 'text') as UiElement<'nexus-text-input'>;
  name.maxLength = 100;
  name.setAttribute('aria-required', 'true');
  name.parentElement!.classList.add('checkin-required');
  const note = document.createElement('nexus-text-area') as UiElement<'nexus-text-area'>;
  note.value = draft.remark;
  note.rows = 3;
  bindLocale(panel.t, panel.signal, note, 'aria-label', () => {
    note.setAttribute('aria-label', panel.t('备注'));
  });
  note.className = 'checkin-note';
  note.setAttribute('data-draft-field', 'remark');
  note.addEventListener(
    'nexus-change',
    (event) => {
      draft.remark = (event as CustomEvent<{ value: string }>).detail.value;
      note.removeAttribute('aria-invalid');
    },
    { signal: panel.signal }
  );
  label(panel, main, '备注').append(note);
  setting(panel, main, '启用此任务', '停用后不会按计划自动签到。', draft.enabled, (value) => {
    draft.enabled = value;
    enabledChanged();
  });
  return { name, note };
}

export function gameSettingsEntry(panel: Panel, parent: HTMLElement) {
  const entry = document.createElement('button'),
    heading = document.createElement('strong'),
    description = document.createElement('small');
  entry.type = 'button';
  entry.className = 'checkin-game-entry';
  heading.id = 'checkin-games-label-' + createIdentity();
  description.id = 'checkin-games-description-' + createIdentity();
  entry.setAttribute('aria-labelledby', heading.id);
  entry.setAttribute('aria-describedby', description.id);
  bindLocale(panel.t, panel.signal, heading, 'textContent', () => {
    heading.textContent = panel.t('游戏自动签到');
  });
  bindLocale(panel.t, panel.signal, description, 'textContent', () => {
    description.textContent = panel.t('按平台配置签到游戏、凭据与通知。');
  });
  const copy = document.createElement('span'),
    icon = document.createElement('nexus-icon') as UiElement<'nexus-icon'>;
  icon.name = 'chevronRight';
  icon.setAttribute('aria-hidden', 'true');
  copy.append(heading, description);
  entry.append(copy, icon);
  parent.append(entry);
  return entry;
}

export function taskGameFields(
  panel: Panel,
  body: HTMLElement,
  state: CheckInState,
  draft: TaskDraft,
  credentials: CredentialFields,
  gamesChanged: () => void
) {
  const games = document.createElement('div');
  games.className = 'checkin-game-grid';
  body.append(games);
  let firstGame: HTMLElement | undefined;
  for (const platform of state.platforms) {
    const control = selection(
      panel,
      games,
      () => panel.t(platform.name) + ' ' + panel.t('签到游戏'),
      draft.games[platform.id] || [],
      () => platform.games.map((game) => ({ id: game.id, label: panel.t(game.name) })),
      (values) => {
        if (values.length) draft.games[platform.id] = values;
        else delete draft.games[platform.id];
        gamesChanged();
      }
    );
    if (platform.games.length) firstGame ??= control;
    fieldHelp(panel, control, '本任务触发时，仅对所选平台游戏执行签到。', panel.signal);
  }
  for (const platform of state.platforms) credentials.mount(body, platform);
  const notification = document.createElement('div');
  notification.className = 'checkin-notification';
  body.append(notification);
  setting(
    panel,
    notification,
    '启用通知',
    '选择通知任务；不选则不发送。',
    draft.notification.enabled,
    (value) => {
      draft.notification.enabled = value;
    }
  );
  const options = () => {
    const values = state.notificationTasks.map((task) => ({
      id: task.id,
      label:
        task.name +
        (task.type ? ' · ' + task.type.toUpperCase() : '') +
        (!task.configured ? ' · ' + panel.t('配置异常') : !task.enabled ? ' · ' + panel.t('已停用') : '')
    }));
    for (const id of draft.notification.notificationTaskIds)
      if (!values.some((option) => option.id === id)) values.push({ id, label: panel.t('已删除的通知任务') });
    return values;
  };
  selection(
    panel,
    notification,
    '通知任务',
    draft.notification.notificationTaskIds,
    options,
    (values) => {
      draft.notification.notificationTaskIds = values;
    }
  );
  return firstGame;
}

export function taskSchedules(panel: Panel, parent: HTMLElement, state: CheckInState, draft: TaskDraft, baseline: string[],
  expanded: Record<string, boolean>) {
  const section = document.createElement('div');
  section.className = 'checkin-schedules';
  const heading = document.createElement('h3');
  bindLocale(panel.t, panel.signal, heading, 'textContent', () => {
    heading.textContent = panel.t('定时列表');
  });
  const help = document.createElement('p');
  bindLocale(panel.t, panel.signal, help, 'textContent', () => {
    help.textContent =
      panel.t('默认收起；展开后编辑周期与执行时间，拖拽左侧把手排序。按本机时区') +
      ' ' +
      state.timeZoneId +
      ' ' +
      panel.t('执行，应用关闭期间错过的时间不会补跑。');
  });
  const list = document.createElement('nexus-sortable-list') as UiElement<'nexus-sortable-list'>;
  list.className = 'checkin-schedule-list';
  const rows = new Map<string, { element: UiElement<'nexus-schedule-card'>; owner: AbortController }>();
  const existing = new Set(baseline);
  const refresh = () => {
    list.ids = draft.schedules.map((schedule) => schedule.id);
    draft.schedules.forEach((schedule, index) => {
      if (!rows.has(schedule.id)) {
        rows.set(
          schedule.id,
          scheduleRow(
            panel,
            schedule,
            () => {
              rows.get(schedule.id)?.owner.abort();
              rows.get(schedule.id)?.element.remove();
              rows.delete(schedule.id);
              delete expanded[schedule.id];
              draft.schedules = draft.schedules.filter((item) => item.id !== schedule.id);
              if (!existing.has(schedule.id)) draftPresentation(panel.drafts, !!draft.id, panel.t).discardNewItem(schedule.id);
              refresh();
            },
            expanded[schedule.id] ?? !existing.has(schedule.id)
          )
        );
        const row = rows.get(schedule.id)!;
        row.element.addEventListener('nexus-toggle', event => {
          expanded[schedule.id] = (event as CustomEvent<{ expanded: boolean }>).detail.expanded;
        }, { signal: row.owner.signal });
      }
      const row = rows.get(schedule.id)!;
      row.element.index = index + 1;
      if (list.children[index] !== row.element) list.insertBefore(row.element, list.children[index] ?? null);
    });
  };
  list.addEventListener(
    'nexus-reorder',
    (event) => {
      const ids = (event as CustomEvent<{ ids: string[] }>).detail.ids;
      if (
        ids.length !== draft.schedules.length ||
        new Set(ids).size !== ids.length ||
        ids.some((id) => !rows.has(id))
      )
        return;
      draft.schedules = ids.map((id) => draft.schedules.find((item) => item.id === id)!);
      refresh();
    },
    { signal: panel.signal }
  );
  section.append(heading, help, list);
  parent.append(section);
  button(panel, section, '+ 添加定时', () => {
    draft.schedules.push({
      id: createIdentity(),
      days: [1, 2, 3, 4, 5],
      time: '09:00',
      enabled: true
    });
    refresh();
  }, panel.signal);
  refresh();
  return () => {
    const schedule = draft.schedules.find(item => !validScheduleDays(item.days) || !validScheduleTime(item.time));
    if (!schedule) return undefined;
    const element = rows.get(schedule.id)!.element;
    return () => {
      element.expanded = expanded[schedule.id] = true;
      element.setAttribute('aria-invalid', 'true');
      const days = element.querySelector('[slot=days]');
      const time = element.querySelector<HTMLElement>('nexus-time-picker');
      const invalidDays = !validScheduleDays(schedule.days);
      if (invalidDays) days?.setAttribute('aria-invalid', 'true');
      if (!validScheduleTime(schedule.time)) time?.setAttribute('aria-invalid', 'true');
      (invalidDays ? days?.querySelector('button') : time)?.focus();
    };
  };
}

function validScheduleTime(time: string): boolean {
  return /^([01]\d|2[0-3]):[0-5]\d$/.test(time);
}

function validScheduleDays(days: readonly number[]): boolean {
  return days.length > 0 && days.every(day => Number.isInteger(day) && day >= 0 && day <= 6) &&
    new Set(days).size === days.length;
}

function scheduleRow(panel: Panel, schedule: CheckInSchedule, remove: () => void, expanded: boolean) {
  const owner = new AbortController();
  const signal = AbortSignal.any([panel.signal, owner.signal]);
  const element = document.createElement('nexus-schedule-card') as UiElement<'nexus-schedule-card'>;
  element.itemId = schedule.id;
  element.expanded = expanded;
  let displayedTime = validScheduleTime(schedule.time) ? schedule.time : '';
  element.time = displayedTime;
  element.weekdays = schedule.days;
  element.enabled = schedule.enabled;
  element.addEventListener('nexus-schedule-change', event => {
    const value = (event as CustomEvent<ScheduleChangeDetail>).detail;
    schedule.days = [...value.weekdays];
    if (value.time !== displayedTime) schedule.time = displayedTime = value.time;
    schedule.enabled = value.enabled;
    const daysValid = validScheduleDays(schedule.days), timeValid = validScheduleTime(schedule.time);
    if (daysValid) element.querySelector('[slot=days]')?.removeAttribute('aria-invalid');
    if (timeValid) element.querySelector('nexus-time-picker')?.removeAttribute('aria-invalid');
    if (daysValid && timeValid) element.removeAttribute('aria-invalid');
  }, { signal });
  element.addEventListener('nexus-action', event => {
    if ((event as CustomEvent<{ actionId: string }>).detail.actionId === 'remove') remove();
  }, { signal });
  return { element, owner };
}

function label(panel: Panel, parent: HTMLElement, title: string | (() => string)): HTMLLabelElement {
  const element = document.createElement('label'),
    caption = document.createElement('span');
  element.className = 'checkin-label';
  bindLocale(panel.t, panel.signal, caption, 'textContent', () => {
    caption.textContent = typeof title === 'function' ? title() : panel.t(title);
  });
  element.append(caption);
  parent.append(element);
  return element;
}

function setting(
  panel: Panel,
  parent: HTMLElement,
  title: string,
  description: string,
  value: boolean,
  change: (value: boolean) => void
) {
  const control = document.createElement('nexus-switch-setting') as UiElement<'nexus-switch-setting'>;
  bindLocale(panel.t, panel.signal, control, 'title', () => {
    control.title = panel.t(title);
  });
  bindLocale(panel.t, panel.signal, control, 'description', () => {
    control.description = panel.t(description);
  });
  control.value = value;
  control.setAttribute('data-draft-field', title);
  control.className = 'checkin-setting';
  control.addEventListener(
    'nexus-change',
    (event) => change((event as CustomEvent<{ value: boolean }>).detail.value),
    { signal: panel.signal }
  );
  parent.append(control);
  return control;
}
