import type { ExtensionSurface } from '@nexuspipeline/extension-sdk';
import { draftPresentation } from '../../../frontend-ui/src/draft-presentation.js';
import { confirm, type Panel } from '../../../frontend-ui/src/elements.js';
import type { MaaPorts, MaaProfile } from './ports.js';
import type { MaaProtectedEdit, MaaSecretDrafts } from './secret-drafts.js';

export class MaaSave {
  private readonly state;

  constructor(
    private readonly panel: Panel,
    private readonly surface: ExtensionSurface,
    private readonly ports: MaaPorts,
    private readonly secrets: MaaSecretDrafts,
    private readonly isDraft: () => boolean,
    private readonly changed: () => void,
    private readonly updateSavedFields: (fields: Pick<MaaProfile, 'revision' | 'protectedInputs'>) => void
  ) {
    this.state = surface.drafts.retain('save', () => {
      const state = { active: false, writing: false };
      surface.drafts.guardCancel(() => !state.active);
      return state;
    });
  }

  get locked(): boolean { return this.state.active; }
  get writing(): boolean { return this.state.writing; }

  async save(profile: MaaProfile, source: string, current: () => boolean,
    protectedInputs: () => readonly MaaProtectedEdit[]): Promise<void> {
    if (this.locked) return;
    this.state.active = true;
    this.changed();
    try {
      if (!await confirm(this.panel, this.panel.t(
        'Agent / pretask 是项目代码，进程隔离不是文件沙箱。请核对预览后确认授权并保存此 Maa 配置。'
      ), 'neutral', '确认')) return;
      if (!current()) throw Error('请先预览当前配置');
      this.state.writing = true;
      this.changed();
      this.secrets.markSubmitted();
      const signal = this.surface.drafts.signal;
      await this.ports.saveBinding(this.surface.context, profile, source, signal, protectedInputs());
      signal.throwIfAborted();
      this.secrets.confirmSaved();
      this.updateSavedFields(profile);
      draftPresentation(this.surface.drafts, true, this.panel.t).saved();
      this.panel.say(this.isDraft() ? '已保留到草稿，保存账号后生效。' : '已保存', false);
    } catch (error) {
      this.secrets.notAccepted();
      throw error;
    } finally {
      this.state.active = this.state.writing = false;
      this.changed();
      this.surface.drafts.changed();
    }
  }
}
