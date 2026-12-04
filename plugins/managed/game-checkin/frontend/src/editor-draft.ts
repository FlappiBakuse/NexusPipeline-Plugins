import type { EditorDraftScope } from '@nexuspipeline/extension-sdk';
import type { CheckInPorts, CheckInState, CheckInTask, CredentialEditor, SecretAction, TaskDraft } from './ports.js';

interface EditorDraft {
  editor?: CredentialEditor;
  opening?: Promise<CredentialEditor>;
  discardLogins?: { settled: Promise<void>; pending?: Promise<void> };
  draft?: TaskDraft;
  baseline?: TaskDraft;
  baseRevision?: number;
  gamePage?: boolean;
  scheduleExpanded?: Record<string, boolean>;
  configurationRevision: number;
  busy: boolean;
  observing?: Promise<void>;
  pending?: { operationId: string; committed: boolean };
}

type OrdinaryEditor = {
  draft: TaskDraft;
  baseline: TaskDraft;
  configurationRevision?: number;
  gamePage: boolean;
  scheduleExpanded?: Record<string, boolean>;
};

export function ordinaryTask(task: TaskDraft): TaskDraft {
  return {
    ...(task.id === undefined ? {} : { id: task.id }), name: task.name, remark: task.remark, enabled: task.enabled,
    games: Object.fromEntries(Object.entries(task.games).map(([platform, games]) => [platform, [...games]])),
    schedules: task.schedules.map(({ id, days, enabled, time }) => ({ id, days: [...days], enabled, time })),
    notification: { enabled: task.notification.enabled, notificationTaskIds: [...task.notification.notificationTaskIds] }
  };
}

export function editorDraft(parent: EditorDraftScope, id: string | undefined, ports: CheckInPorts) {
  const scope = parent.child(id || 'new');
  const state = scope.retain('editor', () => {
    const tray = scope.retain<{ restored?: OrdinaryEditor; capture?: () => OrdinaryEditor | undefined }>('tray:ordinary', () => ({}));
    const { restored } = tray;
    delete tray.restored;
    const state: EditorDraft = {
      busy: false, configurationRevision: 0, draft: restored?.draft, baseline: restored?.baseline,
      baseRevision: typeof restored?.configurationRevision === 'number' ? restored.configurationRevision : undefined,
      gamePage: restored?.gamePage, scheduleExpanded: restored?.scheduleExpanded
    };
    tray.capture = () => state.draft && state.baseline ? {
      draft: ordinaryTask(state.draft), baseline: ordinaryTask(state.baseline),
      configurationRevision: state.baseRevision ?? (state.configurationRevision || undefined),
      gamePage: !!state.gamePage,
      scheduleExpanded: state.scheduleExpanded && Object.fromEntries(state.draft.schedules
        .filter(({ id }) => Object.hasOwn(state.scheduleExpanded!, id)).map(({ id }) => [id, state.scheduleExpanded![id]]))
    } : undefined;
    scope.guardCancel(() => !state.busy && !state.pending && !state.discardLogins?.pending);
    scope.onSettled(() => {
      if (state.editor) void ports.closeEditor(state.editor.editorSessionId)
        .catch(() => console.error('checkin_editor_cleanup_unavailable'));
    });
    return state;
  });
  return { scope, state };
}

export async function openDraft(scope: EditorDraftScope, state: EditorDraft, ports: CheckInPorts,
  catalog: CheckInState, task?: CheckInTask): Promise<CredentialEditor> {
  await discardDraftLogins(state, ports);
  if (!state.editor) {
    state.busy = true;
    state.opening ??= ports.openEditor(task?.id, scope.signal, catalog.configurationRevision).then(editor => {
      state.editor = editor;
      state.configurationRevision = catalog.configurationRevision;
      state.baseRevision ??= catalog.configurationRevision;
      return editor;
    }).finally(() => { state.busy = false; state.opening = undefined; scope.changed(); });
    await state.opening;
  }
  return state.editor!;
}

export async function discardDraftLogins(state: EditorDraft, ports: CheckInPorts): Promise<void> {
  const cleanup = state.discardLogins, id = state.editor?.editorSessionId;
  if (!cleanup || !id) return;
  cleanup.pending ??= cleanup.settled.then(() => ports.discardEditorLogins(id)).then(editor => {
    state.editor = editor;
    state.discardLogins = undefined;
  }).finally(() => { cleanup.pending = undefined; });
  await cleanup.pending;
}

export function credentialDraft(scope: EditorDraftScope) {
  return scope.protect('credentials', () => ({ inputs: new Map<string, string>(), actions: new Map<string, SecretAction>(),
    candidates: new Map<string, SecretAction>() }), draft => {
    for (const key of draft.inputs.keys()) draft.inputs.set(key, '');
    for (const action of draft.actions.values()) if (action.value !== undefined) action.value = '';
    draft.inputs.clear(); draft.actions.clear(); draft.candidates.clear();
  });
}

export function credentialActions(inputs: ReadonlyMap<string, string>, actions: ReadonlyMap<string, SecretAction>,
  editor: CredentialEditor): Record<string, SecretAction> {
  const prepared: Record<string, SecretAction> = Object.fromEntries(
    Object.entries(editor.fields).map(([id, field]) => [
    id,
    { action: 'keep', fieldGeneration: field.fieldGeneration }
    ])
  );
  Object.assign(prepared, Object.fromEntries(actions));
  for (const [id, value] of inputs)
    if (value)
    prepared[id] = {
      action: 'set',
      value,
      fieldGeneration: editor.fields[id]?.fieldGeneration || 0
    };
  return prepared;
}
