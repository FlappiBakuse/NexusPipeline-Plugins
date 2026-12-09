export const enterCheckinSettings = page => page.locator('.checkin-editor')
  .getByRole('button', { name: '游戏自动签到', exact: true }).click();
export const leaveCheckinSettings = page => page.locator('.checkin-editor')
  .getByRole('button', { name: '返回', exact: true }).click();
import { choose } from './controls.mjs';


async function requireInvalid(control, active = control) {
  if (await control.getAttribute('aria-invalid') !== 'true' ||
      !await active.evaluate(element => element.getRootNode().activeElement === element))
    throw Error('Expected a marked, focused check-in field');
}

async function requireCleared(control) {
  if (await control.getAttribute('aria-invalid') === 'true') throw Error('Check-in error did not clear');
}

export async function checkinEditorCases({ page, test }) {
  await test('checkin validation retains input and expands the first invalid schedule', async () => {
    await page.evaluate(async () => {
      const task = { id: 'one', name: 'Existing', remark: '', enabled: true, games: {}, isRunning: false,
        schedules: [{ id: 'bad', time: '29:30', days: [], enabled: true }],
        notification: { enabled: false, notificationTaskIds: [] } };
      const state = { revision: 1, configurationRevision: 1, timeZoneId: 'UTC',
        tasks: [task, { ...task, id: 'two', name: 'Duplicate', schedules: [] }],
        platforms: [{ id: 'cn', name: '米游社', games: [{ id: 'game', name: '游戏' }] }], notificationTasks: [] };
      window.checkinWrites = 0;
      await window.testMount('game-checkin', { readState: async () => state, closeEditor: async () => {},
        openEditor: async () => ({ editorSessionId: 'edit', fields: {}, task }),
        saveTask: async () => { window.checkinWrites++; return state; } }, 'route');
    });
    await page.getByRole('button', { name: '编辑签到', exact: true }).first().click();
    const editor = page.locator('.checkin-editor');
    const name = editor.locator('nexus-text-input[aria-label="任务名称"]');
    const note = editor.locator('nexus-text-area[aria-label="备注"]');
    const save = editor.getByRole('button', { name: '保存', exact: true });
    for (const value of ['', '   ', 'dUPLICATE', 'x'.repeat(101)]) {
      await name.evaluate((input, raw) => {
        input.value = raw;
        input.dispatchEvent(new CustomEvent('nexus-change', { detail: { value: raw } }));
      }, value);
      await save.click();
      await requireInvalid(name);
      if (await name.evaluate(input => input.value) !== value) throw Error('Task name changed during validation');
    }
    await name.locator('input').fill('Corrected');
    await requireCleared(name);
    const remark = '备'.repeat(171);
    await note.locator('textarea').fill(remark);
    await save.click();
    await requireInvalid(note);
    if (await note.locator('textarea').inputValue() !== remark) throw Error('Task note was truncated');
    await note.locator('textarea').fill('保留');
    await requireCleared(note);
    await save.click();
    const entry = editor.getByRole('button', { name: '游戏自动签到', exact: true });
    await requireInvalid(entry);
    await editor.locator('nexus-toast[data-tone="danger"]:popover-open')
      .getByText('请选择至少一个签到游戏', { exact: true }).waitFor();
    if (await editor.locator('p').getByText('请选择至少一个签到游戏', { exact: true }).count())
      throw Error('Check-in game validation displayed an inline error');
    await editor.getByRole('switch', { name: '启用此任务', exact: true }).click();
    await requireCleared(entry);
    await editor.getByRole('switch', { name: '启用此任务', exact: true }).click();
    await save.click();
    await enterCheckinSettings(page);
    await choose(editor.locator('nexus-select[aria-label="米游社 签到游戏"]'), 'game');
    await leaveCheckinSettings(page);
    await entry.waitFor();
    await requireCleared(entry);
    await save.click();
    const card = editor.locator('nexus-schedule-card[data-item-id="bad"]');
    const days = card.locator('[slot=days]');
    await requireInvalid(days, days.locator('button').first());
    await days.locator('button').first().click();
    await requireCleared(days);
    await save.click();
    const time = card.locator('nexus-time-picker');
    await requireInvalid(time);
    if (await page.evaluate(() => window.checkinWrites) !== 0) throw Error('Invalid task was written');
    await time.evaluate(control => {
      control.value = '10:30';
      control.dispatchEvent(new CustomEvent('nexus-change', { detail: { value: '10:30' } }));
    });
    await requireCleared(time);
    await requireCleared(card);
    await save.click();
    await editor.waitFor({ state: 'detached' });
    if (await page.evaluate(() => window.checkinWrites) !== 1) throw Error('Corrected task was not saved once');
    await page.evaluate(() => window.fixture.dispose());
  });

  await test('checkin Tajiduo validates each login mode before sending requests', async () => {
    await page.evaluate(async () => {
      window.tajiduoRequests = [];
      const state = { revision: 1, timeZoneId: 'UTC', tasks: [], notificationTasks: [],
        platforms: [{ id: 'tajiduo', name: '塔吉多', games: [{ id: 'game', name: '游戏' }],
          browserLogin: { ready: true, status: 'ready' } }] };
      await window.testMount('game-checkin', { canReveal: true, readState: async () => state, closeEditor: async () => {},
        openEditor: async () => ({ editorSessionId: 'edit', fields: { tajiduo: { configured: false, fieldGeneration: 1 } } }),
        prepareTajiduo: async () => ({ operationId: 'tajiduo' }), cancelTajiduo: async () => {},
        sendTajiduoCode: async (_id, phone) => { window.tajiduoRequests.push({ phone }); },
        loginTajiduo: async (_id, phone, value, mode) => {
          window.tajiduoRequests.push({ phone, value, mode });
          throw Error('fixture_login_failure');
        } }, 'route');
    });
    await page.getByText('添加签到任务').click();
    await enterCheckinSettings(page);
    await page.getByText('塔吉多登录').click();
    const modal = page.locator('.checkin-login-modal');
    const phone = modal.locator('nexus-text-input[aria-label="手机号"]');
    const value = modal.locator('nexus-text-input[data-sensitive]');
    const send = modal.getByRole('button', { name: '发送验证码', exact: true });
    const login = modal.getByRole('button', { name: '登录', exact: true });
    for (const invalid of ['', '  ', '1234567890a']) {
      await phone.locator('input').fill(invalid);
      await send.click();
      await requireInvalid(phone);
    }
    await phone.locator('input').fill('12345678901');
    await requireCleared(phone);
    for (const invalid of ['', '  ', '012a']) {
      await value.locator('input').fill(invalid);
      await login.click();
      await requireInvalid(value);
    }
    await value.locator('input').fill('0123');
    await requireCleared(value);
    const mode = modal.locator('nexus-select[aria-label="登录方式"]');
    await choose(mode, 'password');
    for (const invalid of ['', '   ', 'x'.repeat(513)]) {
      await value.locator('input').fill(invalid);
      await login.click();
      await requireInvalid(value);
      if (await value.locator('input').inputValue() !== invalid) throw Error('Password changed during validation');
    }
    if (await page.evaluate(() => window.tajiduoRequests.length)) throw Error('Invalid login hit the network');
    const password = ' fixture password ';
    await value.locator('input').fill(password);
    await requireCleared(value);
    await login.click();
    await page.waitForFunction(() => window.tajiduoRequests.length === 1);
    const request = await page.evaluate(() => window.tajiduoRequests[0]);
    if (request.mode !== 'password' || request.value !== password ||
        await value.locator('input').inputValue() !== password) throw Error('Password was changed or lost after login failure');
    await choose(mode, 'sms');
    if (await value.locator('input').inputValue() !== '0123') throw Error('SMS draft was lost when switching modes');
    await send.click();
    await page.waitForFunction(() => window.tajiduoRequests.length === 2);
    await page.evaluate(() => window.fixture.dispose());
  });
}
