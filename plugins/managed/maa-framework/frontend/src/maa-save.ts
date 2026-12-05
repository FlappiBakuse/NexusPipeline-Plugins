import type { ExtensionSurface } from '@nexuspipeline/extension-sdk';
import { draftPresentation } from '../../../frontend-ui/src/draft-presentation.js';
import { confirm, type Panel } from '../../../frontend-ui/src/elements.js';
import { observeOperation, type Observation } from '../../../frontend-ui/src/operation-observer.js';
import type { MaaPorts, MaaProfile, MaaSaveOutcome } from './ports.js';
import type { MaaProtectedEdit, MaaSecretDrafts } from './secret-drafts.js';

type Action = 'save' | 'retry' | 'recover';
type State = { action?: Action; writing: boolean; uncertain: boolean; next?: 'retry' | 'recover'; read?: Promise<void> };

export class MaaSave {
  private readonly state;
  private readonly observer;
  observation: Observation = 'checking';

  constructor(
    private readonly panel: Panel,
    private readonly surface: ExtensionSurface,
    private readonly ports: MaaPorts,
    private readonly secrets: MaaSecretDrafts,
    private readonly isDraft: () => boolean,
    private readonly changed: () => void,
    private readonly updateSavedFields: (fields?: Pick<MaaProfile, 'revision' | 'protectedInputs'>) => void
  ) {
    this.state = surface.drafts.retain('save', () => {
      const state: State = { writing: false, uncertain: false };
      surface.drafts.guardCancel(() => !state.action && !state.uncertain);
      return state;
    });
    const signal = AbortSignal.any([panel.signal, surface.drafts.signal]);
    this.observer = observeOperation(signal, () => this.uncertain && !this.action, async reading => {
      if (this.state.read) { try { await this.state.read; } finally { this.changed(); } return; }
      if (!ports.readSave) return;
      this.state.read = (async () => {
        const outcome = await ports.readSave!(reading);
        reading.throwIfAborted();
        this.accept(outcome);
      })();
      try { await this.state.read; }
      finally { this.state.read = undefined; this.changed(); }
    }, phase => { this.observation = phase; this.changed(); });
    const stop = ports.subscribe?.(this.observer.wake);
    if (stop) signal.addEventListener('abort', stop, { once: true });
  }

  get uncertain(): boolean { return this.state.uncertain; }
  get action(): Action | undefined { return this.state.action; }
  get writing(): boolean { return this.state.writing; }
  get next(): 'retry' | 'recover' | undefined { return this.state.next; }
  get locked(): boolean { return !!this.action || this.uncertain; }

  visibility(visible: boolean) { this.observer.setVisible(visible); }
  wake() { this.observer.wake(); }

  async resolve(action: 'retry' | 'recover'): Promise<void> {
    if (this.action || this.next !== action) return;
    this.state.action = action;
    this.changed();
    try {
      await this.state.read?.catch(() => {});
      if (this.next !== action) return;
      if (!await confirm(this.panel, this.panel.t(action === 'retry' ?
        '授权重新提交原预览中的 Maa 配置。' : '完成上次已授权的 Maa 保存，并保留原输入范围。'), 'neutral', '确认')) return;
      this.state.writing = true;
      this.changed();
      const signal = this.surface.drafts.signal;
      if (action === 'retry') {
        await this.ports.retrySave!(signal);
        signal.throwIfAborted();
        this.accept(true);
      } else {
        const outcome = await this.ports.finishSave!(signal);
        signal.throwIfAborted();
        this.accept(outcome);
      }
    } catch (error) {
      if (action === 'retry' && (error as { uncertain?: boolean }).uncertain !== true) this.reject();
      else if (action === 'retry') this.state.next = undefined;
      throw error;
    } finally { this.finishAction(); }
  }

  async save(profile: MaaProfile, source: string, current: () => boolean,
    protectedInputs: () => readonly MaaProtectedEdit[]): Promise<void> {
    if (this.locked) return;
    this.state.action = 'save';
    this.changed();
    try {
      if (!(await confirm(this.panel, this.panel.t(
        'Agent / pretask 是项目代码，进程隔离不是文件沙箱。请核对预览后确认授权并保存此 Maa 配置。'
      ), 'neutral', '确认'))) return;
      if (!current()) throw Error('请先预览当前配置');
      this.panel.say('', false);
      this.state.writing = true;
      this.changed();
      this.secrets.markSubmitted();
      await this.ports.saveBinding(this.surface.context, profile, source, this.surface.drafts.signal, protectedInputs());
      this.surface.drafts.signal.throwIfAborted();
      this.accept(true, profile);
    } catch (error) {
      this.state.uncertain = (error as { uncertain?: boolean }).uncertain === true;
      if (!this.uncertain) { this.secrets.notAccepted(); throw error; }
    } finally { this.finishAction(); }
  }

  private accept(outcome: MaaSaveOutcome, profile?: MaaProfile) {
    if (outcome === 'notAccepted') {
      this.reject();
      this.updateSavedFields();
      this.panel.say('原操作确定未被接受，草稿已保留。请重新预览后保存。', false);
    } else if (outcome === true) {
      this.state.uncertain = false;
      this.state.next = undefined;
      this.secrets.confirmSaved();
      this.updateSavedFields(this.ports.savedFields?.() ?? profile);
      draftPresentation(this.surface.drafts, true, this.panel.t).saved();
      this.panel.say(this.isDraft() ? '已保留到草稿，保存账号后生效。' : '已保存', false);
    } else {
      this.state.next = outcome === 'retryable' && this.ports.retrySave ? 'retry'
        : outcome === 'recoveryPending' && this.ports.finishSave ? 'recover' : undefined;
    }
  }

  private reject() {
    this.secrets.notAccepted();
    this.state.uncertain = false;
    this.state.next = undefined;
  }

  private finishAction() {
    this.state.action = undefined;
    this.state.writing = false;
    this.observer.resume();
    this.changed();
    this.surface.drafts.changed();
  }
}
