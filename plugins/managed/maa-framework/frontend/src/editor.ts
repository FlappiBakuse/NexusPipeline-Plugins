import type { ExtensionSurface, UiElement, EditorDraftScope } from '@nexuspipeline/extension-sdk';
import { button, createPanel, type Panel } from '../../../frontend-ui/src/elements.js';
import { bindLocale, type Translate } from '../../../frontend-ui/src/localize.js';
import type { MaaPorts, MaaEditorState, MaaProfile, MaaSchema } from './ports.js';
import { drawSchema, maskSchemaSecrets } from './schema-view.js';
import { MaaFields } from './maa-fields.js';
import { defaultTasks } from './task-fields.js';
import { MaaImport } from './maa-import.js';
import { MaaSave } from './maa-save.js';
import { draftPresentation } from '../../../frontend-ui/src/draft-presentation.js';
import { secretEdits, MaaSecretDrafts } from './secret-drafts.js';
import { drawRuntime } from './runtime-inputs.js';
import { restoreProfile, ordinaryProfile } from './ordinary-profile.js';
import { MaaSources } from './maa-sources.js';

export class MaaEditor {
  private readonly panel: Panel;
  private readonly presentation;
  private view: Panel;
  private renderOwner = new AbortController();
  private readonly fields: MaaFields;
  private readonly output = document.createElement('pre');
  private readonly secrets;
  private readonly draft;
  private readonly visibility: () => void;
  private readonly imports: MaaImport;
  private visible: boolean;
  private reading = true;
  private readonly saver: MaaSave;
  private syncSave?: () => void;

  constructor(
    private readonly surface: ExtensionSurface,
    private readonly ports: MaaPorts,
    t: Translate
  ) {
    const retained = editorDraft(surface.drafts);
    this.draft = retained.state; this.secrets = retained.secrets;
    this.panel = createPanel(surface, 'MaaFramework', t);
    this.presentation = draftPresentation(surface.drafts, !!this.draft.profile?.revision, t);
    this.presentation.attach(this.panel.body, surface.visible);
    this.panel.signal.addEventListener('abort', () => this.presentation.detach(), { once: true });
    this.panel.card.classList.add('maa-editor');
    this.view = this.panel;
    this.saver = new MaaSave(this.panel, surface, ports, this.secrets, () => this.draft.editor?.isDraft === true,
      () => this.syncSave?.(), fields => {
        if (fields && this.draft.profile) Object.assign(this.draft.profile, {
          revision: fields.revision, protectedInputs: fields.protectedInputs
        });
        maskSchemaSecrets(this.panel.body);
        this.secrets.refresh();
        this.draft.preview = undefined;
        this.draft.previewProfile = '';
      });
    this.fields = new MaaFields(this.panel, () => this.changed(false));
    this.imports = new MaaImport(
      this.panel,
      ports,
      this.output,
      () => this.draft.profile!,
      () => this.draft.version,
      (version) => this.current(version),
      () => this.fields.check(),
      (profile) => {
        const replaced = this.draft.profile !== profile;
        this.draft.profile = profile;
        if (replaced) { this.fields.clear(); maskSchemaSecrets(this.panel.body); }
        this.changed(replaced);
      }
    );
    this.visible = surface.visible;
    this.output.className = 'maa-output';
    this.panel.card.append(this.output);
    this.visibility = surface.onVisibilityChanged((value) => {
      this.visible = value;
      if (!value) { maskSchemaSecrets(this.panel.body); this.presentation.detach(); }
      else { this.presentation.attach(this.panel.body, true); this.draw(); }
      this.saver.visibility(value);
    });
    this.draw();
    const stop = surface.drafts.onParentSaved(() => this.panel.say('实例定义已保存，当前项目草稿已保留。', false));
    const changed = surface.drafts.onChanged(() => { this.syncSave?.(); this.saver.wake(); });
    this.panel.signal.addEventListener('abort', () => { stop(); changed(); }, { once: true });
    void this.panel.run(async () => {
      try { await this.start(); }
      finally { this.reading = false; if (this.panel.alive() && !this.draft.editor) this.draw(); }
    });
    this.saver.visibility(this.visible);
  }
  private async start(): Promise<void> {
    if (this.draft.profile && this.draft.editor) { this.draw(); return; }
    const next = await this.ports.readEditor(this.surface.context, this.panel.signal);
    if (!this.panel.alive()) return;
    if (!next) {
      if (this.visible) this.panel.say('当前编辑区没有 Maa 配置', false);
      return;
    }
    this.draft.editor = next;
    this.presentation.existing = !!next.profile.revision && next.profile.revision !== '0';
    this.draft.profile = structuredClone(next.profile);
    this.draft.sources.id = next.sourceId || '';
    this.draft.sources.confirmed = !!this.draft.profile.revision && this.draft.profile.revision !== '0';
    this.imports.initialize(next.mode === 'binding' && (!next.isDraft || this.draft.sources.confirmed));
    if (next.packageRoot && next.packageRoot.toLowerCase() !== this.draft.profile.packageRoot.toLowerCase())
      this.resetRoot(next.packageRoot);
    const restored = this.draft.restored;
    if (restored && restored.profile.packageRoot === this.draft.profile.packageRoot) {
      this.draft.profile = restoreProfile(restored.profile, this.draft.profile);
      this.draft.sources.id = restored.source;
      this.draft.sources.confirmed = restored.confirmed;
      this.draft.preset = restored.preset;
      this.draft.advanced = restored.advanced;
      this.draft.version++;
      this.draft.restored = undefined;
      this.ports.publishDraft(this.surface.context, this.draft.profile, restored.source);
      this.draw();
      await this.discover(true);
      return;
    }
    this.draft.restored = undefined;
    this.draw();
    if (next.mode === 'script' || next.isDraft && !this.draft.sources.confirmed) await this.discover(false);
  }
  private resetRoot(root: string): void {
    maskSchemaSecrets(this.panel.body);
    const profile = this.draft.profile!;
    profile.packageRoot = root;
    profile.sourceBinding = profile.sourceSnapshot = null;
    profile.dependencyLock = profile.runtimeInputs = null;
    profile.authorizedFingerprint = '';
    profile.nativeDirectory = '';
    profile.nativeVersion = '';
    this.draft.schema = undefined;
    this.draft.sources.discovery = undefined;
    this.draft.sources.id = '';
    this.draft.sources.confirmed = false;
    this.fields.clear();
    this.changed(false);
  }
  private changed(redraw: boolean): void {
    if (!this.draft.profile) return;
    this.draft.version++;
    this.draft.preview = undefined;
    this.draft.previewProfile = '';
    this.imports.invalidate();
    this.output.textContent = '';
    this.ports.publishDraft(this.surface.context, this.draft.profile, this.draft.sources.id);
    if (redraw) this.draw();
  }
  private current(version: number): boolean {
    if (!this.panel.alive() || this.surface.drafts.signal.aborted) return false;
    if (version !== this.draft.version) throw Error('草稿已变化，请重新执行此操作');
    this.fields.check();
    return true;
  }
  private async discover(restoring: boolean): Promise<void> {
    if (!this.draft.profile?.packageRoot) return;
    const version = this.draft.version,
      profile = this.draft.profile;
    const path =
      restoring || this.draft.advanced || (this.draft.sources.discovery?.interfaceCandidates.length && this.draft.sources.confirmed)
        ? profile.interfacePath
        : profile.sourceBinding?.interfaceRelativePath || '';
    const next = await this.ports.discover(profile.packageRoot, path, this.panel.signal);
    if (!this.current(version)) return;
    if (restoring) this.draft.sources.discovery = next;
    else this.draft.sources.accept(profile, next);
    if (restoring && profile.sourceBinding) {
      const inspected = await this.ports.inspect(structuredClone(profile), this.panel.signal);
      if (!this.current(version)) return;
      this.draft.schema = inspected.schema ?? next.schema;
    } else this.draft.schema = next.schema;
    this.draw();
    this.ports.publishDraft(this.surface.context, profile, this.draft.sources.id);
  }

  private draw(): void {
    this.syncSave = undefined;
    this.renderOwner.abort();
    this.renderOwner = new AbortController();
    this.secrets.begin();
    const signal = AbortSignal.any([this.panel.signal, this.renderOwner.signal]);
    const panel = { ...this.panel, signal, alive: () => this.panel.alive() && !signal.aborted };
    this.view = panel;
    this.fields.begin(signal);
    const { profile, editor } = this.draft;
    panel.body.replaceChildren();
    if (!profile || !editor) {
      if (this.reading) {
        const spinner = document.createElement('nexus-spinner') as UiElement<'nexus-spinner'>;
        spinner.label = panel.t('正在读取 Maa 配置…');
        panel.body.append(spinner);
      }
      return;
    }
    if (editor.providerId !== 'maa-framework') {
      return;
    }
    const fields = document.createElement('div');
    fields.className = 'maa-fields';
    panel.body.append(fields);
    if (editor.mode === 'script') {
      if (!this.draft.sources.draw(panel, fields, profile, () => this.changed(false), () => this.discover(false))) {
        this.scriptActions();
        this.projectActions();
        return;
      }
      if (!this.draft.advanced) {
        this.scriptActions();
        this.projectActions();
        return;
      }
    }
    else if (this.draft.sources.discovery) this.draft.sources.draw(panel, fields, profile, () => this.changed(false), () => this.discover(false));
    this.imports.draw(panel, fields, editor);
    drawRuntime(panel, fields, profile, redraw => this.changed(redraw === true));
    if (this.draft.schema)
      drawSchema(
        panel,
        fields,
        this.draft.schema,
        profile,
        (redraw) => this.changed(redraw === true),
        this.secrets,
        () => this.visible && this.draft.profile === profile,
        this.fields,
        {
          name: this.draft.preset,
          select: (value) => {
            this.draft.preset = value;
            this.draft.version++;
          }
        },
        editor.mode !== 'script'
      );
    if (editor.mode === 'script') this.scriptActions();
    this.projectActions();
    this.output.hidden = false;
  }
  private scriptActions(): void {
    const actions = document.createElement('div');
    actions.className = 'maa-actions';
    this.panel.body.append(actions);
    button(this.view, actions, '高级设置', () => {
      this.draft.advanced = !this.draft.advanced;
      this.draw();
    }, this.view.signal);
    button(this.view, actions, '重新查找来源', () => this.discover(false), this.view.signal);
    this.output.hidden = false;
  }
  private projectActions(): void {
    const panel = this.view,
      actions = document.createElement('div');
    actions.className = 'maa-actions';
    panel.body.append(actions);
    button(panel, actions, '读取项目', () => this.inspect(), panel.signal);
    button(panel, actions, '只读执行预览', () => this.executionPreview(), panel.signal);
    button(panel, actions, '应用所选预设到草稿', () => this.applyPreset(), panel.signal);
    button(panel, actions, '载入项目默认勾选任务', () => {
      this.fields.check();
      if (!this.draft.schema) throw Error('请先读取项目');
      defaultTasks(this.draft.schema, this.draft.profile!);
      this.fields.clear();
      this.changed(true);
    }, panel.signal);
    button(panel, actions, '预览显式导入', () => this.imports.preview(), panel.signal);
    button(panel, actions, '使用已预览映射', () => this.imports.apply(), panel.signal);
    const otherActions = Array.from(actions.children) as HTMLElement[];
    const label = this.draft.editor?.isDraft ? '保留到草稿' : this.draft.editor?.mode === 'script' ? '保存脚本项目配置' : '保存用户配置';
    const save = button(panel, actions, label, () => this.save(), panel.signal) as UiElement<'nexus-button'>;
    save.dataset.action = 'save';
    const retry = button(panel, actions, '重试保存 Maa 配置', () => this.saver.resolve('retry'), panel.signal) as UiElement<'nexus-button'>;
    const recover = button(panel, actions, '完成 Maa 配置保存', () => this.saver.resolve('recover'), panel.signal) as UiElement<'nexus-button'>;
    const feedback = document.createElement('span');
    feedback.className = 'maa-save-status';
    feedback.setAttribute('role', 'status');
    actions.append(feedback);
    const affected = [...Array.from(panel.body.children).filter(node => node !== actions), ...otherActions] as HTMLElement[];
    let previous = '';
    this.syncSave = () => {
      if (!panel.alive()) return;
      const { action, writing, uncertain, observation, next } = this.saver;
      const checking = uncertain && observation === 'checking' && !action;
      save.busy = this.visible && (action === 'save' && writing || checking);
      save.disabled = uncertain && !save.busy;
      retry.hidden = next !== 'retry';
      recover.hidden = next !== 'recover';
      retry.busy = this.visible && action === 'retry' && writing;
      recover.busy = this.visible && action === 'recover' && writing;
      retry.disabled = recover.disabled = observation === 'offline' || observation === 'permission';
      affected.forEach(element => { element.inert = uncertain || writing; });
      bindLocale(panel.t, panel.signal, save, 'textContent', () => {
        save.textContent = panel.t(action === 'save' && writing ? '正在保存…' : checking ? '正在确认…' : label);
      });
      bindLocale(panel.t, panel.signal, retry, 'textContent', () => { retry.textContent = panel.t(retry.busy ? '正在保存…' : '重试保存 Maa 配置'); });
      bindLocale(panel.t, panel.signal, recover, 'textContent', () => { recover.textContent = panel.t(recover.busy ? '正在恢复保存…' : '完成 Maa 配置保存'); });
      const message = !uncertain || checking || writing ? '' : observation === 'offline' ? '等待连接…' :
        observation === 'permission' ? '恢复读取权限后将继续确认。' : next === 'recover' ? 'Maa 保存仍待确认，可完成原保存。' : '保存结果待确认，草稿已保留。';
      if (previous !== message) {
        previous = message;
        bindLocale(panel.t, panel.signal, feedback, 'textContent', () => { feedback.textContent = message ? panel.t(message) : ''; });
      }
    };
    this.syncSave();
  }
  private async inspect(): Promise<void> {
    this.fields.check();
    const version = this.draft.version;
    const result = await this.ports.inspect(structuredClone(this.draft.profile!), this.panel.signal);
    if (this.current(version)) {
      this.draft.schema = result.schema;
      if (result.profile) {
        maskSchemaSecrets(this.panel.body);
        this.draft.profile = result.profile;
        this.draft.sources.confirmed = true;
        this.fields.clear();
        this.changed(false);
      }
      if (result.discovery) this.draft.sources.accept(this.draft.profile!, result.discovery);
      this.draw();
    }
  }
  private async applyPreset(): Promise<void> {
    this.fields.check();
    if (!this.draft.preset) throw Error('请先选择预设');
    const version = this.draft.version,
      name = this.draft.preset;
    const next = await this.ports.applyPreset(structuredClone(this.draft.profile!), name, this.panel.signal);
    if (this.current(version) && name === this.draft.preset) {
      maskSchemaSecrets(this.panel.body);
      this.draft.profile = next;
      this.fields.clear();
      this.changed(true);
    }
  }
  private async executionPreview(): Promise<void> {
    this.fields.check();
    const version = this.draft.version,
      profile = structuredClone(this.draft.profile!);
    const result = await this.ports.preview(profile, this.panel.signal);
    if (this.current(version)) {
      this.draft.preview = result;
      this.draft.previewProfile = JSON.stringify(profile);
      this.output.textContent = JSON.stringify(result, null, 2);
    }
  }
  private async save(): Promise<void> {
    if (this.saver.locked) return;
    this.fields.check();
    if (this.draft.preview === undefined || this.draft.previewProfile !== JSON.stringify(this.draft.profile))
      throw Error('请先预览当前配置');
    const profile = structuredClone(this.draft.profile!),
      source = this.draft.sources.id,
      version = this.draft.version;
    await this.saver.save(
      profile,
      source,
      () =>
        this.visible && this.current(version) && source === this.draft.sources.id && this.draft.previewProfile === JSON.stringify(profile),
      () => secretEdits(this.secrets)
    );
  }
  dispose(): void {
    this.visibility();
    this.renderOwner.abort();
    maskSchemaSecrets(this.panel.body);
    this.output.textContent = '';
    this.panel.cleanup();
    if (!this.draft.version && !this.presentation.modified && !this.saver.uncertain && this.surface.drafts.canCancel())
      this.surface.drafts.settle('disposed');
    void this.ports.close?.();
  }
}

type OrdinaryEditor = { profile: ReturnType<typeof ordinaryProfile>; source: string; confirmed: boolean; preset: string; advanced: boolean };

interface EditorDraft {
  editor?: MaaEditorState;
  profile?: MaaProfile;
  schema?: MaaSchema;
  sources: MaaSources;
  preset: string;
  preview?: unknown;
  previewProfile: string;
  version: number;
  advanced: boolean;
  restored?: OrdinaryEditor;
}

function editorDraft(scope: EditorDraftScope) {
  const state = scope.retain<EditorDraft>('editor', () => {
    const tray = scope.retain<{ restored?: OrdinaryEditor; capture?: () => OrdinaryEditor | undefined }>('tray:ordinary', () => ({}));
    const state: EditorDraft = { sources: new MaaSources(), preset: '', previewProfile: '', version: 0, advanced: false,
      restored: tray.restored };
    delete tray.restored;
    tray.capture = () => state.restored ?? (state.profile && (state.version || state.advanced) ? {
      profile: ordinaryProfile(state.profile, state.schema), source: state.sources.id, confirmed: state.sources.confirmed,
      preset: state.preset, advanced: state.advanced
    } : undefined);
    return state;
  });
  const secrets = scope.protect('secrets', () => new MaaSecretDrafts(), value => value.clear());
  return { state, secrets };
}
