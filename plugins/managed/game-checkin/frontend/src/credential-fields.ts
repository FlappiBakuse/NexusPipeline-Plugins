import { bindLocale } from '../../../frontend-ui/src/localize.js';
import { createIdentity } from '../../../frontend-ui/src/transport-invalidations.js';
import { fieldHelp } from '../../../frontend-ui/src/elements.js';
import type { UiElement } from '@nexuspipeline/extension-sdk';
import { button, confirm, type Panel } from '../../../frontend-ui/src/elements.js';
import type { CheckInPlatform, CheckInPorts, CredentialEditor, SecretAction } from './ports.js';
import { openTajiduo } from './tajiduo-login.js';
import { credentialDraft, credentialActions } from './editor-draft.js';

const placeholders: Record<string, string> = {
  cn: '粘贴网页登录后保存的米游社 Cookie',
  os: '粘贴网页登录后保存的 HoYoLAB Cookie',
  skland: '森空岛 APP 抓取的鹰角通行证 Token',
  skport: '终末地国际服 / SKPORT 通行证 Token',
  kuro: '库街区 APP 抓包获取的 token',
  tajiduo: '塔吉多原生凭据 JSON，需包含 sdkToken 和 sdkUid'
};
interface FieldRow {
  element: HTMLElement;
  platform: CheckInPlatform;
  owner: AbortController;
  loginButton: HTMLElement | undefined;
}
interface SecretJob {
  owner: AbortController;
  browser: boolean;
  cancel?: () => void;
}

export class CredentialFields {
  private readonly inputs;
  private readonly stored = new Map<string, string>();
  private readonly revealed = new Set<string>();
  private readonly actions;
  private readonly candidates;
  private readonly timers = new Map<string, ReturnType<typeof setTimeout>>();
  private readonly rows = new Map<string, FieldRow>();
  private readonly revisions = new Map<string, number>();
  private readonly jobs = new Map<string, SecretJob>();
  private readonly refresh = new Map<string, object>();
  private pending = 0;
  private idle = Promise.resolve();
  private usedLogin = false;
  private disposed = false;
  private loginError?: string;
  private epoch = 0;
  constructor(
    private readonly panel: Panel,
    private readonly ports: CheckInPorts,
    public editor: CredentialEditor,
    private visible: boolean,
    private readonly updated: (editor: CredentialEditor) => void
  ) {
    const draft = credentialDraft(panel.drafts);
    this.inputs = draft.inputs;
    this.actions = draft.actions;
    this.candidates = draft.candidates;
    this.synchronize(editor);
  }

  mount(parent: HTMLElement, platform: CheckInPlatform): void {
    const element = document.createElement('div');
    element.className = 'checkin-credential';
    parent.append(element);
    this.rows.set(platform.id, { element, platform, owner: new AbortController(), loginButton: undefined });
    this.draw(platform.id);
  }
  private current(id: string, epoch: number, revision: number): boolean {
    return this.panel.alive() && this.visible && epoch === this.epoch && this.ownsField(id, revision);
  }
  private ownsField(id: string, revision: number): boolean {
    return this.active() && revision === (this.revisions.get(id) || 0);
  }
  private active(): boolean { return !this.disposed && !this.panel.signal.aborted && !this.panel.drafts.signal.aborted; }
  private applyEditor(next: CredentialEditor): void {
    if (typeof next.revision === 'number' && typeof this.editor.revision === 'number' && next.revision < this.editor.revision) return;
    this.editor = next;
    this.updated(next);
  }
  synchronize(next: CredentialEditor): void {
    this.applyEditor(next);
    for (const [id, action] of this.actions) {
      const field = this.editor.fields[id];
      if (field) this.actions.set(id, { ...action, fieldGeneration: field.fieldGeneration });
    }
    for (const [id, action] of this.candidates) {
      const field = this.editor.fields[id];
      if (field && field.candidateId === action.candidateId)
        this.candidates.set(id, { ...action, fieldGeneration: field.fieldGeneration });
      else if (typeof this.editor.revision === 'number') this.candidates.delete(id);
    }
  }
  get loginPending(): boolean {
    return this.pending > 0 || [...this.jobs.values()].some(job => !!job.browser);
  }
  async waitForPending(): Promise<void> {
    while (this.pending) await this.idle;
  }
  private trackMetadata<T>(work: Promise<T>): Promise<T> {
    this.pending++;
    const pending = work.finally(() => { this.pending--; });
    this.idle = Promise.allSettled([this.idle, pending]).then(() => {});
    return pending;
  }
  private change(id: string): void {
    this.revisions.set(id, (this.revisions.get(id) || 0) + 1);
    this.stopJob(id);
  }
  private stopJob(id: string): void {
    const job = this.jobs.get(id);
    this.jobs.delete(id);
    job?.owner.abort();
    if (!this.disposed) job?.cancel?.();
  }
  private cancelLogin(id: string, cancel: () => Promise<void>): Promise<void> {
    if (!this.active()) return Promise.resolve();
    this.refresh.set(id, {});
    return this.trackMetadata((async () => {
      try {
        await cancel();
      } catch {
        if (this.active() && this.visible) this.showLoginError('凭据状态读取失败，请重新打开编辑器。');
      }
    })());
  }
  private async refreshLogin(id: string, signal: AbortSignal, active: () => boolean): Promise<void> {
    const refresh = this.refresh.get(id);
    if (!refresh || !active()) return;
    const next = await this.ports.readEditor(this.editor.editorSessionId, signal);
    if (!active() || this.refresh.get(id) !== refresh) return;
    this.synchronize(next);
    this.refresh.delete(id);
  }
  private draw(id: string): void {
    const row = this.rows.get(id);
    if (!row) return;
    row.owner.abort();
    row.owner = new AbortController();
    row.element.replaceChildren();
    const signal = AbortSignal.any([this.panel.signal, row.owner.signal]),
      panel = { ...this.panel, signal };
    const current = this.editor.fields[id],
      candidate = this.candidates.has(id),
      clear = !candidate && this.actions.get(id)?.action === 'clear';
    const label = document.createElement('label');
    label.className = 'checkin-label';
    const caption = document.createElement('span');
    bindLocale(panel.t, panel.signal, caption, 'textContent', () => {
      caption.textContent = panel.t(row.platform.name) + ' ' + panel.t('凭据');
    });
    const controls = document.createElement('div');
    controls.className = 'checkin-credential-controls';
    const inputWrap = document.createElement('div');
    inputWrap.className = 'checkin-credential-input';
    const input = document.createElement('nexus-text-input') as UiElement<'nexus-text-input'>;
    signal.addEventListener('abort', () => { input.value = ''; }, { once: true });
    let shown = this.revealed.has(id);
    input.type = shown ? 'text' : 'password';
    input.value = this.visible ? (candidate ? this.stored.get(id) : this.inputs.get(id) ?? this.stored.get(id)) ?? '' : '';
    bindLocale(panel.t, panel.signal, input, 'placeholder', () => {
      input.placeholder = panel.t(
        clear ? '将在保存后清除' : current?.configured ? '已配置，点击眼睛显示' : placeholders[id] || '凭据'
      );
    });
    input.readOnly = current?.source === 'browser' && !shown && !clear && (candidate || !this.inputs.has(id));
    bindLocale(panel.t, panel.signal, input, 'aria-label', () => {
      input.setAttribute('aria-label', panel.t(row.platform.name) + ' ' + panel.t('凭据'));
    });
    const eye = document.createElement('nexus-icon-button') as UiElement<'nexus-icon-button'>;
    bindLocale(panel.t, panel.signal, eye, 'label', () => {
      eye.label = panel.t(shown ? '隐藏凭据' : '显示凭据');
    });
    eye.className = 'checkin-secret-eye';
    const icon = document.createElement('nexus-icon') as UiElement<'nexus-icon'>;
    icon.name = 'eye';
    icon.slot = 'icon';
    eye.append(icon);
    eye.hidden = !current?.configured && !input.value;
    eye.disabled = !!current?.configured && !input.value && !this.ports.canReveal;
    input.addEventListener(
      'nexus-change',
      (event) => {
        this.change(id);
        this.candidates.delete(id);
        this.inputs.set(id, (event as CustomEvent<{ value: string }>).detail.value);
        this.stored.delete(id);
        clearTimeout(this.timers.get(id));
        this.timers.delete(id);
        eye.hidden = !current?.configured && !input.value;
        eye.disabled = !!current?.configured && !input.value && !this.ports.canReveal;
      },
      { signal }
    );
    eye.addEventListener(
      'click',
      () => {
        void panel.run(async () => {
          if (!shown && !input.value) {
            await this.read(id);
            return;
          }
          shown = !shown;
          if (shown) this.revealed.add(id);
          else this.revealed.delete(id);
          input.type = shown ? 'text' : 'password';
          bindLocale(panel.t, panel.signal, eye, 'label', () => {
            eye.label = panel.t(shown ? '隐藏凭据' : '显示凭据');
          });
        });
      },
      { signal }
    );
    inputWrap.append(input, eye);
    controls.append(inputWrap);
    label.append(caption, controls);
    row.element.append(label);
    fieldHelp(panel, input, () => panel.t(placeholders[id] || '凭据') + '。' + panel.t(
      '留空保留已保存凭据；清除操作在保存后生效。'), signal);
    if (current?.configured) {
      const control = button(panel, controls, clear ? '将在保存后清除' : '清除已保存凭据', () => {
        this.change(id);
        this.candidates.delete(id);
        this.inputs.delete(id);
        this.stored.delete(id);
        this.revealed.delete(id);
        clearTimeout(this.timers.get(id));
        this.timers.delete(id);
        this.actions.set(id, { action: 'clear', fieldGeneration: current.fieldGeneration });
        this.draw(id);
      }, panel.signal) as UiElement<'nexus-button'>;
      control.disabled = clear;
      bindLocale(panel.t, panel.signal, control, 'aria-label', () => {
        control.setAttribute('aria-label', panel.t(row.platform.name) + ' · ' + panel.t('清除已保存凭据'));
      });
    }
    row.loginButton = row.platform.browserLogin?.ready ?
      button(panel, controls, id === 'tajiduo' ? '塔吉多登录' : '浏览器登录', () => this.login(id), panel.signal) : undefined;
  }
  private async read(id: string): Promise<void> {
    if (!this.ports.canReveal) return;
    this.change(id);
    const epoch = this.epoch,
      revision = this.revisions.get(id) || 0,
      owner = new AbortController();
    this.jobs.set(id, { owner, browser: false });
    const signal = AbortSignal.any([this.panel.signal, owner.signal]);
    try {
      const session = this.editor.editorSessionId;
      const confirmed = await this.ports.hasRevealGrant(session, signal);
      if (!this.current(id, epoch, revision)) return;
      if (!confirmed) {
        if (!(await confirm({ ...this.panel, signal },
          this.panel.t('凭据可用于访问账号。确认后仅当前客户端可在24小时内显示，关闭编辑器会清除已显示内容。'), 'neutral', '确认'))) return;
        if (!this.current(id, epoch, revision)) return;
        await this.ports.confirmReveal(session, signal);
      }
      const result = await this.ports.revealCredential(id, session, signal);
      if (!this.current(id, epoch, revision)) return;
      this.stored.set(id, result.value);
      this.revealed.add(id);
      this.draw(id);
      clearTimeout(this.timers.get(id));
      this.timers.set(
        id,
        setTimeout(
          () => {
            this.stored.delete(id);
            this.revealed.delete(id);
            this.timers.delete(id);
            if (this.panel.alive() && this.visible) this.draw(id);
          },
          Math.max(1, Math.min(60, result.remainingSeconds)) * 1000
        )
      );
    } catch {
      if (this.current(id, epoch, revision))
        this.panel.say('凭据读取失败；可保留、重新输入或清除。', true);
    } finally {
      if (this.jobs.get(id)?.owner === owner) this.jobs.delete(id);
    }
  }
  private async accept(
    id: string,
    candidateId: string,
    signal: AbortSignal,
    generation?: number
  ): Promise<boolean> {
    const next = await this.ports.readEditor(this.editor.editorSessionId, signal);
    if (signal.aborted || !this.active()) return false;
    this.synchronize(next);
    if (typeof this.editor.revision === 'number' && (this.editor.fields[id]?.candidateId !== candidateId ||
      generation !== undefined && generation !== this.editor.fields[id]?.fieldGeneration)) return false;
    this.stored.delete(id);
    this.revealed.delete(id);
    clearTimeout(this.timers.get(id));
    this.timers.delete(id);
    this.candidates.set(id, {
      action: 'set',
      candidateId,
      fieldGeneration: generation ?? next.fields[id]?.fieldGeneration ?? 0
    });
    this.draw(id);
    return true;
  }
  private showLoginError(error: string): void {
    this.loginError = error;
    this.panel.say(error, true);
  }
  private clearLoginError(): void {
    if (this.loginError && this.panel.status.message === this.panel.t(this.loginError)) this.panel.say('', false);
    this.loginError = undefined;
  }
  private async login(id: string): Promise<void> {
    this.change(id);
    this.clearLoginError();
    const epoch = this.epoch,
      revision = this.revisions.get(id) || 0,
      owner = new AbortController(),
      job: SecretJob = { owner, browser: id !== 'tajiduo' };
    const signal = AbortSignal.any([this.panel.signal, owner.signal]);
    const current = () => !signal.aborted && (job.browser ? this.ownsField(id, revision) : this.current(id, epoch, revision));
    const done = () => { if (this.jobs.get(id) === job) this.jobs.delete(id); };
    this.jobs.set(id, job);
    let modalOpened = false;
    try {
      if (this.pending) await this.waitForPending();
      if (!current()) return;
      await this.refreshLogin(id, signal, current);
      if (!current()) return;
      const session = this.editor.editorSessionId, generation = this.editor.fields[id]?.fieldGeneration ?? 0;
      this.usedLogin = true;
      if (!job.browser) {
        await this.trackMetadata(openTajiduo({ ...this.panel, signal }, this.ports, session, generation, {
          current,
          accept: (candidate, signal) => this.accept(id, candidate, signal),
          cancel: operationId => this.cancelLogin(id, () => this.ports.cancelTajiduo(operationId, session)),
          closed: done,
          restoreFocus: () => {
            if (current()) this.rows.get(id)?.loginButton?.focus({ preventScroll: true });
          }
        }));
        modalOpened = current();
        return;
      }
      const attemptId = createIdentity();
      const cancel = () => this.cancelLogin(id, () => this.ports.cancelBrowserLogin(id, session, attemptId));
      job.cancel = () => { void cancel(); };
      const result = await this.ports.beginBrowserLogin(id, session, generation, attemptId, signal);
      if (!current()) return;
      if ('canceled' in result) {
        this.synchronize(result.editor);
        this.draw(id);
        return;
      }
      if (!(await this.accept(id, result.candidateId, signal, result.fieldGeneration)) && current()) await cancel();
    } catch (error) {
      if (!current()) return;
      this.refresh.set(id, {});
      if (this.visible) this.showLoginError(error instanceof Error ? error.message : '登录未完成，请检查信息、网络或官方账号状态后重试。');
    } finally {
      if (!modalOpened) done();
    }
  }
  prepare(): Record<string, SecretAction> {
    if (this.pending || [...this.jobs.values()].some(job => job.browser)) throw new Error('请等待登录窗口关闭。');
    return { ...credentialActions(this.inputs, this.actions, this.editor), ...Object.fromEntries(this.candidates) };
  }
  private forgetValues(): void {
    this.epoch++;
    this.stored.clear();
    this.revealed.clear();
    for (const timer of this.timers.values()) clearTimeout(timer);
    this.timers.clear();
  }
  clearPlaintext(): void {
    this.inputs.clear();
    this.forgetValues();
    for (const id of this.rows.keys()) this.draw(id);
  }
  visibility(visible: boolean, leaving: boolean): void {
    this.visible = visible;
    if (!visible) {
      this.forgetValues();
      if (leaving) this.clearLoginError();
      for (const [id, job] of this.jobs) {
        // The native login window can cover the editor while it is still active.
        if (job.browser && !leaving) continue;
        this.stopJob(id);
      }
    }
    for (const id of this.rows.keys()) this.draw(id);
  }
  dispose(): boolean {
    this.disposed = true;
    this.forgetValues();
    for (const id of this.jobs.keys()) this.stopJob(id);
    this.candidates.clear();
    this.refresh.clear();
    for (const row of this.rows.values()) row.owner.abort();
    this.rows.clear();
    return this.usedLogin;
  }
}
