import { bindLocale } from '../../../frontend-ui/src/localize.js';
import {
  contractFingerprint,
  sdkVersion,
  type FrontendExtension,
  type FrontendTransport,
  type ExtensionSurface,
  type UiElement
} from '@nexuspipeline/extension-sdk';
import { confirm, button, createPanel } from '../../../frontend-ui/src/elements.js';
import { localize, type Translate } from '../../../frontend-ui/src/localize.js';
import { openTaskEditor } from './task-editor.js';
import type { CheckInPorts, CheckInState, CheckInTask } from './ports.js';
import { TaskRows } from './task-rows.js';
import { english } from './messages.js';
import { transportPorts } from './transport-ports.js';
import '../../../frontend-ui/src/style.css';
import './style.css';

function mountPage(surface: ExtensionSurface, t: Translate, locale: string, provided?: CheckInPorts, prepared?: CheckInState) {
  const panel = createPanel(surface, '签到', t);
  panel.card.classList.add('checkin-page');
  panel.card.querySelector('h3')?.remove();
  const heading = document.createElement('header');
  heading.className = 'checkin-heading';
  const titles = document.createElement('div');
  const title = document.createElement('h1');
  bindLocale(t, panel.signal, title, 'textContent', () => {
    title.textContent = t('签到');
  });
  const description = document.createElement('p');
  description.className = 'checkin-description';
  bindLocale(t, panel.signal, description, 'textContent', () => {
    description.textContent = t('管理多平台游戏签到任务和运行计划。');
  });
  titles.append(title, description);
  const add = button(panel, heading, '添加签到任务', () => edit(), panel.signal) as UiElement<'nexus-button'>;
  add.tone = 'info';
  add.disabled = true;
  heading.prepend(titles);
  const list = document.createElement('nexus-sortable-list') as UiElement<'nexus-sortable-list'>;
  list.className = 'checkin-task-list';
  const empty = document.createElement('nexus-empty-state') as UiElement<'nexus-empty-state'>;
  empty.className = 'checkin-empty';
  const calendar = document.createElement('nexus-icon');
  calendar.slot = 'icon';
  calendar.setAttribute('name', 'checkin');
  empty.append(calendar);
  bindLocale(t, panel.signal, empty, 'title', () => {
    empty.title = t('正在读取签到任务…');
  });
  panel.body.append(heading, list, empty);
  if (!provided) {
    bindLocale(t, panel.signal, empty, 'title', () => {
      empty.title = t('签到服务尚未接入');
    });
    return panel.cleanup;
  }
  const ports = provided;
  let state: CheckInState | undefined = prepared, waiting: CheckInState | undefined;
  let visible = surface.visible,
    dragging = false,
    serial = 0,
    drawnRevision = -1;
  let request: AbortController | undefined;
  let activeEditor: (() => void) | undefined,
    editorOwner: AbortController | undefined,
    editorGeneration = 0;
  const tray = surface.drafts.retain<{ restored?: { task: string | null }; capture?: () => { task: string | null } | undefined }>(
    'tray:ordinary', () => ({}));
  let selected: { task: string | null } | undefined;
  tray.capture = () => selected;
  const closeEditor = () => {
    editorGeneration++;
    editorOwner?.abort();
    editorOwner = undefined;
    activeEditor?.();
    activeEditor = undefined;
    selected = undefined;
  };
  const edit = async (task?: CheckInTask) => {
    if (!state) return;
    closeEditor();
    const generation = editorGeneration,
      owner = new AbortController();
    editorOwner = owner;
    try {
      const close = await openTaskEditor(
        {
          get element() { return surface.element; },
          get context() { return surface.context; },
          get scope() { return surface.scope; },
          signal: AbortSignal.any([surface.signal, owner.signal]),
          drafts: surface.drafts,
          get visible() { return surface.visible; },
          onVisibilityChanged: surface.onVisibilityChanged.bind(surface),
          setAppearance: surface.setAppearance.bind(surface)
        },
        ports,
        state,
        task,
        next => { update(next); panel.say('签到任务已保存。', false); },
        t,
        () => { if (generation === editorGeneration) selected = undefined; }
      );
      if (!panel.alive() || owner.signal.aborted || generation !== editorGeneration) {
        close();
        return;
      }
      activeEditor = close;
      selected = { task: task?.id ?? null };
    } catch (error) {
      if (!owner.signal.aborted) throw error;
    }
  };
  const update = (next: CheckInState) => {
    if (
      !panel.alive() ||
      (state && next.revision <= state.revision) ||
      (waiting && next.revision <= waiting.revision)
    )
      return;
    if (dragging) {
      waiting = next;
      return;
    }
    state = next;
    if (visible) draw();
  };
  const rows = new TaskRows(panel, list, locale, {
    edit,
    run: async (task) => {
      update(await ports.runTask(task.id, surface.signal));
      panel.say('签到请求已受理。', false);
    },
    remove: async (task) => {
      const expectedRevision = state?.configurationRevision;
      const message = t('删除「{name}」也会移除该任务的签到计划和凭据。').replace('{name}', () => task.name);
      if (await confirm(panel, message, 'danger', '删除签到任务'))
        update(await ports.deleteTask(task.id, surface.signal, expectedRevision));
    }
  });
  const draw = () => {
    add.disabled = !state;
    const showEmpty = !!state && !state.tasks.length;
    const destination = showEmpty ? empty : heading;
    if (add.parentElement !== destination) {
      add.slot = showEmpty ? 'actions' : '';
      destination.append(add);
    }
    list.hidden = !state?.tasks.length;
    empty.hidden = !!state?.tasks.length;
    bindLocale(t, panel.signal, empty, 'title', () => {
      empty.title = t(state ? '还没有签到任务' : '正在读取签到任务…');
    });
    bindLocale(t, panel.signal, empty, 'description', () => {
      empty.description = state ? t('创建任务后设置游戏、凭据和定时计划。') : '';
    });
    if (!state) return;
    drawnRevision = state.revision;
    list.ids = state.tasks.map((item) => item.id);
    rows.render(state);
  };
  const refresh = async () => {
    const own = ++serial;
    request?.abort();
    const active = new AbortController();
    request = active;
    try {
      const next = await ports.readState(AbortSignal.any([surface.signal, active.signal]));
      if (panel.alive() && own === serial) update(next);
    } catch (error) {
      if (panel.alive() && own === serial)
        panel.say(error instanceof Error ? error.message : String(error), true);
    } finally {
      if (request === active) request = undefined;
    }
  };
  list.addEventListener(
    'dragstart',
    () => {
      dragging = true;
    },
    { signal: surface.signal }
  );
  list.addEventListener(
    'dragend',
    () => {
      dragging = false;
      const next = waiting;
      waiting = undefined;
      if (next) update(next);
    },
    { signal: surface.signal }
  );
  list.addEventListener(
    'nexus-reorder',
    (event) => {
      void panel.run(async () => {
        const ids = (event as CustomEvent<{ ids: string[] }>).detail.ids;
        if (
          state &&
          ids.length === state.tasks.length &&
          new Set(ids).size === ids.length &&
          ids.every((id) => state!.tasks.some((task) => task.id === id))
        )
          update(await ports.reorderTasks(ids, surface.signal, state.configurationRevision));
      });
    },
    { signal: surface.signal }
  );
  let unsubscribe: (() => void) | undefined;
  const observe = () => {
    unsubscribe?.();
    unsubscribe = visible ? ports.subscribe(() => { if (panel.alive() && visible) void refresh(); }) : undefined;
  };
  const visibility = surface.onVisibilityChanged((value) => {
    visible = value;
    request?.abort();
    serial++;
    observe();
    if (value) {
      if (state && drawnRevision !== state.revision) draw();
      void refresh();
    }
  });
  draw();
  observe();
  if (tray.restored && state) {
    const { task } = tray.restored;
    delete tray.restored;
    const existing = state.tasks.find(item => item.id === task);
    if (task === null || existing) void panel.run(() => edit(existing));
  }
  if (visible) void refresh();
  return () => {
    serial++;
    unsubscribe?.();
    request?.abort();
    rows.dispose();
    closeEditor();
    visibility();
    panel.cleanup();
  };
}

export function createExtension(ports?: CheckInPorts): FrontendExtension {
  return {
    extensionId: 'game-checkin',
    sdkVersion,
    contractFingerprint,
    async activate(context) {
      const prepared = ports ? await ports.readState(context.scope.signal) : undefined;
      context.scope.signal.throwIfAborted();
      const t = localize(context, english);
      context.registerRoute({
        id: 'game-checkin.tasks',
        path: '/plugin/game-checkin/tasks',
        get label() { return t('签到'); },
        mount: (surface) => mountPage(surface, t, context.locale ?? 'zh-CN', ports, prepared)
      });
      context.registerSurface({
        id: 'game-checkin.navigation',
        target: 'application.navigation',
        mount(surface) {
          const link = document.createElement('a');
          link.href = '/plugin/game-checkin/tasks';
          bindLocale(t, surface.signal, link, 'textContent', () => {
            link.textContent = t('签到');
          });
          surface.element.append(link);
          return () => link.remove();
        }
      });
    }
  };
}
export function createFrontend(transport: FrontendTransport): FrontendExtension {
  return createExtension(transportPorts(transport));
}
export default createExtension();
