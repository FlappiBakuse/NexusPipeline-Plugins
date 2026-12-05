import type { FrontendTransport } from '@nexuspipeline/extension-sdk';
import { createIdentity } from '../../../frontend-ui/src/transport-invalidations.js';
import { transportInvalidations } from '../../../frontend-ui/src/transport-invalidations.js';
import type { CheckInPorts, CheckInState, CredentialEditor } from './ports.js';

type Reply<T> = { ok: true; value: T } | { ok: false; error: { code: string } };
const credentialInputErrors: Readonly<Record<string, string>> = {
  credential_value_invalid: '凭据格式无效，请检查输入。',
  credential_format_unsupported: '凭据格式无效，请检查输入。',
  credential_web_context_invalid: '凭据格式无效，请检查输入。',
  credential_action_invalid: '凭据草稿已更新，请重新打开编辑器。',
  credential_candidate_mismatch: '凭据草稿已更新，请重新打开编辑器。',
  credential_fields_missing: 'Cookie 缺少当前版本要求的账号和令牌字段。',
  credential_identity_invalid: 'Cookie 格式无效，请检查字段和账号值。',
  credential_identity_duplicate: 'Cookie 包含重复字段，请重新复制当前 Cookie。',
  credential_capture_ambiguous: 'Cookie 混用了不同版本的认证字段，请重新复制当前 Cookie。',
  tajiduo_native_credential_required: '请重新登录塔吉多，或填写完整的原生凭据 JSON。',
  tajiduo_sdk_credential_required: '请重新登录塔吉多，或填写包含 sdkToken 和 sdkUid 的原生 JSON。',
  checkin_json_size_invalid: '请检查所填凭据的 JSON 格式。',
  checkin_json_syntax_invalid: '请检查所填凭据的 JSON 格式。',
  checkin_json_duplicate: '请检查所填凭据的 JSON 格式。',
  checkin_response_shape_unknown: '请检查所填凭据的 JSON 格式。'
};
const errorMessages: Readonly<Record<string, string>> = {
  ...credentialInputErrors,
  reveal_confirmation_required: '显示凭据前需要确认。',
  credential_editor_expired: '凭据编辑会话已过期，请重新打开。',
  credential_field_stale: '凭据草稿已更新，请重新打开编辑器。',
  credential_login_busy: '请等待登录窗口关闭。',
  credential_saved_conflict: '任务或凭据已更新，请重新读取。',
  tajiduo_sms_cooldown: '60 秒内请勿重复发送验证码',
  tajiduo_login_input_invalid: '请核对手机号和验证码或密码的格式。',
  tajiduo_sms_send_rejected: '账号服务拒绝了本次验证码发送请求。',
  tajiduo_sms_verification_rejected: '账号服务未通过本次短信验证码校验，请核对验证码。',
  tajiduo_account_login_rejected: '账号服务拒绝了本次登录请求。',
  tajiduo_community_login_rejected: '账号认证已通过，塔吉多社区拒绝了本次登录请求。',
  tajiduo_login_expired: '塔吉多登录会话已过期，请重新打开登录窗口。',
  checkin_revision_conflict: '任务或凭据已更新，请重新读取。',
  checkin_configuration_conflict: '任务或凭据已更新，请重新读取。',
  credential_editor_owner_mismatch: '凭据编辑会话不属于当前客户端。',
  client_not_supported: '当前客户端不支持官方网页登录，请手动填写凭据。'
};

export class CheckInError extends Error {
  readonly uncertain: boolean;
  constructor(readonly code: string) { super(errorMessages[code] ?? '签到操作未完成。'); this.uncertain = code === 'checkin_publication_unknown'; }
  get diagnosticMessage(): string { return errorMessages[this.code] ?? this.code; }
}

export function transportPorts(transport: FrontendTransport): CheckInPorts {
  const invalidations = transportInvalidations(transport);
  const cancellations = new Map<string, Promise<void>>();
  const call = async <T>(operation: string, input: unknown, signal: AbortSignal, write: boolean, operationId?: string): Promise<T> => {
    const reply = await transport.invoke(operation, input, signal, write ? operationId ?? createIdentity() : undefined) as Reply<T>;
    if (!reply || typeof reply !== 'object' || typeof reply.ok !== 'boolean') throw new CheckInError('checkin_reply_invalid');
    if (!reply.ok) {
      const code = reply.error?.code;
      throw new CheckInError(typeof code === 'string' && /^[a-z][a-z0-9_]{0,127}$/.test(code) ? code : 'checkin_reply_invalid');
    }
    return reply.value;
  };
  const revision = (value: number | undefined): number => {
    if (!Number.isSafeInteger(value) || value! < 0) throw new CheckInError('checkin_configuration_revision_required');
    return value!;
  };
  const state = async (operation: string, input: unknown, signal: AbortSignal, write: boolean, operationId?: string): Promise<CheckInState> => {
    const result = await call<CheckInState>(operation, input, signal, write, operationId);
    if (!result || !Number.isSafeInteger(result.revision) || !Number.isSafeInteger(result.configurationRevision) ||
        !Array.isArray(result.tasks) || !Array.isArray(result.platforms) || !Array.isArray(result.notificationTasks))
      throw new CheckInError('checkin_state_invalid');
    return result;
  };
  const editor = async (operation: string, input: unknown, signal: AbortSignal, write: boolean): Promise<CredentialEditor> => {
    const result = await call<CredentialEditor>(operation, input, signal, write);
    if (!result || typeof result.editorSessionId !== 'string' || !Number.isSafeInteger(result.revision) || result.revision! < 0 || !result.fields || typeof result.fields !== 'object')
      throw new CheckInError('credential_editor_invalid');
    return result;
  };
  const cancel = (operation: string, editorSessionId: string, input: unknown): Promise<void> => {
    const pending = (async () => { await call(operation, input, AbortSignal.timeout(5000), true); })();
    const combined = Promise.all([cancellations.get(editorSessionId), pending]).then(() => {});
    cancellations.set(editorSessionId, combined);
    void combined.finally(() => { if (cancellations.get(editorSessionId) === combined) cancellations.delete(editorSessionId); }).catch(() => {});
    return combined;
  };
  const currentEditor = async (editorSessionId: string, signal: AbortSignal) => {
    await cancellations.get(editorSessionId);
    return editor('read-editor', { editorSessionId }, signal, false);
  };
  return {
    get canReveal() { return transport.connectionKind === 'local'; },
    readState: signal => state('read-state', {}, signal, false),
    subscribe: invalidations.subscribe,
    async readPublication(operationId, signal) {
      const result = await call<{ operationId: string; committed: boolean; revision: number | null }>(
        'read-publication', { publicationOperationId: operationId }, signal, false);
      if (result?.operationId !== operationId || (result.committed !== true || !Number.isSafeInteger(result.revision) || result.revision! <= 0) &&
          (result.committed !== false || result.revision !== null)) throw new CheckInError('checkin_reply_invalid');
      return result.revision;
    },
    async saveTask(operationId, draft, editorSessionId, secrets, signal) {
      try { return await state('save-task', { draft: { ...draft, id: draft.id ?? null }, editorSessionId, secrets }, signal, true, operationId); }
      catch (error) {
        if (error instanceof CheckInError && (Object.hasOwn(credentialInputErrors, error.code) ||
          ['credential_editor_expired', 'credential_editor_owner_mismatch',
          'credential_saved_conflict', 'credential_field_stale', 'credential_login_busy', 'credential_task_mismatch',
          'checkin_revision_conflict', 'checkin_configuration_conflict', 'checkin_task_invalid', 'checkin_task_name_duplicate',
          'checkin_plan_limit', 'checkin_schedule_invalid', 'checkin_schedule_duplicate', 'checkin_games_invalid',
          'checkin_notification_invalid'].includes(error.code))) throw error;
        throw new CheckInError('checkin_publication_unknown');
      }
    },
    deleteTask: (id, signal, expected) => state('delete-task', { taskId: id, expectedRevision: revision(expected) }, signal, true),
    reorderTasks: (ids, signal, expected) => state('reorder-tasks', { taskIds: ids, expectedRevision: revision(expected) }, signal, true),
    runTask: (id, signal) => state('run-task', { taskId: id }, signal, true),
    openEditor: (taskId, signal, expected) => invalidations.useReply(() =>
      editor('open-editor', { taskId: taskId ?? null, expectedRevision: revision(expected) }, signal, true)),
    readEditor: currentEditor,
    prepareSave: currentEditor,
    async discardEditorLogins(editorSessionId) {
      await cancellations.get(editorSessionId)?.catch(() => {});
      return invalidations.useReply(() => editor('discard-editor-logins', { editorSessionId }, AbortSignal.timeout(5000), true));
    },
    async closeEditor(editorSessionId) {
      await cancellations.get(editorSessionId)?.catch(() => {});
      await invalidations.useReply(() => call('close-editor', { editorSessionId }, AbortSignal.timeout(5000), true));
    },
    async hasRevealGrant(editorSessionId, signal) {
      const result = await call<{ confirmed: boolean }>('read-reveal-grant', { editorSessionId }, signal, true);
      if (typeof result?.confirmed !== 'boolean') throw new CheckInError('checkin_reply_invalid');
      return result.confirmed;
    },
    async confirmReveal(editorSessionId, signal) { await call('confirm-reveal', { editorSessionId }, signal, true); },
    revealCredential: (platformId, editorSessionId, signal) => call('reveal-credential', { platformId, editorSessionId }, signal, true),
    beginBrowserLogin: (platformId, editorSessionId, fieldGeneration, attemptId, signal) =>
      call('begin-browser-login', { platformId, editorSessionId, fieldGeneration }, signal, true, attemptId),
    async cancelBrowserLogin(platformId, editorSessionId, attemptId) {
      await cancel('cancel-browser-login', editorSessionId, { platformId, editorSessionId, loginAttemptId: attemptId });
    },
    prepareTajiduo: (editorSessionId, fieldGeneration, signal) => call('prepare-tajiduo', { editorSessionId, fieldGeneration }, signal, true),
    async sendTajiduoCode(operationId, phone, signal) { await call('send-tajiduo-code', { loginOperationId: operationId, phone }, signal, true); },
    loginTajiduo: (operationId, phone, value, mode, editorSessionId, signal) =>
      call('login-tajiduo', { loginOperationId: operationId, phone, value, mode, editorSessionId }, signal, true),
    async cancelTajiduo(operationId, editorSessionId) {
      await cancel('cancel-tajiduo', editorSessionId, { loginOperationId: operationId, editorSessionId });
    }
  };
}
