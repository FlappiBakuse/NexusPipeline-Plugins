import { bindLocale } from '../../../frontend-ui/src/localize.js';
import { button, choice, field, type Panel } from '../../../frontend-ui/src/elements.js';
import { createModal } from '../../../frontend-ui/src/elements.js';
import { fieldHelp } from '../../../frontend-ui/src/elements.js';
import { surfaceToast } from '../../../frontend-ui/src/draft-presentation.js';
import type { CheckInPorts } from './ports.js';
import { CheckInError } from './transport-ports.js';
import type { UiElement } from '@nexuspipeline/extension-sdk';

export async function openTajiduo(
  panel: Panel,
  ports: CheckInPorts,
  editorSessionId: string,
  generation: number,
  callbacks: {
    current: () => boolean;
    accept: (candidateId: string, signal: AbortSignal) => Promise<boolean>;
    cancel: (operationId: string) => Promise<void>;
    closed: () => void;
    restoreFocus: () => void;
  }
) {
  // Read the operation identity even when the modal request is canceled during preparation.
  const preparation = AbortSignal.any([panel.drafts.signal, AbortSignal.timeout(5000)]);
  const prepared = await ports.prepareTajiduo(editorSessionId, generation, preparation);
  let cancellation: Promise<void> | undefined;
  const cancel = () => cancellation ??= callbacks.cancel(prepared.operationId);
  if (!callbacks.current()) {
    await cancel();
    return;
  }
  let accepted = false;
  const modal = createModal(panel, '塔吉多登录', false, undefined, () => {
    if (accepted) callbacks.restoreFocus();
  }, true);
  modal.element.className = 'checkin-login-modal';
  modal.element.size = 'normal';
  modal.body.className = 'checkin-login';
  const child = { ...panel, signal: modal.signal, alive: () => callbacks.current() && modal.alive() };
  const values = { sms: '', password: '' };
  let busy: 'send' | 'login' | undefined, sentAt: number | null = null;
  const status = surfaceToast(modal.body, panel.t, modal.signal);
  child.run = async (action) => {
    try {
      await action();
    } catch (error) {
      if (child.alive()) {
        const message = error instanceof CheckInError ? error.diagnosticMessage
          : '登录未完成，请检查信息、网络或官方账号状态后重试。';
        status.show(message, 'danger');
      }
    }
  };
  const mode = choice(
    child,
    modal.body,
    '登录方式',
    'sms',
    [
      { value: 'sms', label: '短信验证码' },
      { value: 'password', label: '密码' }
    ],
    () => {
      value.value = values[loginMode()];
      value.removeAttribute('aria-invalid');
      bindLocale(panel.t, modal.signal, value, 'aria-label', () => value.setAttribute('aria-label', valueLabel()));
      const caption = value.parentElement!.querySelector('span')!;
      bindLocale(panel.t, modal.signal, caption, 'textContent', () => { caption.textContent = valueLabel(); });
      send.hidden = loginMode() !== 'sms';
      status.show('', 'info');
    }
  );
  const loginMode = () => mode.value === 'password' ? 'password' : 'sms';
  const valueLabel = () => panel.t(loginMode() === 'sms' ? '短信验证码' : '密码');
  fieldHelp(child, mode, '通过官方账号接口登录。关闭登录窗口会清除本次输入。登录后请保存签到任务使凭据生效。', child.signal);
  const phone = field(child, modal.body, '手机号', '', () => phone.removeAttribute('aria-invalid'), 'tel');
  const codeGroup = document.createElement('div');
  codeGroup.className = 'checkin-login-code';
  modal.body.append(codeGroup);
  const value = field(child, codeGroup, '短信验证码', '', next => {
    values[loginMode()] = next;
    value.removeAttribute('aria-invalid');
  }, 'password', valueLabel);
  const showError = (field: HTMLElement, message: string) => {
    field.setAttribute('aria-invalid', 'true');
    field.focus();
    status.show(message, 'danger');
  };
  const phoneError = () => /^[0-9]{11}$/.test(phone.value.trim()) ? undefined : '请输入 11 位数字的手机号';
  const loginError = () => {
    const raw = value.value;
    if (loginMode() === 'sms')
      return /^[0-9]{4,8}$/.test(raw) ? undefined : '请输入 4–8 位数字的短信验证码';
    if (!raw.trim() || raw.length > 512 || /\p{Cc}/u.test(raw))
      return '请输入不超过 512 个字符且不含控制字符的密码';
  };
  const setBusy = (next?: 'send' | 'login') => {
    busy = next;
    (mode as UiElement<'nexus-select'>).toggleAttribute('inert', !!next);
    (phone as UiElement<'nexus-text-input'>).disabled = !!next;
    (value as UiElement<'nexus-text-input'>).disabled = !!next;
    updateSend();
    submit.busy = next === 'login';
    submit.disabled = next === 'send';
    bindLocale(panel.t, modal.signal, submit, 'textContent', () => {
      submit.textContent = panel.t(next === 'login' ? '正在登录…' : '登录');
    });
  };
  const send = button(child, codeGroup, '发送验证码', async () => {
    if (busy || loginMode() !== 'sms' || (sentAt !== null && Date.now() - sentAt < 60_000)) return;
    const error = phoneError();
    if (error) { showError(phone, error); return; }
    setBusy('send');
    try {
      await ports.sendTajiduoCode(prepared.operationId, phone.value.trim(), modal.signal);
      if (!child.alive()) return;
      sentAt = Date.now();
      status.show('验证码已发送，请输入收到的验证码。60 秒内请勿重复发送。', 'info');
    } finally {
      if (child.alive()) setBusy();
    }
  }, child.signal) as UiElement<'nexus-button'>;
  let countdown: ReturnType<typeof setTimeout> | undefined;
  function updateSend(): void {
    clearTimeout(countdown);
    const remaining = sentAt === null ? 0 : sentAt + 60_000 - Date.now();
    const seconds = Math.max(0, Math.ceil(remaining / 1000));
    send.busy = busy === 'send';
    send.disabled = busy === 'login' || seconds > 0;
    bindLocale(panel.t, modal.signal, send, 'textContent', () => {
      send.textContent = panel.t(busy === 'send' ? '正在发送…' : '发送验证码') + (seconds > 0 ? ' (' + seconds + 's)' : '');
    });
    if (remaining > 0 && !document.hidden) countdown = setTimeout(updateSend, remaining % 1000 || 1000);
  }
  updateSend();
  document.addEventListener('visibilitychange', updateSend, { signal: modal.signal });
  button(child, modal.footer, '取消', () => modal.close('cancel'), child.signal);
  const submit = button(child, modal.footer, '登录', async () => {
    if (busy) return;
    const numberError = phoneError(), valueError = loginError();
    if (valueError) value.setAttribute('aria-invalid', 'true');
    if (numberError) { showError(phone, numberError); return; }
    if (valueError) { showError(value, valueError); return; }
    setBusy('login');
    try {
      const result = await ports.loginTajiduo(
        prepared.operationId,
        phone.value.trim(),
        value.value,
        loginMode(),
        editorSessionId,
        modal.signal
      );
      if (!child.alive()) return;
      if (!(await callbacks.accept(result.candidateId, modal.signal))) {
        modal.close();
        return;
      }
      accepted = true;
      modal.close('saved');
    } finally {
      if (child.alive()) setBusy();
    }
  }, child.signal) as UiElement<'nexus-button'>;
  submit.tone = 'info';
  modal.element.append(modal.footer);
  modal.signal.addEventListener('abort', () => {
    phone.value = value.value = values.sms = values.password = '';
    mode.value = 'sms';
    sentAt = null;
    clearTimeout(countdown);
    send.textContent = panel.t('发送验证码');
    status.element.message = '';
    if (!accepted) void cancel();
    callbacks.closed();
  }, { once: true });
}
