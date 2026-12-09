import { createIdentity } from '../../../frontend-ui/src/transport-invalidations.js';
import { choice, confirm, field, type Panel } from '../../../frontend-ui/src/elements.js';
import type { MaaEditorState, MaaPorts, MaaProfile } from './ports.js';

type ImportDraft = { kind: string; path: string; instance: string; mode: 'new' | 'overwrite' };

export class MaaImport {
  private readonly state;
  private inputs?: { path: HTMLElement; instance: HTMLElement; signal: AbortSignal };

  constructor(
    private readonly panel: Panel,
    private readonly ports: MaaPorts,
    private readonly output: HTMLElement,
    private readonly profile: () => MaaProfile,
    private readonly version: () => number,
    private readonly current: (version: number) => boolean,
    private readonly check: () => void,
    private readonly applyProfile: (profile: MaaProfile) => void
  ) {
    this.state = panel.drafts.retain('import', () => {
      const tray = panel.drafts.child('import').retain<{ restored?: ImportDraft; capture?: () => ImportDraft }>('tray:ordinary', () => ({}));
      const state = { kind: 'mxu', path: '', instance: '', mode: 'new' as ImportDraft['mode'],
        generation: 0, initialized: !!tray.restored,
        preview: undefined as { profile: MaaProfile; version: number } | undefined, ...tray.restored };
      delete tray.restored;
      tray.capture = () => ({ kind: state.kind, path: state.path, instance: state.instance, mode: state.mode });
      return state;
    });
  }

  initialize(overwrite: boolean): void {
    if (this.state.initialized) return;
    this.state.mode = overwrite ? 'overwrite' : 'new';
    this.state.initialized = true;
  }
  invalidate(): void {
    this.state.preview = undefined;
  }

  draw(panel: Panel, parent: HTMLElement, editor: MaaEditorState) {
    const profile = this.profile();
    field(panel, parent, 'Interface 相对路径', profile.interfacePath, (value) => {
      profile.interfacePath = value;
      this.applyProfile(profile);
    }, 'text');
    const native = field(panel, parent, '原生 DLL 相对目录', profile.nativeDirectory, (value) => {
      native.removeAttribute('aria-invalid');
      profile.nativeDirectory = value;
      this.applyProfile(profile);
    }, 'text');
    const changed = () => {
      this.state.generation++;
      this.invalidate();
      this.output.textContent = '';
    };
    const path = field(panel, parent, '导入源相对路径（只读）', this.state.path, (value) => {
      path.removeAttribute('aria-invalid');
      this.state.path = value;
      changed();
    }, 'text');
    choice(
      panel,
      parent,
      '导入格式',
      this.state.kind,
      [
        { value: 'mxu', label: 'MXU schema 1.0' },
        { value: 'mfa', label: 'MFAAvalonia' },
        { value: 'cfa', label: 'CFA' },
        { value: 'maapicli-v5.14.0', label: 'MaaPiCli v5.14.0' }
      ],
      (value) => {
        this.state.kind = value;
        changed();
      }
    );
    const instance = field(panel, parent, '源实例精确 ID', this.state.instance, (value) => {
      instance.removeAttribute('aria-invalid');
      this.state.instance = value;
      changed();
    }, 'text');
    this.inputs = { path, instance, signal: panel.signal };
    if (editor.mode === 'script')
      choice(
        panel,
        parent,
        '导入目标',
        this.state.mode,
        [
          { value: 'new', label: '新建独立配置' },
          { value: 'overwrite', label: '覆盖此明确配置（CAS）' }
        ],
        (value) => {
          this.state.mode = value as 'new' | 'overwrite';
          changed();
        }
      );
    return native;
  }

  async preview(): Promise<void> {
    this.check();
    const version = this.version(), generation = ++this.state.generation;
    const { kind, path, instance } = this.state;
    this.invalidate();
    if (!this.inputs || this.inputs.signal.aborted) throw Error('请先打开导入设置');
    if (!path.trim()) this.invalid(this.inputs.path, '请填写导入源相对路径');
    if (!/^[A-Za-z0-9_-]{1,128}$/.test(instance))
      this.invalid(this.inputs.instance, '请填写有效的源实例精确 ID');
    const result = await this.ports.previewImport(kind, path, instance, this.panel.signal);
    if (this.current(version) && generation === this.state.generation) {
      if (result.profile) this.state.preview = { profile: result.profile, version };
      this.output.textContent = JSON.stringify(result.details, null, 2);
    }
  }

  private invalid(input: HTMLElement, message: string): never {
    input.setAttribute('aria-invalid', 'true');
    input.focus();
    throw Error(message);
  }

  async apply(): Promise<void> {
    this.check();
    const candidate = this.state.preview;
    if (!candidate) throw Error('请先预览当前导入选择');
    if (!(await confirm(this.panel, this.panel.t('将此映射载入草稿？源配置不会写入。'), 'neutral', '确认'))) return;
    if (candidate !== this.state.preview || !this.current(candidate.version))
      throw Error('请先预览当前导入选择');
    const target = this.profile();
    if (this.state.mode === 'overwrite' && !target.revision)
      throw Error('覆盖导入需要已保存配置修订，不能覆盖未知目标');
    const profile = structuredClone(candidate.profile);
    profile.profileId = this.state.mode === 'new' ? createIdentity() : target.profileId;
    profile.revision = this.state.mode === 'new' ? '' : target.revision;
    this.applyProfile(profile);
  }
}
