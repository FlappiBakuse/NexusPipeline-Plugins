import type { ExtensionSurface, UiElement } from '@nexuspipeline/extension-sdk';
import { button, createPanel, type Panel } from '../../../frontend-ui/src/elements.js';
import { createModal, type PluginModal } from '../../../frontend-ui/src/elements.js';
import { bindLocale, type Translate } from '../../../frontend-ui/src/localize.js';
import type { CheckInPorts, CheckInState, CheckInTask, TaskDraft, SecretAction } from './ports.js';
import { CredentialFields } from './credential-fields.js';
import { gameSettingsEntry, taskBasicFields, taskGameFields, taskSchedules } from './task-fields.js';
import { createIdentity } from '../../../frontend-ui/src/transport-invalidations.js';
import { draftPresentation } from '../../../frontend-ui/src/draft-presentation.js';
import { credentialDraft, discardDraftLogins, editorDraft, openDraft, ordinaryTask } from './editor-draft.js';
import { observeOperation, type Observation } from '../../../frontend-ui/src/operation-observer.js';

export async function openTaskEditor(
  surface: ExtensionSurface,
  ports: CheckInPorts,
  state: CheckInState,
  task: CheckInTask | undefined,
  saved: (next: CheckInState) => void,
  t: Translate,
  onClose: () => void
) {
  const { scope, state: retained } = editorDraft(surface.drafts, task?.id, ports);
  const presentation = draftPresentation(scope, !!task, t);
  let visible = surface.visible,
    modal: PluginModal | undefined,
    credentials: CredentialFields | undefined,
    showPage: ((visible: boolean) => void) | undefined,
    observeVisibility: ((visible: boolean) => void) | undefined;
  const visibility = surface.onVisibilityChanged((value) => {
    visible = value;
    if (!value) showPage?.(false);
    modal?.setVisible(value);
    if (value) showPage?.(true);
    if (!value) presentation.detach(); else if (modal) presentation.attach(modal.body, true);
    observeVisibility?.(value);
  });
  let editor;
  try {
    editor = await openDraft(scope, retained, ports, state, task);
  } catch (error) {
    visibility();
    throw error;
  }
  if (surface.signal.aborted) {
    visibility();
    return () => {};
  }
  const taskDraft = editor.task ?? task;
  let closed = false, loginSettlement: Promise<void> | undefined;
  const releaseEditor = () => {
    if (scope.signal.aborted || retained.busy || retained.pending) return;
    if (presentation.modified) {
      if (loginSettlement) {
        retained.discardLogins = { settled: loginSettlement };
        void discardDraftLogins(retained, ports).catch(() => console.error('checkin_editor_cleanup_unavailable'));
      }
      return;
    }
    const id = retained.editor?.editorSessionId;
    retained.editor = undefined;
    retained.draft = undefined; retained.baseline = undefined; retained.gamePage = undefined;
    if (id) void (loginSettlement ?? Promise.resolve()).then(() => ports.closeEditor(id))
      .catch(() => console.error('checkin_editor_cleanup_unavailable'));
  };
  const cleanup = () => {
    if (closed) return;
    closed = true;
    retained.gamePage = undefined;
    retained.scheduleExpanded = undefined;
    onClose();
    visibility();
    if (credentials?.dispose()) loginSettlement = credentials.waitForPending();
    releaseEditor();
  };
  const title = taskDraft ? '编辑签到任务' : '新建签到任务';
  const owner = createPanel(surface, title, t);
  owner.drafts = scope;
  owner.card.classList.add('checkin-modal-owner');
  owner.card.querySelector('h3')?.remove();
  owner.body.hidden = true;
  modal = createModal(
    owner,
    title,
    false,
    cleanup,
    () => {
      cleanup();
      owner.cleanup();
    },
    visible
  );
  const dialog = modal;
  dialog.element.className = 'checkin-editor';
  dialog.body.className = 'checkin-edit-body';
  const panel = { ...owner, confirmationHost: dialog.body, signal: dialog.signal, alive: () => dialog.alive() && !closed && visible };
  panel.run = async (action) => {
    if (!panel.alive()) return;
    try {
      await action();
    } catch (error) {
      if (panel.alive()) owner.say(error instanceof Error ? error.message : '签到任务保存失败。', true);
    }
  };
  dialog.body.prepend(owner.status);
  const draft: TaskDraft = retained.draft ??= taskDraft
    ? {
        id: taskDraft.id,
        name: taskDraft.name,
        remark: taskDraft.remark,
        enabled: taskDraft.enabled,
        games: structuredClone(taskDraft.games),
        schedules: structuredClone(taskDraft.schedules),
        notification: structuredClone(taskDraft.notification)
      }
    : {
        name: '',
        remark: '',
        enabled: true,
        games: {},
        schedules: [],
        notification: { enabled: false, notificationTaskIds: [] }
      };
  retained.baseline ??= structuredClone(draft);
  const taskConflict = () =>
    draft.id !== undefined &&
    retained.baseRevision !== undefined &&
    retained.baseRevision !== state.configurationRevision &&
    (!taskDraft || JSON.stringify(ordinaryTask(taskDraft)) !== JSON.stringify(ordinaryTask(retained.baseline!)));
  if (taskConflict()) {
    owner.say('签到任务已被其他端修改，草稿已保留，请核对后重新编辑。', true);
  }
  const credentialsDraft = credentialDraft(scope);
  presentation.edited = () => {
    return JSON.stringify(retained.draft) !== JSON.stringify(retained.baseline) || presentation.state.changed ||
      [...credentialsDraft.inputs.values()].some(value => !!value) ||
      [...credentialsDraft.actions.values()].some(action => action.action !== 'keep') || !!retained.pending;
  };
  credentials = new CredentialFields(panel, ports, editor, false, next => { retained.editor = next; });
  const stopGuard = scope.guardCancel(() => !credentials!.loginPending);
  const pages = taskEditorPages(panel, dialog, title, state, draft, credentials, () => visible,
    () => !retained.busy && !retained.pending, () => { retained.gamePage = pages.showingGames(); update(); },
    retained.baseline.schedules.map(schedule => schedule.id), retained.scheduleExpanded ??= Object.create(null));
  showPage = value => pages.visibility(value, false);
  presentation.attach(dialog.body, visible);
  dialog.signal.addEventListener('abort', () => presentation.detach(), { once: true });
  const feedback = document.createElement('span');
  feedback.setAttribute('role', 'status');
  dialog.footer.append(feedback);
  let observation: Observation = 'checking';
  let observing = false;
  const finish = (next: CheckInState) => {
    retained.pending = undefined;
    scope.settle('saved');
    saved(next);
    if (dialog.alive()) dialog.close('saved');
  };
  const observer = observeOperation(AbortSignal.any([dialog.signal, scope.signal]), () => !!retained.pending && !retained.busy, async signal => {
    const pending = retained.pending!;
    if (retained.observing) { await retained.observing; return; }
    retained.observing = (async () => {
      if (!pending.committed) {
        const revision = await ports.readPublication(pending.operationId, signal);
        signal.throwIfAborted();
        if (revision !== retained.configurationRevision + 1) return;
        pending.committed = true;
        update();
      }
      const next = await ports.readState(signal);
      signal.throwIfAborted();
      if (next.configurationRevision <= retained.configurationRevision) return;
      finish(next);
    })();
    try { await retained.observing; } finally { retained.observing = undefined; }
  }, phase => { observation = phase; update(); });
  observeVisibility = observer.setVisible;
  const save = button(panel, dialog.footer, '保存', async () => {
    if (retained.busy || retained.pending) return;
    if (taskConflict()) {
      owner.say('签到任务已被其他端修改，草稿已保留，请核对后重新编辑。', true);
      return;
    }
    if (!validate(draft, state)) {
      pages.showMissingGames();
      return;
    }
    const command = structuredClone(draft);
    let secrets: Record<string, SecretAction> = {};
    retained.busy = true;
    update();
    try {
      await credentials!.waitForPending();
      if (ports.prepareSave)
        credentials!.synchronize(await ports.prepareSave(editor.editorSessionId, dialog.signal));
      secrets = credentials!.prepare();
      retained.pending = { operationId: createIdentity(), committed: false };
      const next = await ports.saveTask(retained.pending.operationId, command, editor.editorSessionId, secrets, scope.signal);
      scope.signal.throwIfAborted();
      if (next.configurationRevision <= retained.configurationRevision) {
        retained.pending.committed = true;
        credentials!.clearPlaintext();
      } else {
        finish(next);
      }
    } catch (error) {
      const uncertain = !!retained.pending && (error as { uncertain?: boolean }).uncertain === true;
      if (uncertain) credentials!.clearPlaintext();
      if (!uncertain) retained.pending = undefined;
      if (!closed && !uncertain) owner.say(error instanceof Error ? error.message : '签到任务保存失败。', true);
    } finally {
      for (const secret of Object.values(secrets)) if (secret.value !== undefined) secret.value = '';
      retained.busy = false;
      if (closed) releaseEditor();
      scope.changed();
    }
  }, panel.signal) as UiElement<'nexus-button'>;
  save.dataset.action = 'save';
  save.tone = 'info';
  const cancel = button(panel, dialog.footer, '取消', () => {
    if (scope.canCancel()) { scope.settle('cancel'); dialog.close('cancel'); }
  }, panel.signal) as UiElement<'nexus-button'>;
  const back = button(panel, dialog.footer, '返回上级', pages.back, panel.signal);
  cancel.classList.add('checkin-secondary-action');
  back.classList.add('checkin-secondary-action');
  dialog.element.append(dialog.footer);
  let feedbackLabel = '';
  let saveLabel = '保存';
  bindLocale(panel.t, panel.signal, feedback, 'textContent', () => { feedback.textContent = feedbackLabel ? panel.t(feedbackLabel) : ''; });
  bindLocale(panel.t, panel.signal, save, 'textContent', () => { save.textContent = panel.t(saveLabel); });
  const update = () => {
    if (!dialog.alive()) return;
    const settings = pages.showingGames();
    const pending = retained.pending;
    const checking = !!pending && observation === 'checking';
    const nextSave = retained.busy ? '正在保存…' : checking ? pending.committed ? '正在刷新…' : '正在确认…' : '保存';
    const nextFeedback = !pending || checking || retained.busy ? '' : observation === 'offline' ? '等待连接…' :
      observation === 'permission' ? '恢复读取权限后将继续确认。' : pending.committed ? '签到任务已保存，列表等待更新。' : '保存结果待确认，草稿已保留。';
    if (nextSave !== saveLabel) save.textContent = panel.t(saveLabel = nextSave);
    if (nextFeedback !== feedbackLabel) feedback.textContent = (feedbackLabel = nextFeedback) ? panel.t(feedbackLabel) : '';
    save.hidden = cancel.hidden = settings;
    back.hidden = !settings;
    save.busy = visible && (retained.busy || checking);
    save.disabled = !!pending && !save.busy;
    cancel.disabled = !scope.canCancel();
    dialog.element.locked = retained.busy;
    dialog.body.inert = retained.busy || !!pending;
    const shouldObserve = !!pending && !retained.busy;
    if (shouldObserve !== observing) { observing = shouldObserve; observer.resume(); }
  };
  const stop = scope.onChanged(update);
  const invalidations = ports.subscribe(observer.wake);
  const settlement = scope.onSettled(reason => { if (reason === 'saved') dialog.close('saved'); });
  dialog.signal.addEventListener('abort', () => { stopGuard(); stop(); invalidations(); settlement(); }, { once: true });
  update();
  if (retained.gamePage) pages.openGames();
  observer.setVisible(visible);
  return dialog.close;
}

function taskEditorPages(panel: Panel, dialog: PluginModal, title: string, state: CheckInState, draft: TaskDraft,
  credentials: CredentialFields, visible: () => boolean, canEdit: () => boolean, changed: () => void, scheduleBaseline: string[],
  scheduleExpanded: Record<string, boolean>) {
  const editorId = createIdentity(), url = window.location.href;
  let inGames = false, returning = false, parentScroll = 0, restoreFocus = false, credentialVisible = false;
  const main = document.createElement('div'), details = document.createElement('div');
  main.className = details.className = 'checkin-editor-page';
  details.hidden = true;
  const missing = document.createElement('p');
  missing.id = 'checkin-games-error-' + editorId;
  missing.className = 'checkin-game-error';
  missing.hidden = true;
  missing.setAttribute('role', 'alert');
  bindLocale(panel.t, panel.signal, missing, 'textContent', () => {
    missing.textContent = panel.t('请选择至少一个签到游戏');
  });
  taskBasicFields(panel, main, draft, () => { if (!draft.enabled) clearError(); });
  const entryGroup = document.createElement('div');
  entryGroup.className = 'checkin-game-entry-group';
  main.append(entryGroup);
  const entry = gameSettingsEntry(panel, entryGroup);
  const description = entry.getAttribute('aria-describedby')!;
  entryGroup.append(missing);
  taskSchedules(panel, main, state, draft, scheduleBaseline, scheduleExpanded);
  const firstGame = taskGameFields(panel, details, state, draft, credentials, () => {
    if (hasGames(draft)) clearError();
  });
  dialog.body.append(main, details);
  const { trail, ancestor, current } = gameSettingsBreadcrumb(panel, title, url);

  function clearError() {
    missing.hidden = true;
    entry.setAttribute('aria-describedby', description);
  }

  const focusPage = () => {
    dialog.element.scrollTop = inGames ? 0 : parentScroll;
    (inGames ? (!missing.hidden && firstGame ? firstGame : current) : entry).focus({ preventScroll: true });
    restoreFocus = false;
  };
  const visibility = (value: boolean, leaving: boolean) => {
    const next = value && inGames;
    if (credentialVisible !== next || leaving) {
      credentialVisible = next;
      credentials.visibility(next, leaving);
    }
    if (value && restoreFocus) focusPage();
  };
  const showGames = (next: boolean) => {
    if (inGames === next) return;
    if (next && visible()) parentScroll = dialog.element.scrollTop;
    inGames = next;
    restoreFocus = true;
    details.hidden = !inGames;
    main.hidden = inGames;
    if (inGames) dialog.element.append(trail); else trail.remove();
    dialog.element.title = panel.t(inGames ? '游戏自动签到' : title);
    changed();
    visibility(visible(), !next);
  };
  bindLocale(panel.t, panel.signal, dialog.element, 'title', () => {
    dialog.element.title = panel.t(inGames ? '游戏自动签到' : title);
  });
  const ownsEntry = (state: { checkinEditorView?: string } | null) =>
    window.location.href === url && state?.checkinEditorView === editorId;
  const back = () => {
    if (!inGames || returning || !ownsEntry(history.state)) return;
    returning = true;
    history.back();
  };
  const openGames = () => {
    if (!canEdit() || window.location.href !== url) return;
    if (!ownsEntry(history.state)) history.pushState({ ...history.state, checkinEditorView: editorId }, '');
    showGames(true);
  };
  entry.addEventListener('click', openGames, { signal: panel.signal });
  ancestor.addEventListener('click', (event) => { event.preventDefault(); back(); }, { signal: panel.signal });
  window.addEventListener('popstate', (event) => {
    returning = false;
    showGames(ownsEntry(event.state) && canEdit());
  }, { signal: panel.signal });
  panel.signal.addEventListener('abort', () => {
    if (!returning && ownsEntry(history.state)) history.back();
  }, { once: true });
  return {
    back,
    openGames,
    showingGames: () => inGames,
    visibility,
    showMissingGames() {
      missing.hidden = false;
      entry.setAttribute('aria-describedby', `${description} ${missing.id}`);
      entry.focus();
    }
  };
}

function gameSettingsBreadcrumb(panel: Panel, title: string, url: string) {
  const trail = document.createElement('nav'), list = document.createElement('ol');
  const parent = document.createElement('li'), child = document.createElement('li');
  const ancestor = document.createElement('a'), current = document.createElement('h2');
  trail.slot = 'title';
  trail.className = 'editor-breadcrumb';
  ancestor.href = url;
  current.tabIndex = -1;
  current.setAttribute('aria-current', 'page');
  bindLocale(panel.t, panel.signal, trail, 'labels', () => {
    trail.setAttribute('aria-label', panel.t('任务编辑路径'));
    ancestor.textContent = panel.t(title);
    current.textContent = panel.t('游戏自动签到');
  });
  parent.append(ancestor);
  child.append(current);
  list.append(parent, child);
  trail.append(list);
  return { trail, ancestor, current };
}

function hasGames(draft: TaskDraft): boolean {
  return Object.values(draft.games).some(games => games.length > 0);
}

function validate(draft: TaskDraft, state: CheckInState): boolean {
  const name = draft.name.trim();
  if (!name || name.length > 100) throw new Error('请输入不超过 100 个字符的任务名称');
  if (
    state.tasks.some(
      (item) => item.id !== draft.id && item.name.toLocaleLowerCase() === name.toLocaleLowerCase()
    )
  )
    throw new Error('签到任务名称已存在');
  if (new TextEncoder().encode(draft.remark).length > 512) throw new Error('备注不能超过 512 字节');
  if (draft.enabled && !hasGames(draft)) return false;
  for (const schedule of draft.schedules) {
    const parts = schedule.time.split(':').map(Number);
    if (
      !schedule.days.length ||
      schedule.days.some((day) => !Number.isInteger(day) || day < 0 || day > 6) ||
      new Set(schedule.days).size !== schedule.days.length ||
      !/^\d{2}:\d{2}$/.test(schedule.time) ||
      parts[0] >= 24 ||
      parts[1] >= 60
    )
      throw new Error('请检查计划时间和执行星期');
  }
  draft.name = name;
  draft.remark = draft.remark.trim();
  return true;
}
