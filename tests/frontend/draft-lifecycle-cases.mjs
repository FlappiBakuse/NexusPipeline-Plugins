import fs from 'node:fs';
import path from 'node:path';
import { mountEditor as mountCheckin, enterCheckinSettings, leaveCheckinSettings } from './checkin-editor-cases.mjs';
import { mountEditor as mountMaa } from './maa-editor-cases.mjs';
import { choose, confirm } from './controls.mjs';

export async function draftLifecycleCases({ page, test }) {
  await test('checkin deleted new schedule releases a pristine draft and preserves existing edits', async () => {
    await page.evaluate(async () => {
      const task = { id: 'schedule-task', name: 'Saved schedules', remark: '', enabled: true, games: {},
        schedules: [{ id: 'saved-time', days: [1], time: '09:00', enabled: true }],
        notification: { enabled: false, notificationTaskIds: [] }, isRunning: false, nextRunAt: null, recentRun: null };
      const state = { revision: 1, configurationRevision: 1, timeZoneId: 'Asia/Tokyo', tasks: [task], platforms: [], notificationTasks: [] };
      window.scheduleCloses = 0;
      await window.testMount('game-checkin', { readState: async () => state, subscribe: () => () => {},
        openEditor: async () => ({ editorSessionId: 'schedule-editor', task, fields: {} }),
        readEditor: async () => ({ editorSessionId: 'schedule-editor', task, fields: {} }),
        closeEditor: async () => { window.scheduleCloses++; } }, 'route');
    });
    const open = () => page.getByRole('button', { name: '编辑签到', exact: true }).click();
    const close = async () => {
      await page.locator('.checkin-editor').getByRole('button', { name: '关闭', exact: true }).click();
      await page.locator('.checkin-editor').waitFor({ state: 'detached' });
    };
    const changeTime = value => page.locator('nexus-time-picker').last().evaluate((element, value) => {
      element.value = value;
      element.dispatchEvent(new CustomEvent('nexus-change', { detail: { value }, bubbles: true, composed: true }));
    }, value);
    await open();
    await page.getByRole('button', { name: '+ 添加定时', exact: true }).click();
    const cards = page.locator('nexus-schedule-card');
    const addedId = await cards.last().getAttribute('data-item-id');
    await cards.last().locator('nexus-drag-handle button').focus();
    await page.keyboard.press('ArrowUp');
    if (await cards.first().getAttribute('data-item-id') !== addedId) throw Error('Schedule keyboard reorder did not move the added row');
    await page.keyboard.press('ArrowDown');
    if (await cards.last().getAttribute('data-item-id') !== addedId) throw Error('Schedule keyboard reorder lost focus on the moved row');
    await changeTime('10:00');
    await close(); await open();
    const added = page.locator('nexus-schedule-card').last();
    if (!await added.evaluate(element => element.expanded)) await added.locator('.schedule-heading > button').click();
    await page.getByRole('button', { name: '删除定时', exact: true }).last().click();
    await close(); await open();
    if (await page.locator('nexus-toast.draft-restored-toast:visible').count()) throw Error('Deleted new schedule retained a restored draft');
    if (!await page.evaluate(() => window.scheduleCloses === 1)) throw Error('Pristine schedule editor session was not released');
    await page.locator('nexus-schedule-card .schedule-heading > button').click();
    await changeTime('10:30');
    await page.locator('nexus-schedule-card .schedule-heading > button').click();
    await close(); await open();
    if (!await page.locator('nexus-toast.draft-restored-toast:visible').count()) throw Error('Collapsed existing schedule lost its changed draft');
    await page.locator('nexus-schedule-card .schedule-heading > button').click();
    if (!await page.locator('nexus-time-picker[data-unsaved=true]').count()) throw Error('Existing time baseline lost its restored highlight');
    await changeTime('09:00'); await close(); await open();
    if (await page.locator('nexus-toast.draft-restored-toast:visible').count()) throw Error('Restoring the existing schedule baseline retained a draft');
  });

  await test('checkin draft lifecycle retains secrets and original unknown operation', async () => {
    await mountCheckin(page);
    await page.locator('.checkin-editor').getByRole('button', { name: '关闭', exact: true }).click();
    await page.locator('.checkin-editor').waitFor({ state: 'detached' });
    await page.getByRole('button', { name: '添加签到任务', exact: true }).click();
    if (await page.locator('nexus-toast.draft-restored-toast:visible').count()) throw Error('An untouched new task became a draft');
    const secret = await page.evaluate(() => crypto.randomUUID());
    const input = () => page.locator('nexus-text-input[aria-label="cn 凭据"]').locator('input');
    await page.getByRole('textbox', { name: '任务名称', exact: true }).fill('Retained task');
    await enterCheckinSettings(page);
    await input().fill(secret);
    await page.locator('.checkin-editor').getByRole('button', { name: '关闭', exact: true }).click();
    await page.locator('.checkin-editor').waitFor({ state: 'detached' });
    await page.getByRole('button', { name: '添加签到任务', exact: true }).click();
    if (await page.getByRole('textbox', { name: '任务名称', exact: true }).inputValue() !== 'Retained task')
      throw Error('Closed checkin editor lost its ordinary draft');
    await enterCheckinSettings(page);
    if (await input().inputValue() !== secret || await input().getAttribute('type') !== 'password')
      throw Error('Closed checkin editor lost ordinary or protected input');
    await page.evaluate(() => window.fixture.remount());
    await page.getByRole('button', { name: '添加签到任务', exact: true }).click();
    await enterCheckinSettings(page);
    if (await input().inputValue() !== secret) throw Error('Checkin page remount lost the protected draft');
    await leaveCheckinSettings(page);
    await page.locator('.checkin-editor').getByRole('button', { name: '取消', exact: true }).click();
    await page.locator('.checkin-editor').waitFor({ state: 'detached' });
    await page.getByRole('button', { name: '添加签到任务', exact: true }).click();
    if (await page.getByRole('textbox', { name: '任务名称', exact: true }).inputValue())
      throw Error('Checkin cancellation did not start a fresh draft');
    await page.getByRole('textbox', { name: '任务名称', exact: true }).fill('Unknown operation');
    await enterCheckinSettings(page);
    if (await input().inputValue()) throw Error('Checkin cancellation retained the protected draft');
    await input().fill(secret);
    await choose(page.locator('nexus-select[aria-label="cn 签到游戏"]'), 'game'); await page.keyboard.press('Escape');
    await leaveCheckinSettings(page);
    await page.evaluate(() => {
      const save = window.fixture.ports.saveTask;
      window.fixture.ports.saveTask = async (...args) => { window.committedCheckin = await save(...args); throw Object.assign(Error('lost reply'), { uncertain: true }); };
    });
    await page.locator('.checkin-editor').getByRole('button', { name: '保存', exact: true }).click();
    await page.getByRole('button', { name: '正在确认…', exact: true }).waitFor();
    await page.evaluate(() => window.fixture.remount());
    await page.getByRole('button', { name: '添加签到任务', exact: true }).click();
    if (await input().inputValue() || !await page.locator('.checkin-editor nexus-button[data-action=save] button').isDisabled())
      throw Error('An unknown checkin save retained plaintext or lost its write lock');
    await page.evaluate(() => {
      window.fixture.ports.readPublication = async id => id === window.editorWrites[0].operationId ? window.committedCheckin.configurationRevision : null;
      window.fixture.ports.readState = async () => window.committedCheckin;
    });
    await page.locator('.checkin-editor').waitFor({ state: 'detached' });
    if (await page.evaluate(() => window.editorWrites.length) !== 1) throw Error('Checkin result inspection replayed a save');
    await page.getByRole('button', { name: '添加签到任务', exact: true }).click();
    await enterCheckinSettings(page);
    if (await input().inputValue()) throw Error('Confirmed checkin publication retained the submitted secret');
  });

  await test('checkin existing draft lifecycle highlights changed inputs and switches', async () => {
    await page.evaluate(async () => {
      const task = { id: 'existing-task', name: 'Saved task', remark: 'Saved note', enabled: true,
        games: {}, schedules: [], notification: { enabled: false, notificationTaskIds: [] }, isRunning: false, nextRunAt: null, recentRun: null };
      const state = { revision: 1, configurationRevision: 1, timeZoneId: 'Asia/Tokyo',
        tasks: [task], platforms: [], notificationTasks: [] };
      await window.testMount('game-checkin', { readState: async () => state, subscribe: () => () => {},
        openEditor: async () => ({ editorSessionId: 'existing-editor', task, fields: {} }),
        readEditor: async () => ({ editorSessionId: 'existing-editor', task, fields: {} }),
        closeEditor: async () => {} }, 'route');
    });
    const open = () => page.getByRole('button', { name: '编辑签到', exact: true }).click();
    await open();
    const name = () => page.getByRole('textbox', { name: '任务名称', exact: true });
    if (await page.locator('nexus-toast.draft-restored-toast:visible').count()) throw Error('A first editing session showed a recovery reminder');
    await name().fill('Changed task');
    if (await page.locator('.checkin-editor [data-unsaved=true]').count()) throw Error('First-session input was highlighted');
    const enabled = () => page.getByRole('switch', { name: '启用此任务', exact: true });
    await enabled().click();
    if (await page.locator('.checkin-editor [data-unsaved=true]').count()) throw Error('First-session switch was highlighted');
    await page.locator('.checkin-editor').getByRole('button', { name: '关闭', exact: true }).click();
    await page.locator('.checkin-editor').waitFor({ state: 'detached' }); await open();
    await page.locator('nexus-toast.draft-restored-toast:visible').waitFor();
    if (await page.locator('.checkin-editor [data-unsaved=true]').count() !== 2) throw Error('Restored fields were not highlighted');
    if (await name().inputValue() !== 'Changed task' || await enabled().getAttribute('aria-checked') !== 'false')
      throw Error('Restoring an existing task lost the edited values');
    await name().fill('Saved task'); await enabled().click();
    await page.waitForFunction(() => !document.querySelector('.checkin-editor [data-unsaved=true]'));
    await page.locator('.checkin-editor').getByRole('button', { name: '取消', exact: true }).click();
    await page.locator('.checkin-editor').waitFor({ state: 'detached' }); await open();
    if (await page.locator('nexus-toast.draft-restored-toast:visible').count()) throw Error('Cancellation retained a recovery reminder');
  });

  await test('checkin tray reclaim reopens the task with its ordinary edits and clean credentials', async () => {
    await page.evaluate(async () => {
      const task = { id: 'existing-task', name: 'Saved task', remark: 'Saved note', enabled: true, games: { cn: ['game'] },
        schedules: [{ id: 'schedule-one', days: [1], enabled: true, time: '09:00' }],
        notification: { enabled: false, notificationTaskIds: [] }, isRunning: false, nextRunAt: null, recentRun: null };
      const state = { revision: 1, configurationRevision: 1, timeZoneId: 'Asia/Tokyo', tasks: [task],
        platforms: [{ id: 'cn', name: 'CN', games: [{ id: 'game', name: 'Game' }] }], notificationTasks: [] };
      window.trayEditors = 0; window.traySubscriptions = 0; window.trayCloses = [];
      await window.testMount('game-checkin', { readState: async () => state,
        subscribe: () => { window.traySubscriptions++; return () => { window.traySubscriptions--; }; },
        openEditor: async () => ({ editorSessionId: 'checkin-editor-' + (++window.trayEditors), task,
          fields: { cn: { configured: false, fieldGeneration: 0 } } }),
        closeEditor: async id => { window.trayCloses.push(id); }, hasRevealGrant: async () => false }, 'route');
    });
    await page.getByRole('button', { name: '编辑签到', exact: true }).click();
    await page.getByRole('textbox', { name: '任务名称', exact: true }).fill('Tray task');
    await page.getByRole('textbox', { name: '备注', exact: true }).fill('Tray note');
    await page.getByRole('switch', { name: '启用此任务', exact: true }).click();
    await page.locator('nexus-schedule-card').getByRole('button', { expanded: false }).click();
    await page.locator('nexus-schedule-card').evaluate(card => card.dispatchEvent(new CustomEvent('nexus-schedule-change',
      { detail: { weekdays: [2, 3], time: '13:45', enabled: false } })));
    await page.getByRole('button', { name: '游戏自动签到', exact: true }).click();
    const credential = page.locator('.checkin-credential nexus-text-input input');
    await credential.fill('synthetic-tray-cookie');
    const encoded = await page.evaluate(() => window.fixture.reclaim());
    if (/synthetic-tray-cookie|checkin-editor-1/.test(encoded)) throw Error('Check-in serialized a credential or session');
    await credential.waitFor();
    if (await credential.inputValue() !== '') throw Error('Check-in restored the old credential');
    await page.getByRole('button', { name: '返回上级', exact: true }).click();
    if (await page.getByRole('textbox', { name: '任务名称', exact: true }).inputValue() !== 'Tray task' ||
        await page.getByRole('textbox', { name: '备注', exact: true }).inputValue() !== 'Tray note' ||
        await page.getByRole('switch', { name: '启用此任务', exact: true }).getAttribute('aria-checked') !== 'false' ||
        !await page.locator('nexus-schedule-card').evaluate(card =>
          card.expanded && card.time === '13:45' && JSON.stringify(card.weekdays) === '[2,3]' && !card.enabled) ||
        !await page.evaluate(() => window.trayEditors === 2 && window.traySubscriptions === 2 &&
          window.trayCloses.includes('checkin-editor-1'))) throw Error('Check-in draft values, session or subscriptions were not restored correctly');
  });

  await test('checkin tray reclaim blocks overwriting a task modified elsewhere', async () => {
    await page.evaluate(async () => {
      let currentRevision = 1;
      let task = { id: 'existing-task', name: 'Saved task', remark: 'Saved note', enabled: true, games: { cn: ['game'] },
        schedules: [{ id: 'schedule-one', days: [1], enabled: true, time: '09:00' }],
        notification: { enabled: false, notificationTaskIds: [] }, isRunning: false, nextRunAt: null, recentRun: null };
      window.conflictSaves = 0;
      window.mutateServerTask = () => { currentRevision = 2; task = { ...task, enabled: false }; };
      await window.testMount('game-checkin', {
        readState: async () => ({ revision: currentRevision, configurationRevision: currentRevision, timeZoneId: 'Asia/Tokyo',
          tasks: [task], platforms: [{ id: 'cn', name: 'CN', games: [{ id: 'game', name: 'Game' }] }], notificationTasks: [] }),
        subscribe: () => () => {},
        openEditor: async () => ({ editorSessionId: 'checkin-conflict-' + currentRevision, task,
          fields: { cn: { configured: false, fieldGeneration: 0 } } }),
        closeEditor: async () => {},
        saveTask: async () => { window.conflictSaves++; throw Error('must not overwrite'); },
        hasRevealGrant: async () => false
      }, 'route');
    });
    await page.getByRole('button', { name: '编辑签到', exact: true }).click();
    await page.getByRole('textbox', { name: '备注', exact: true }).fill('Local remark edit');
    await page.evaluate(() => { window.mutateServerTask(); });
    await page.evaluate(() => window.fixture.reclaim());
    await page.getByRole('button', { name: '保存', exact: true }).click();
    const toastMessage = await page.locator('.checkin-editor nexus-toast.plugin-status').evaluate(el => el.message);
    if (await page.evaluate(() => window.conflictSaves) !== 0 ||
        await page.getByRole('textbox', { name: '备注', exact: true }).inputValue() !== 'Local remark edit' ||
        !String(toastMessage || '').includes('已被其他端修改'))
      throw Error('Check-in reclaimed draft overwrote or lost conflict notice: ' + toastMessage);
  });

  await test('checkin login reopen waits for cancellation and starts with empty inputs', async () => {
    await page.evaluate(async () => {
      let generation = 0, active;
      const metadata = () => ({ editorSessionId: 'login-draft', revision: generation,
        fields: { tajiduo: { configured: false, fieldGeneration: generation } } });
      const state = { revision: 1, configurationRevision: 1, timeZoneId: 'Asia/Tokyo', tasks: [], notificationTasks: [],
        platforms: [{ id: 'tajiduo', name: 'tajiduo', games: [{ id: 'nte', name: 'nte' }], browserLogin: { ready: true, status: 'ready' } }] };
      window.loginDraftCancels = 0; window.loginDraftSubmits = 0; window.loginDraftGenerations = [];
      await window.testMount('game-checkin', { canReveal: true, readState: async () => state, subscribe: () => () => {},
        openEditor: async () => metadata(), readEditor: async () => metadata(), closeEditor: async () => {},
        prepareTajiduo: async (_session, expected) => {
          window.loginDraftGenerations.push(expected);
          if (expected !== generation || active) throw Error('credential_field_stale');
          generation++;
          active = crypto.randomUUID();
          return { operationId: active };
        },
        cancelTajiduo: async operationId => {
          if (operationId !== active) return;
          window.loginDraftCancels++;
          if (window.loginDraftCancels === 1)
            await new Promise(resolve => { window.releaseLoginDraftCancel = resolve; });
          active = undefined;
          generation++;
        },
        loginTajiduo: async () => { window.loginDraftSubmits++; throw Error('unexpected login'); } }, 'route');
    });
    await page.getByRole('button', { name: '添加签到任务', exact: true }).click();
    await enterCheckinSettings(page);
    const open = () => page.getByRole('button', { name: '塔吉多登录', exact: true }).click();
    const modal = () => page.locator('.checkin-login-modal');
    const secret = await page.evaluate(() => crypto.randomUUID());
    await open();
    await modal().getByRole('textbox', { name: '手机号', exact: true }).fill('12345678901');
    await modal().getByRole('textbox', { name: '短信验证码', exact: true }).fill(secret);
    await page.goBack();
    await modal().waitFor({ state: 'detached' });
    const settings = page.getByRole('button', { name: '游戏自动签到', exact: true });
    if (!await settings.evaluate(button => document.activeElement === button)) throw Error('Back from the authentication form lost the parent entry focus');
    await enterCheckinSettings(page); await open();
    const attemptedEarly = await page.evaluate(() => {
      const attempted = window.loginDraftGenerations.length !== 1;
      window.releaseLoginDraftCancel();
      return attempted;
    });
    if (attemptedEarly) throw Error('Authentication reopened before releasing the old operation');
    if (await modal().getByRole('textbox', { name: '手机号', exact: true }).inputValue()
      || await modal().getByRole('textbox', { name: '短信验证码', exact: true }).inputValue())
      throw Error('Back from the authentication form kept its login inputs');
    await modal().getByRole('textbox', { name: '手机号', exact: true }).fill('12345678901');
    await modal().getByRole('textbox', { name: '短信验证码', exact: true }).fill(secret);
    await modal().getByRole('button', { name: '关闭', exact: true }).click();
    await modal().waitFor({ state: 'detached' }); await open();
    if (await modal().getByRole('textbox', { name: '手机号', exact: true }).inputValue()
      || await modal().getByRole('textbox', { name: '短信验证码', exact: true }).inputValue())
      throw Error('Closing authentication kept its login inputs');
    await modal().getByRole('button', { name: '取消', exact: true }).click();
    await modal().waitFor({ state: 'detached' }); await open();
    if (await modal().getByRole('textbox', { name: '手机号', exact: true }).inputValue()
      || await modal().getByRole('textbox', { name: '短信验证码', exact: true }).inputValue()
      || !await page.evaluate(() => window.loginDraftCancels === 3 && window.loginDraftSubmits === 0
        && JSON.stringify(window.loginDraftGenerations) === '[0,2,4,6]'))
      throw Error('Authentication cancel retained inputs or a previous authentication operation');
  });

  await test('Maa draft lifecycle retains invalid input secrets and unknown save', async () => {
    await mountMaa(page);
    await page.evaluate(() => window.fixture.remount());
    if (await page.locator('nexus-toast.draft-restored-toast:visible').count()) throw Error('An untouched Maa configuration became a draft');
    await page.getByRole('button', { name: '读取项目', exact: true }).click();
    const secret = await page.evaluate(() => crypto.randomUUID());
    const input = () => page.locator('nexus-text-input[aria-label="Credentials / secret"]').locator('input');
    const json = () => page.locator('nexus-text-area[aria-label="资源层选项覆盖（JSON）"]').locator('textarea');
    await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).fill('Retained user');
    await input().fill(secret); await json().fill('[]');
    await page.evaluate(() => { window.fixture.hide(); window.fixture.show(); });
    if (await input().inputValue() !== secret || await input().getAttribute('type') !== 'password')
      throw Error('Maa visibility discarded a protected draft');
    await page.evaluate(() => window.fixture.remount());
    if (await json().inputValue() !== '[]' || await input().inputValue() !== secret
      || await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).inputValue() !== 'Retained user')
      throw Error('Maa remount discarded ordinary, invalid or protected input');
    await json().fill('{}');
    await page.getByRole('button', { name: '使用新密钥草稿', exact: true }).click();
    await page.waitForFunction(() => !!window.maaDraft?.options.credentials.secret?.$maaSecret);
    if (await page.evaluate(value => JSON.stringify(window.maaDraft).includes(value), secret)) throw Error('Maa ordinary draft contains a secret');
    await page.getByRole('button', { name: '只读执行预览', exact: true }).click();
    await page.waitForFunction(() => window.maaPreviews.length === 1);
    await page.evaluate(() => { window.maaUnknown = true; window.maaPreviews[0].resolve({ ready: true }); });
    await page.locator('.maa-output').filter({ hasText: '"ready": true' }).waitFor();
    await page.getByRole('button', { name: '保存用户配置', exact: true }).click(); await confirm(page);
    await page.waitForFunction(() => window.maaWrites.length === 1);
    await page.evaluate(() => window.fixture.remount());
    if (await input().inputValue() !== secret || !await page.locator('.maa-editor nexus-button[data-action=save] button').isDisabled())
      throw Error('Maa unknown save lost its secret draft or original operation lock');
    await page.evaluate(() => { window.fixture.ports.readSave = async () => true; });
    await page.waitForFunction(() => !document.querySelector('nexus-text-input[aria-label="Credentials / secret"]').value);
    if (await page.evaluate(() => window.maaWrites.length) !== 1) throw Error('Maa inspection replayed the original save');
    await input().fill(secret);
    await page.evaluate(async () => { window.fixture.cancelDrafts(); await window.fixture.remount(); });
    await page.getByRole('button', { name: '读取项目', exact: true }).click();
    if (await input().inputValue()) throw Error('Maa parent cancellation retained a secret draft');
  });

  await test('activity Save remains owned after Close and Cancel discards later edits', async () => {
    await page.evaluate(async () => {
      let state = { revision: 1, settingsRevision: 1, selectedFeedIds: ['gi'], gameOrder: ['genshin-impact'],
        rotationSeconds: 30, pauseOnHover: true, pauseWhenHidden: true, progressions: {},
        feeds: [{ id: 'gi', game: 'genshin-impact', server: 'cn', progressionId: 'cn', contentLocale: 'zh-CN',
          enabled: true, overview: { title: 'Immediate activity' }, events: [] }] };
      window.activitySettingWrites = [];
      await window.testMount('game-activities', { readState: async () => state, subscribe: () => () => {},
        refreshAll: async () => state, readCover: async () => window.fixturePng(),
        saveSettings: async (value, _signal, operationId) => {
          window.activitySettingWrites.push({ value, operationId });
          if (window.holdActivitySave) await new Promise(resolve => { window.releaseActivitySave = resolve; });
          state = { ...value, revision: state.revision + 1, settingsRevision: state.settingsRevision + 1 };
          window.activitySettingState = state; return state;
        } }, 'overview.cards');
    });
    const open = () => page.getByRole('button', { name: '活动设置', exact: true }).click();
    const interval = () => page.locator('nexus-number-input[aria-label="轮播频率（秒）"]').locator('input');
    await open(); await interval().fill('45'); await interval().press('Tab');
    if (await page.evaluate(() => window.activitySettingWrites.length) !== 0)
      throw Error('Completed input was submitted before Save');
    await page.evaluate(() => { window.holdActivitySave = true; });
    await page.locator('nexus-modal').getByRole('button', { name: '保存', exact: true }).click();
    await page.waitForFunction(() => !!window.releaseActivitySave);
    await page.locator('nexus-modal').getByRole('button', { name: '关闭', exact: true }).click();
    await page.locator('nexus-modal').waitFor({ state: 'detached' });
    await page.evaluate(() => { window.holdActivitySave = false; window.releaseActivitySave(); });
    await page.waitForFunction(() => window.activitySettingState?.rotationSeconds === 45);
    await open();
    if (await interval().inputValue() !== '45' || await page.locator('nexus-toast.draft-restored-toast').count())
      throw Error('Closing the view lost its accepted Save');
    await interval().fill('60'); await interval().press('Tab');
    await page.locator('nexus-modal').getByRole('button', { name: '取消', exact: true }).click();
    await page.locator('nexus-modal').waitFor({ state: 'detached' });
    if (!await page.evaluate(() => window.activitySettingWrites.length === 1 && window.activitySettingState.rotationSeconds === 45))
      throw Error('Cancel submitted or retained an unsaved edit');
    await page.evaluate(() => window.fixture.remount()); await open();
    if (await interval().inputValue() !== '45') throw Error('Activity remount lost committed settings');
    const widths = await page.locator('nexus-modal [slot=footer] nexus-button').evaluateAll(elements =>
      elements.map(element => Number.parseFloat(getComputedStyle(element).minWidth)));
    if (widths.length !== 2 || widths.some(width => width < 79.5)) throw Error('Secondary action width is inconsistent');
  });

  await test('wallpaper failures restore confirmed settings and lost replies are read without replay', async () => {
    await page.evaluate(async () => {
      let state = { revision: 1, enabled: false, effectiveEnabled: false, assets: [], order: [],
        rotation: { mode: 'off', intervalMinutes: 60 }, effects: { blurPx: 0, dimPercent: 0, surfaceTransparencyPercent: 20, secondaryTransparency: true } };
      window.wallpaperMode = 'fail'; window.wallpaperSends = []; window.wallpaperCommits = 0; window.wallpaperReads = [];
      const results = new Map();
      await window.testMount('custom-wallpaper', { connectionKind: async () => 'local', readState: async () => state,
        subscribe: () => () => {}, readAsset: async () => window.fixturePng(),
        readSettingsResult: async id => { window.wallpaperReads.push(id); return results.has(id); },
        saveSettings: async (patch, revision, _signal, operationId) => {
          window.wallpaperSends.push(operationId);
          if (window.wallpaperMode === 'fail') throw Error('save failed');
          state = { ...state, ...patch, revision: revision + 1 }; results.set(operationId, state); window.wallpaperCommits++;
          throw Object.assign(Error('reply lost'), { uncertain: true });
        } }, 'settings.panels');
    });
    const open = () => page.locator('.wallpaper-settings').getByRole('button').first().click();
    const toggle = () => page.getByRole('switch', { name: '启用自定义壁纸', exact: true });
    await open(); await toggle().click();
    await page.waitForFunction(() => window.wallpaperSends.length === 1);
    await page.waitForFunction(() => document.querySelector('nexus-switch-setting').value === false);
    await page.evaluate(() => window.fixture.remount()); await open();
    if (await toggle().getAttribute('aria-checked') !== 'false') throw Error('Wallpaper recovered an uncommitted draft');
    if (await page.getByRole('button', { name: /按原操作重试|取消|重试保存/ }).count())
      throw Error('Wallpaper retained draft lifecycle actions');
    await page.evaluate(() => { window.wallpaperMode = 'unknown'; }); await toggle().click();
    await page.waitForFunction(() => window.wallpaperReads.length > 0 && document.querySelector('nexus-switch-setting').value === true);
    if (!await page.evaluate(() => window.wallpaperSends.length === 2 && window.wallpaperCommits === 1 &&
      window.wallpaperReads.every(id => id === window.wallpaperSends[1])))
      throw Error('Wallpaper confirmation repeated a write or changed operation identity');
    await page.evaluate(() => window.fixture.remount()); await open();
    if (await toggle().getAttribute('aria-checked') !== 'true') throw Error('Committed wallpaper setting did not survive remount');
  });

}

export async function themeConsumerCases({ page, test, hostRoot }) {
  await test('checkin restored draft warnings follow the Host theme palette', async () => {
    await page.evaluate(async () => {
      const task = { id: 'palette-task', name: 'Saved task', remark: '', enabled: true, games: {}, schedules: [],
        notification: { enabled: false, notificationTaskIds: [] }, isRunning: false, nextRunAt: null, recentRun: null };
      const state = { revision: 1, configurationRevision: 1, timeZoneId: 'Asia/Tokyo', tasks: [task], platforms: [], notificationTasks: [] };
      await window.testMount('game-checkin', { readState: async () => state, subscribe: () => () => {},
        openEditor: async () => ({ editorSessionId: 'palette-editor', task, fields: {} }),
        readEditor: async () => ({ editorSessionId: 'palette-editor', task, fields: {} }), closeEditor: async () => {} }, 'route');
    });
    await page.addStyleTag({ content: ['apps/web/src/styles/theme.css', 'apps/web/src/ui/theme.css']
      .map(file => fs.readFileSync(path.join(hostRoot, file), 'utf8')).join('\n') });
    await page.getByRole('button', { name: '编辑签到', exact: true }).click();
    await page.getByRole('textbox', { name: '任务名称', exact: true }).fill('Changed task');
    await page.locator('.checkin-editor').getByRole('button', { name: '关闭', exact: true }).click();
    await page.locator('.checkin-editor').waitFor({ state: 'detached' });
    await page.getByRole('button', { name: '编辑签到', exact: true }).click();
    for (const [theme, system] of [['dark', 'dark'], ['light', 'light'], ['system', 'dark'], ['system', 'light']]) {
      await page.emulateMedia({ colorScheme: system });
      const colors = await page.evaluate(theme => {
        document.body.dataset.theme = theme;
        document.body.style.setProperty('--accent', '#257045');
        const notice = getComputedStyle(document.querySelector('nexus-toast.draft-restored-toast'));
        const field = getComputedStyle(document.querySelector('[data-unsaved=true]'));
        return { outline: field.outlineColor, border: notice.borderTopColor };
      }, theme);
      const expected = (theme === 'light' || theme === 'system' && system === 'light') ? 'rgb(166, 106, 11)' : 'rgb(246, 191, 97)';
      if (colors.outline !== expected || colors.border !== expected)
        throw Error('Restored draft warning did not follow ' + theme + '/' + system + ': ' + JSON.stringify(colors));
    }
  });
}
