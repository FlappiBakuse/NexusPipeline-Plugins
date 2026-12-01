import { choose } from './controls.mjs';
import { enterCheckinSettings, leaveCheckinSettings } from './checkin-editor-cases.mjs';

async function mount(page, reject) {
  await page.evaluate(async reject => {
    const state = { revision: 1, configurationRevision: 1, timeZoneId: 'UTC', tasks: [], notificationTasks: [],
      platforms: [{ id: 'cn', name: 'cn', games: [{ id: 'game', name: 'Game' }], browserLogin: { ready: false, status: 'notAvailable' } }] };
    const editor = { editorSessionId: 'editor-publication', revision: 1,
      fields: { cn: { configured: false, source: 'none', fieldGeneration: 0 } } };
    window.publicationCalls = []; window.publicationPhase = 0; window.refreshFailures = 1; window.staleRefreshes = 1;
    window.rejectPublication = reject;
    const transport = { connectionKind: 'local', async invoke(operation, input, signal, operationId) {
      window.publicationCalls.push({ operation, input: structuredClone(input), operationId, phase: window.publicationPhase, aborted: signal.aborted });
      if (['open-editor', 'read-editor'].includes(operation)) return { ok: true, value: editor };
      if (operation === 'save-task') {
        if (window.rejectPublication) return { ok: false, error: { code: window.rejectPublication } };
        if (reject) return { ok: true, value: { ...state, revision: 2, configurationRevision: 2 } };
        throw new Error('controlled lost write response');
      }
      if (operation === 'read-publication') {
        if (window.publicationPhase === 0) throw new Error('controlled offline read');
        return { ok: true, value: { operationId: window.publicationPhase === 1 ? crypto.randomUUID() : input.publicationOperationId,
          committed: true, revision: 2 } };
      }
      if (operation === 'read-state') {
        if (window.publicationPhase === 2 && window.refreshFailures-- > 0) throw new Error('controlled refresh failure');
        if (window.publicationPhase === 2 && window.staleRefreshes-- > 0) return { ok: true, value: state };
        return { ok: true, value: window.publicationPhase === 2 ? { ...state, revision: 2, configurationRevision: 2 } : state };
      }
      return { ok: true, value: {} };
    } };
    await window.testMount('game-checkin', transport, 'route', 'zh-CN', true);
  }, reject);
  await page.getByRole('button', { name: '添加签到任务', exact: true }).click();
  await page.getByRole('textbox', { name: '任务名称', exact: true }).fill('Publication probe');
  await enterCheckinSettings(page);
  await choose(page.locator('nexus-select[aria-label="cn 签到游戏"]'), 'game');
  await page.keyboard.press('Escape');
}

export async function checkinPublicationCases({ page, test }) {
  await test('checkin opens and closes the editor without reloading the task list', async () => {
    await page.evaluate(async () => {
      const state = { revision: 1, configurationRevision: 1, timeZoneId: 'UTC', tasks: [], platforms: [], notificationTasks: [] };
      const editor = { editorSessionId: 'editor-projection', revision: 1, fields: {}, task: null };
      const listeners = new Set();
      window.checkinEditorReads = 0; window.checkinEditorWrites = [];
      window.forceCheckinChange = () => listeners.forEach(listener => listener());
      await window.testMount('game-checkin', {
        connectionKind: 'local', subscribe: listener => { listeners.add(listener); return () => listeners.delete(listener); },
        async invoke(operation, input, _signal, operationId) {
          if (operation === 'read-state') { window.checkinEditorReads++; return { ok: true, value: state }; }
          if (!operationId || !['open-editor', 'close-editor'].includes(operation)) throw Error('unexpected_checkin_operation');
          window.checkinEditorWrites.push({ operation, input });
          window.forceCheckinChange();
          return { ok: true, value: operation === 'open-editor' ? editor : {} };
        }
      }, 'route', 'zh-CN', true);
    });
    const reads = await page.evaluate(() => window.checkinEditorReads);
    await page.getByRole('button', { name: '添加签到任务', exact: true }).click();
    await page.getByRole('textbox', { name: '任务名称', exact: true }).waitFor();
    await page.locator('.checkin-editor').getByRole('button', { name: '取消', exact: true }).click();
    await page.waitForFunction(() => window.checkinEditorWrites.length === 2);
    if (!await page.evaluate(reads => window.checkinEditorReads === reads && window.checkinEditorWrites[0].input.expectedRevision === 1 &&
        window.checkinEditorWrites[1].input.editorSessionId === 'editor-projection', reads))
      throw Error('Editor lifecycle refreshed the task list or lost its baseline');
    await page.evaluate(() => window.forceCheckinChange());
    await page.waitForFunction(reads => window.checkinEditorReads === reads + 1, reads);
  });

  await test('checkin production transport reconciles offline and committed refresh without replay', async () => {
    await mount(page, false);
    const editor = page.locator('.checkin-editor');
    const save = editor.locator('nexus-button[data-action=save] button');
    const secret = editor.locator('nexus-text-input[aria-label="cn 凭据"] input');
    await secret.fill('synthetic-publication-input');
    await leaveCheckinSettings(page);
    await editor.locator('nexus-button[data-action=save]').evaluate(control => { control.click(); control.click(); });
    await page.waitForFunction(() => window.publicationCalls.some(row => row.operation === 'read-publication' && row.phase === 0));
    if (!await save.isDisabled()) throw Error('Unknown save was not frozen');
    if (await secret.inputValue()) throw Error('Unknown save retained submitted credential plaintext');
    await page.evaluate(() => { window.fixture.hide(); window.publicationPhase = 1; window.fixture.show(); });
    await page.waitForFunction(() => window.publicationCalls.some(row => row.operation === 'read-publication' && row.phase === 1));
    if (!await save.isDisabled()) throw Error('Uncommitted operation was unlocked');
    await page.evaluate(() => { window.publicationPhase = 2; });
    await editor.waitFor({ state: 'detached' });
    const calls = await page.evaluate(() => window.publicationCalls);
    const writes = calls.filter(row => row.operation === 'save-task');
    const reads = calls.filter(row => row.operation === 'read-publication');
    if (writes.length !== 1 || ![0, 1, 2].every(phase => reads.some(row => row.phase === phase)) || !writes[0].operationId ||
        reads.some(row => row.input.publicationOperationId !== writes[0].operationId || row.operationId) ||
        reads.filter(row => row.phase === 2).length !== 1 || calls.filter(row => row.operation === 'read-state' && row.phase === 2).length !== 3)
      throw Error('Publication reconciliation replaced identity or replayed a write');
  });

  for (const [caseName, code, message] of [
    ['explicit business rejection', 'credential_field_stale', '凭据草稿已更新，请重新打开编辑器。'],
    ['active login rejection', 'credential_login_busy', '请等待登录窗口关闭。']
  ]) await test(`checkin production transport leaves ${caseName} editable`, async () => {
    await mount(page, code);
    await leaveCheckinSettings(page);
    const editor = page.locator('.checkin-editor');
    const save = editor.getByRole('button', { name: '保存', exact: true });
    await save.click(); await page.getByText(message, { exact: true }).waitFor();
    if (await save.isDisabled())
      throw Error('Explicit rejection became an unknown write');
    await page.evaluate(() => { window.rejectPublication = false; });
    await save.click(); await editor.waitFor({ state: 'detached' });
    const calls = await page.evaluate(() => window.publicationCalls);
    const writes = calls.filter(row => row.operation === 'save-task');
    if (writes.length !== 2 || writes[0].operationId === writes[1].operationId || calls.some(row => row.operation === 'read-publication'))
      throw Error('Rejected write was reconciled or reused instead of an explicit new save');
  });

  await test('checkin keeps credentials editable after an explicit format rejection in both languages', async () => {
    await mount(page, 'credential_fields_missing');
    const editor = page.locator('.checkin-editor');
    const secret = editor.locator('nexus-text-input[aria-label="cn 凭据"] input');
    const entered = 'account_id=10001; cookie_token=synthetic';
    await secret.fill(entered);
    await leaveCheckinSettings(page);
    const save = editor.locator('nexus-button[data-action=save] button');
    await save.click();
    await page.getByText('Cookie 缺少当前版本要求的账号和令牌字段。', { exact: true }).waitFor();
    if (await save.isDisabled() ||
        await page.evaluate(() => window.publicationCalls.some(row => row.operation === 'read-publication')))
      throw Error('An explicit credential rejection froze the draft or queried publication');
    await enterCheckinSettings(page);
    if (await secret.inputValue() !== entered) throw Error('An explicit credential rejection erased the draft input');
    await leaveCheckinSettings(page);
    await page.evaluate(() => window.fixture.setLocale('en-US'));
    await page.getByText('The cookie is missing the required account and token fields for the current version.', { exact: true }).waitFor();
  });
}
