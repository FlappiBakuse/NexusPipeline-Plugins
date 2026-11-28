import { bindLocale } from '../../../frontend-ui/src/localize.js';
import { fieldHelp } from '../../../frontend-ui/src/field-help.js';
import type { UiElement } from '@nexuspipeline/extension-sdk';
import { button, confirm, type Panel } from '../../../frontend-ui/src/elements.js';
import type { CheckInPlatform, CheckInPorts, CredentialEditor, SecretAction } from './ports.js';
import { openTajiduo } from './tajiduo-login.js';
import { credentialDraft, credentialActions } from './editor-draft.js';

const placeholders: Record<string, string> = {
  cn: '米游社 CookieToken 与同版本账号字段',
  os: 'HoYoLAB 完整 Cookie，需含 ltoken、ltuid',
  skland: '森空岛 APP 抓取的鹰角通行证 Token',
  skport: '终末地国际服 / SKPORT 通行证 Token',
  kuro: '库街区 APP 抓包获取的 token',
  tajiduo: '塔吉多原生凭据 JSON'
};
interface FieldRow {
  element: HTMLElement;
  platform: CheckInPlatform;
  owner: AbortController;
}
interface SecretJob {
  owner: AbortController;
  browser: boolean;
}

export class CredentialFields {
  private readonly inputs;
  private readonly stored = new Map<string, string>();
  private readonly revealed = new Set<string>();
  private readonly actions;
  private readonly timers = new Map<string, ReturnType<typeof setTimeout>>();
  private readonly rows = new Map<string, FieldRow>();
  private readonly revisions = new Map<string, number>();
  private readonly jobs = new Map<string, SecretJob>();
  private readonly children = new Set<() => void>();
  private readonly loginState;
  private epoch = 0;
  constructor(
    private readonly panel: Panel,
    private readonly ports: CheckInPorts,
    public editor: CredentialEditor,
    private visible = true,
    private readonly updated: (editor: CredentialEditor) => void = () => {}
  ) {
    const draft = credentialDraft(panel.drafts);
    this.inputs = draft.inputs;
    this.actions = draft.actions;
    this.loginState = panel.drafts.retain('credential-login', () => ({
      pending: 0, idle: Promise.resolve(), refresh: new Map<string, { session: string }>()
    }));
  }

  mount(parent: HTMLElement, platform: CheckInPlatform): void {
    const element = document.createElement('div');
    element.className = 'checkin-credential';
    parent.append(element);
    this.rows.set(platform.id, { element, platform, owner: new AbortController() });
    this.draw(platform.id);
  }
  private current(id: string, epoch: number, revision: number): boolean {
    return this.panel.alive() && this.visible && epoch === this.epoch && this.ownsField(id, revision);
  }
  private ownsField(id: string, revision: number): boolean {
    return !this.panel.signal.aborted && !this.panel.drafts.signal.aborted && revision === (this.revisions.get(id) || 0);
  }
  private applyEditor(next: CredentialEditor): void {
    if (typeof next.revision === 'number' && typeof this.editor.revision === 'number' && next.revision < this.editor.revision) return;
    this.editor = next;
    this.updated(next);
  }
  synchronize(next: CredentialEditor): void {
    this.applyEditor(next);
    for (const [id, action] of this.actions) {
      const field = this.editor.fields[id];
      if (field && action.candidateId && action.candidateId !== field.candidateId) this.actions.delete(id);
      else if (field) this.actions.set(id, { ...action, fieldGeneration: field.fieldGeneration });
    }
  }
  async waitForPending(): Promise<void> {
    while (this.loginState.pending) await this.loginState.idle;
  }
  private trackMetadata<T>(work: Promise<T>): Promise<T> {
    this.loginState.pending++;
    const pending = work.finally(() => { this.loginState.pending--; });
    this.loginState.idle = Promise.allSettled([this.loginState.idle, pending]).then(() => {});
    return pending;
  }
  private change(id: string): void {
    this.revisions.set(id, (this.revisions.get(id) || 0) + 1);
    const job = this.jobs.get(id);
    job?.owner.abort();
    this.jobs.delete(id);
    if (job?.browser) void this.cancelLogin(id);
  }
  private cancelLogin(id: string, cancel = () => this.ports.cancelBrowserLogin(id, this.editor.editorSessionId)): Promise<void> {
    const active = () => !this.panel.signal.aborted && !this.panel.drafts.signal.aborted;
    const session = this.editor.editorSessionId;
    this.loginState.refresh.set(id, { session });
    return this.trackMetadata((async () => {
      try {
        await cancel();
        await this.refreshLogin(id, session, this.panel.signal, active);
        if (active() && this.visible) this.draw(id);
      } catch {
        if (active()) this.panel.say('凭据状态读取失败，请重新打开编辑器。', true);
      }
    })());
  }
  private async refreshLogin(id: string, session: string, signal: AbortSignal, active: () => boolean): Promise<void> {
    const refresh = this.loginState.refresh.get(id);
    if (refresh?.session !== session || !active()) return;
    const next = await this.ports.readEditor(session, signal);
    if (!active() || this.loginState.refresh.get(id) !== refresh) return;
    this.synchronize(next);
    this.loginState.refresh.delete(id);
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
      clear = this.actions.get(id)?.action === 'clear';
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
    input.value = this.visible ? this.inputs.get(id) ?? this.stored.get(id) ?? '' : '';
    bindLocale(panel.t, panel.signal, input, 'placeholder', () => {
      input.placeholder = panel.t(
        clear ? '将在保存后清除' : current?.configured ? '已配置，点击眼睛显示' : placeholders[id] || '凭据'
      );
    });
    input.readOnly = current?.source === 'browser' && !shown && !clear && !this.inputs.has(id);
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
        this.inputs.delete(id);
        this.stored.delete(id);
        this.revealed.delete(id);
        clearTimeout(this.timers.get(id));
        this.timers.delete(id);
        this.actions.set(id, { action: 'clear', fieldGeneration: current.fieldGeneration });
        this.draw(id);
      }) as UiElement<'nexus-button'>;
      control.disabled = clear;
      bindLocale(panel.t, panel.signal, control, 'aria-label', () => {
        control.setAttribute('aria-label', panel.t(row.platform.name) + ' · ' + panel.t('清除已保存凭据'));
      });
    }
    if (row.platform.browserLogin?.ready)
      button(panel, controls, id === 'tajiduo' ? '塔吉多登录' : '浏览器登录', () => this.login(id));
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
      if (!(await confirm({ ...this.panel, signal },
        this.panel.t('凭据可用于访问账号。确认后仅当前客户端可在24小时内显示，关闭编辑器会清除已显示内容。')))) return;
      if (!this.current(id, epoch, revision)) return;
      await this.ports.confirmReveal(this.editor.editorSessionId, signal);
      const result = await this.ports.revealCredential(id, this.editor.editorSessionId, signal);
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
    current: () => boolean,
    generation?: number
  ): Promise<boolean> {
    const next = await this.ports.readEditor(this.editor.editorSessionId, this.panel.signal);
    if (!current()) return false;
    this.applyEditor(next);
    if (typeof this.editor.revision === 'number' && (this.editor.fields[id]?.candidateId !== candidateId ||
      generation !== undefined && generation !== this.editor.fields[id]?.fieldGeneration)) return false;
    this.inputs.delete(id);
    this.stored.delete(id);
    this.revealed.delete(id);
    clearTimeout(this.timers.get(id));
    this.timers.delete(id);
    this.actions.set(id, {
      action: 'set',
      candidateId,
      fieldGeneration: generation ?? next.fields[id]?.fieldGeneration ?? 0
    });
    this.draw(id);
    return true;
  }
  private async login(id: string): Promise<void> {
    this.change(id);
    const epoch = this.epoch,
      revision = this.revisions.get(id) || 0;
    if (this.loginState.pending) await this.waitForPending();
    if (!this.current(id, epoch, revision)) return;
    const session = this.editor.editorSessionId;
    if (id === 'tajiduo') {
      const current = () => this.current(id, epoch, revision);
      let close: (() => void) | undefined;
      close = await this.trackMetadata((async () => {
        await this.refreshLogin(id, session, this.panel.signal, current);
        if (!current()) return;
        return openTajiduo(this.panel, this.ports, session, this.editor.fields[id]?.fieldGeneration ?? 0, {
          current,
          accept: (candidate, platform, current) => this.accept(platform, candidate, current),
          cancel: operationId => this.cancelLogin(id, () => this.ports.cancelTajiduo(operationId, session)),
          closed: () => {
            if (close) this.children.delete(close);
          }
        });
      })());
      if (close) {
        if (current()) this.children.add(close);
        else close();
      }
      return;
    }
    const owner = new AbortController();
    const current = () => !owner.signal.aborted && this.ownsField(id, revision);
    const signal = AbortSignal.any([this.panel.signal, owner.signal]);
    this.jobs.set(id, { owner, browser: true });
    try {
      await this.refreshLogin(id, session, signal, current);
      if (!current()) return;
      const result = await this.ports.beginBrowserLogin(id, session, this.editor.fields[id]?.fieldGeneration ?? 0, signal);
      if (!current()) return;
      if ('canceled' in result) {
        this.synchronize(result.editor);
        this.draw(id);
        return;
      }
      if (!(await this.accept(id, result.candidateId, current, result.fieldGeneration)) && current())
        await this.cancelLogin(id);
    } catch (error) {
      if (!current()) return;
      this.loginState.refresh.set(id, { session });
      throw error;
    } finally {
      if (this.jobs.get(id)?.owner === owner) this.jobs.delete(id);
    }
  }
  prepare(): Record<string, SecretAction> {
    if (this.ports.prepareSave && (this.loginState.pending || [...this.jobs.values()].some(job => job.browser))) throw new Error('请等待登录窗口关闭。');
    return credentialActions(this.inputs, this.actions, this.editor);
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
  visibility(visible: boolean): void {
    this.visible = visible;
    if (!visible) {
      this.forgetValues();
      for (const [id, job] of this.jobs) {
        // The native login window can cover the editor while it is still active.
        if (job.browser) continue;
        job.owner.abort();
        this.jobs.delete(id);
      }
      for (const close of this.children) close();
      this.children.clear();
    }
    for (const id of this.rows.keys()) this.draw(id);
  }
  dispose(): void {
    this.visibility(false);
    for (const [id, job] of this.jobs) {
      job.owner.abort();
      void this.cancelLogin(id);
    }
    this.jobs.clear();
    for (const row of this.rows.values()) row.owner.abort();
    this.rows.clear();
  }
}
