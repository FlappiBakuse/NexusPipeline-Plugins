import { choose, confirm, fieldHelp } from './controls.mjs';
export async function runAdditionalCases({ page, test, reportRoot }) {
  await test('wallpaper rebases rapid rotation mode changes after a revision conflict', async () => {
    await page.evaluate(async () => {
      let state = { revision: 1, enabled: false, effectiveEnabled: false, assets: [], order: [],
        rotation: { mode: 'off', intervalMinutes: 30, epochUnixMs: 0 },
        effects: { blurPx: 0, dimPercent: 20, surfaceTransparencyPercent: 0, secondaryTransparency: true } };
      const writes = [];
      const firstSave = Promise.withResolvers();
      const result = window.rotationResult = { writes, release: firstSave.resolve, conflicts: 0, errorToasts: 0 };
      await window.testMount('custom-wallpaper', {
        connectionKind: 'local', subscribe: () => () => {},
        async invoke(operation, input) {
          if (operation === 'read-state') return state;
          if (operation !== 'save-settings') throw Error('Unexpected wallpaper operation: ' + operation);
          const { revision: expectedRevision, patch } = input;
          writes.push({ revision: expectedRevision, ...patch.rotation });
          if (writes.length === 1) await firstSave.promise;
          if (writes.length === 2) {
            state = { ...state, revision: 3, rotation: { ...state.rotation, epochUnixMs: 300 } };
          }
          if (expectedRevision !== state.revision) {
            result.conflicts++;
            throw Object.assign(Error('Revision conflict'), { status: 409, code: 'revision_conflict' });
          }
          const revision = state.revision + 1;
          state = { ...state, revision, rotation: { ...patch.rotation, epochUnixMs: revision * 100 } };
          result.saved = state.rotation;
          return state;
        },
      }, 'settings.panels', 'zh-CN', true);
      const status = window.fixture.element.querySelector('nexus-toast.plugin-status');
      new MutationObserver(() => {
        if (status.classList.contains('plugin-error')) result.errorToasts++;
      }).observe(status, { attributes: true, attributeFilter: ['class'] });
    });
    await page.locator('.wallpaper-settings').getByRole('button').first().click();
    const mode = page.locator('.wallpaper-rotation nexus-select');
    try {
      await choose(mode, 'startup');
      await page.waitForFunction(() => window.rotationResult.writes.length === 1);
      await choose(mode, 'timer');
    } finally {
      await page.evaluate(() => window.rotationResult.release());
    }
    await page.waitForFunction(() => document.querySelector('.wallpaper-intro nexus-badge').tone !== 'info');
    const result = await page.evaluate(() => {
      const { writes, conflicts, saved, errorToasts } = window.rotationResult;
      return { writes, conflicts, saved, errorToasts };
    });
    if (result.conflicts !== 1 || result.writes.length !== 3 || result.writes[0].mode !== 'startup' ||
        result.writes[1].mode !== 'timer' || result.writes[2].revision !== 3 || result.writes[2].epochUnixMs !== 300 ||
        result.saved?.mode !== 'timer' || result.saved.epochUnixMs !== 400 || result.errorToasts)
      throw Error('Wallpaper did not rebase the timer selection cleanly: ' + JSON.stringify(result));
  });

  for (const code of ['resource_unavailable', undefined]) {
    await test(`wallpaper surfaces a settings conflict without replay/${code ?? 'missing-code'}`, async () => {
      await page.evaluate(async code => {
        const calls = [];
        window.wallpaperSaveCalls = calls;
        const state = { revision: 1, enabled: false, effectiveEnabled: false, assets: [], order: [],
          rotation: { mode: 'off', intervalMinutes: 30, epochUnixMs: 0 },
          effects: { blurPx: 0, dimPercent: 20, surfaceTransparencyPercent: 0, secondaryTransparency: true } };
        await window.testMount('custom-wallpaper', {
          connectionKind: 'local', subscribe: () => () => {},
          async invoke(operation, input, _signal, operationId) {
            calls.push({ operation, operationId });
            if (operation === 'read-state') return state;
            if (operation !== 'save-settings') throw Error('Unexpected wallpaper operation: ' + operation);
            if (!input.patch.enabled) throw Error('Expected the wallpaper enable patch');
            const failure = Object.assign(Error('private-fixture-io-detail'), { status: 409, uncertain: false });
            if (code) failure.code = code;
            throw failure;
          },
        }, 'settings.panels', 'zh-CN', true);
      }, code);
      await page.locator('.wallpaper-settings').getByRole('button').first().click();
      const toggle = page.locator('.wallpaper-switches').getByRole('switch', { name: '启用自定义壁纸' });
      const start = await page.evaluate(() => window.wallpaperSaveCalls.length);
      await toggle.click();
      await page.getByText('未收到本次保存的最终确认，请刷新页面核对当前设置是否已生效。', { exact: true }).first().waitFor();
      await page.waitForFunction(() => !document.querySelector('.wallpaper-panel [inert]'));
      const calls = await page.evaluate(start => window.wallpaperSaveCalls.slice(start), start);
      if (calls.length !== 1 || calls[0].operation !== 'save-settings' || !calls[0].operationId || await toggle.isChecked() ||
          await page.getByText('private-fixture-io-detail', { exact: true }).count())
        throw Error('Wallpaper replayed the write, leaked error details, or retained the optimistic setting');
    });
  }
  await test('wallpaper appearance mount hide resume and dispose', async () => {
    const result = await page.evaluate(async () => {
      const state = { revision: 1, enabled: true, effectiveEnabled: true,
        assets: [{ id: 'a', name: 'A', sizeBytes: 1, palette: {
          '--accent': 'hsl(0 100% 50%)', '--accent-strong': 'hsl(120 100% 50%)',
          '--wallpaper-card-dark': 'hsl(240 100% 50%)', '--wallpaper-card-light': '#ffffff',
        } }], order: ['a'], currentId: 'a',
        rotation: { mode: 'off', intervalMinutes: 1 },
        effects: { blurPx: 4, dimPercent: 25, surfaceTransparencyPercent: 20, secondaryTransparency: true } };
      let reads = 0;
      let created = 0;
      let revoked = 0;
      const create = URL.createObjectURL;
      const revoke = URL.revokeObjectURL;
      URL.createObjectURL = (...args) => { created++; return create(...args); };
      URL.revokeObjectURL = (...args) => { revoked++; return revoke(...args); };
      try {
        await window.testMount('custom-wallpaper', {
          connectionKind: async () => 'remote', readState: async () => state,
          readAsset: async () => { reads++; return window.fixturePng(); },
          advanceRotation: async () => state, subscribe: () => () => {},
        }, 'application.appearance');
        await new Promise(resolve => setTimeout(resolve, 60));
        const shown = !!window.fixture.element.querySelector('.wallpaper-appearance-image')?.style.backgroundImage;
        const theme = structuredClone(window.fixtureAppearance);
        const initialReads = reads;
        window.fixture.hide();
        const hidden = !window.fixture.element.querySelector('.wallpaper-appearance-image')?.style.backgroundImage;
        const retained = Object.entries(theme).every(([key, value]) => window.fixtureAppearance?.[key] === value);
        const hiddenReads = reads;
        await new Promise(resolve => setTimeout(resolve, 50));
        window.fixture.show();
        await new Promise(resolve => setTimeout(resolve, 60));
        const resumed = !!window.fixture.element.querySelector('.wallpaper-appearance-image')?.style.backgroundImage;
        window.fixture.cleanup();
        const restored = window.fixtureAppearance === null;
        window.fixture.dispose();
        return { shown, hidden, resumed, theme, retained, restored,
          reads, initialReads, hiddenReads, created, revoked,
          detached: !document.querySelector('.wallpaper-appearance') };
      } finally { URL.createObjectURL = create; URL.revokeObjectURL = revoke; }
    });
    if (!result.shown || !result.hidden || !result.resumed || !result.retained || !result.restored ||
      result.theme?.accent !== '#ff0000' || result.theme?.accentStrong !== '#00ff00' ||
      result.theme?.cardDark !== '#0000ff' || result.theme?.cardOpacity !== 0.8 ||
      !result.theme?.secondaryTransparent || result.initialReads < 1 ||
      result.hiddenReads !== result.initialReads || result.reads !== result.initialReads ||
      result.created !== result.revoked || !result.detached)
      throw new Error(`Wallpaper appearance lifecycle mismatch: ${JSON.stringify(result)}`);
  });

  await test('wallpaper displays the selected image after its first visible read', async () => {
    await page.evaluate(() => {
      const state = { revision: 1, enabled: true, effectiveEnabled: true,
        assets: [{ id: 'a', name: 'A', sizeBytes: 1 }], order: ['a'], currentId: 'a',
        rotation: { mode: 'off', intervalMinutes: 1 },
        effects: { blurPx: 0, dimPercent: 0, surfaceTransparencyPercent: 0, secondaryTransparency: false } };
      window.wallpaperMount = window.testMount('custom-wallpaper', {
        readState: async () => state,
        readAsset: id => {
          if (id !== state.currentId) throw Error('Requested another wallpaper');
          return new Promise(resolve => { window.releaseWallpaper = () => resolve(window.fixturePng()); });
        },
        subscribe: () => () => {},
      }, 'application.appearance');
    });
    try {
      await page.waitForFunction(() => !!window.releaseWallpaper);
      if (await page.locator('.wallpaper-appearance').isVisible()) throw Error('Wallpaper displayed before its asset was ready');
      await page.evaluate(async () => { window.releaseWallpaper(); await window.wallpaperMount; });
      const image = page.locator('.wallpaper-appearance-image');
      await image.waitFor({ state: 'visible' });
      const matches = await image.evaluate(async element => {
        const url = /^url\("(blob:[^"]+)"\)$/.exec(element.style.backgroundImage)?.[1];
        if (!url) return false;
        const displayed = new Uint8Array(await (await fetch(url)).arrayBuffer());
        const expected = new Uint8Array(await window.fixturePng().arrayBuffer());
        return displayed.length === expected.length && displayed.every((value, index) => value === expected[index]);
      });
      if (!matches) throw Error('First displayed wallpaper differs from the selected image');
    } finally { await page.evaluate(() => window.fixture?.dispose()); }
  });
  await test('screenshot rejects oversized dimensions before preview', async () => {
    await page.evaluate(async () => {
      const bytes = new Uint8Array(24);
      bytes.set([137, 80, 78, 71, 13, 10, 26, 10]);
      new DataView(bytes.buffer).setUint32(16, 100000);
      new DataView(bytes.buffer).setUint32(20, 100000);
      await window.testMount('live-screenshot', { readFrame: async () => ({ state: 'ready',
        blob: new Blob([bytes], { type: 'image/png' }) }) }, 'execution.running.preview');
    });
    await page.getByText('暂时无法获取游戏窗口画面').waitFor();
    if (await page.locator('.screenshot-image[src]').count()) throw new Error('Oversized frame reached DOM');
  });
  await test('wallpaper remote startup and due refresh', async () => {
    const result = await page.evaluate(async () => {
      let reads = 0;
      let advances = 0;
      const state = { revision: 1, enabled: true, effectiveEnabled: true,
        assets: [{ id: 'a', name: 'A', sizeBytes: 1 }], order: ['a'], currentId: 'a',
        rotation: { mode: 'timer', intervalMinutes: 1,
          nextSwitchAt: new Date(Date.now() - 1000).toISOString() },
        effects: { blurPx: 0, dimPercent: 0, surfaceTransparencyPercent: 0, secondaryTransparency: true } };
      await window.testMount('custom-wallpaper', {
        connectionKind: async () => 'remote', readState: async () => { reads++; return state; },
        advanceRotation: async () => { advances++; return state; },
        subscribe: () => () => {}, readAsset: async () => window.fixturePng(),
        setAppearance: () => {}, clearAppearance: () => {},
      }, 'settings.panels');
      await new Promise(resolve => setTimeout(resolve, 1200));
      return { reads, advances };
    });
    if (result.advances !== 0 || result.reads < 2)
      throw new Error(`Remote startup/due refresh mismatch: ${JSON.stringify(result)}`);
  });

  await test('wallpaper overdue retry bound and subscription recovery', async () => {
    const result = await page.evaluate(async () => {
      const nativeTimeout = window.setTimeout;
      const nativeClear = window.clearTimeout;
      const nativeDecode = window.createImageBitmap;
      const timers = new Map();
      let timerId = 0;
      let finishDecode;
      const decoded = new Promise(resolve => { finishDecode = resolve; });
      const settle = () => new Promise(resolve => nativeTimeout(resolve, 0));
      const runRotationTimer = async () => {
        const [id, run] = timers.entries().next().value;
        timers.delete(id);
        run();
        await settle();
      };
      window.setTimeout = (callback, delay, ...args) => {
        if (delay !== 1000) return nativeTimeout(callback, delay, ...args);
        const id = --timerId;
        timers.set(id, () => callback(...args));
        return id;
      };
      window.clearTimeout = id => { if (!timers.delete(id)) nativeClear(id); };
      window.createImageBitmap = async (...args) => {
        const bitmap = await nativeDecode(...args);
        finishDecode();
        return bitmap;
      };
      let reads = 0;
      let push;
      let releaseAsset;
      const state = { revision: 1, enabled: true, effectiveEnabled: true,
        assets: [{ id: 'a', name: 'A', sizeBytes: 1 }], order: ['a'], currentId: 'a',
        rotation: { mode: 'timer', intervalMinutes: 1,
          nextSwitchAt: new Date(Date.now() - 1000).toISOString() },
        effects: { blurPx: 0, dimPercent: 0, surfaceTransparencyPercent: 0, secondaryTransparency: true } };
      try {
        await window.testMount('custom-wallpaper', {
          connectionKind: async () => 'remote',
          readState: async () => { if (reads++ === 0) return state; throw Error('offline'); },
          advanceRotation: async () => state, subscribe: listener => { push = listener; return () => {}; },
          readAsset: () => new Promise(resolve => { releaseAsset = resolve; }),
          setAppearance: () => {}, clearAppearance: () => {},
        }, 'settings.panels');
        if (!releaseAsset || timers.size !== 1) throw new Error('Initial asset was not held with a due rotation timer');
        const initialReads = reads;
        await runRotationTimer();
        const stalledReads = reads - initialReads;
        releaseAsset(window.fixturePng());
        await decoded;
        await settle();
        for (let attempt = 0; timers.size && attempt < 9; attempt++) await runRotationTimer();
        const bounded = reads - initialReads;
        const stopped = timers.size === 0;
        push({ ...state, revision: 2, rotation: { ...state.rotation, mode: 'off' } });
        await settle();
        return { stalledReads, bounded, stopped, recovered: !window.fixture.element.textContent.includes('壁纸读取失败') };
      } finally {
        window.setTimeout = nativeTimeout;
        window.clearTimeout = nativeClear;
        window.createImageBitmap = nativeDecode;
      }
    });
    if (result.stalledReads !== 0 || result.bounded < 1 || result.bounded > 8 || !result.stopped || !result.recovered)
      throw new Error(`Overdue retry/recovery mismatch: ${JSON.stringify(result)}`);
  });

  await test('activities stale cache and late cover', async () => {
    const result = await page.evaluate(async () => {
      let release;
      let created = 0;
      const original = URL.createObjectURL;
      URL.createObjectURL = (...args) => { created++; return original(...args); };
      const state = { revision: 1, selectedFeedIds: ['one'], rotationSeconds: 30,
        pauseOnHover: true, pauseWhenHidden: true, pauseOnInteraction: true,
        refreshOperation: { status: 'partial', checkedFeedCount: 2, changedFeedCount: 1,
          failedFeedCount: 1, imageFailureCount: 0 },
        feeds: [{ id: 'one', game: 'Game', server: 'CN', progressionId: 'cn',
          contentLocale: 'zh-CN', enabled: true, cacheState: 'stale', lastGoodAt: '2026-10-20',
          overview: { title: 'Cached Event', coverId: 'cover' }, events: [] }] };
      await window.testMount('game-activities', { readState: async () => state,
        saveSettings: async next => next, refreshAll: async () => state,
        readCover: () => new Promise(resolve => { release = resolve; }), subscribe: () => () => {},
      }, 'overview.cards');
      await new Promise(resolve => setTimeout(resolve, 30));
      const cacheVisible = window.fixture.element.querySelector('.activity-slide[aria-hidden=false] h3')?.textContent === 'Cached Event'
        && window.fixture.element.querySelector('nexus-toast[role=alert]')?.message === '部分失败，保留原数据';
      window.fixture.hide();
      release(new Blob(['late']));
      await new Promise(resolve => setTimeout(resolve, 20));
      URL.createObjectURL = original;
      return { cacheVisible, created };
    });
    if (!result.cacheVisible || result.created) throw new Error(`Cache/late cover mismatch: ${JSON.stringify(result)}`);
  });

  await test('checkin reorder run delete and editor cleanup', async () => {
    await page.evaluate(async () => {
      const task = id => ({ id, name: id, remark: '', enabled: true, games: {}, schedules: [],
        notification: { enabled: false, notificationTaskIds: [] }, isRunning: false,
        nextRunAt: null, recentRun: null });
      let state = { revision: 1, timeZoneId: 'Asia/Shanghai', tasks: [task('First'), task('Second')],
        platforms: [], notificationTasks: [] };
      window.checkinOperations = [];
      const update = () => ({ ...state, revision: ++state.revision });
      await window.testMount('game-checkin', {
        readState: async () => state,
        reorderTasks: async ids => { window.checkinOperations.push(['reorder', ...ids]);
          state = { ...update(), tasks: ids.map(id => state.tasks.find(item => item.id === id)) }; return state; },
        runTask: async id => { window.checkinOperations.push(['run', id]); return update(); },
        deleteTask: async id => { window.checkinOperations.push(['delete', id]);
          state = { ...update(), tasks: state.tasks.filter(item => item.id !== id) }; return state; },
        openEditor: async () => ({ editorSessionId: 'editor', fields: {} }),
        readEditor: async () => ({ editorSessionId: 'editor', fields: {} }),
        closeEditor: async id => { window.checkinOperations.push(['close', id]); },
        saveTask: async () => state, revealCredential: async () => ({ value: '', remainingSeconds: 1 }),
        hasRevealGrant: async () => false, confirmReveal: async () => {}, beginBrowserLogin: async () => ({ candidateId: '' }),
        cancelBrowserLogin: async () => {}, prepareTajiduo: async () => ({ operationId: '' }),
        sendTajiduoCode: async () => {}, loginTajiduo: async () => ({ candidateId: '', platformId: '' }),
        cancelTajiduo: async () => {},
      }, 'route');
    });
    await page.getByText('First', { exact: false }).first().waitFor();
    await page.locator('nexus-sortable-list nexus-drag-handle').last().press('ArrowUp');
    await page.getByRole('button', { name: '立即签到', exact: true }).first().click();
    await page.getByRole('button', { name: '删除签到', exact: true }).first().click();
    await confirm(page);
    await page.getByText('添加签到任务').click();
    await page.locator('.checkin-editor').waitFor();
    await page.locator('.checkin-editor').getByRole('button', { name: '取消', exact: true }).click();
    await page.waitForFunction(() => window.checkinOperations.some(([operation]) => operation === 'close'));
    const operations = await page.evaluate(() => window.checkinOperations);
    if (!['reorder', 'run', 'delete', 'close'].every(name => operations.some(item => item[0] === name)))
      throw new Error(`Missing checkin operation: ${JSON.stringify(operations)}`);
  });

  await test('maa interface choice and root invalidation', async () => {
    await page.evaluate(async () => {
      const profile = { profileId: 'saved', revision: '', packageRoot: 'D:/old',
        interfacePath: 'interface.json', nativeDirectory: 'native', nativeVersion: '1',
        language: 'zh_cn', controller: 'adb', resource: 'main', taskOccurrences: [], options: {},
        resourceOptions: {}, controllerOptions: {},
        sourceBinding: { sourceKind: 'mxu', sourceInstanceId: 'one' },
        sourceSnapshot: { saved: true }, dependencyLock: { saved: true },
        runtimeInputs: { saved: true }, authorizedFingerprint: 'old-authority' };
      const schema = { projectName: 'Maa Root', projectVersion: '1',
        controllers: [{ name: 'adb', label: 'ADB', type: 'Adb' }],
        resources: [{ name: 'main', label: 'Main' }], tasks: [], options: {}, presets: [] };
      window.maaDraft = null;
      await window.testMount('maa-framework', {
        readEditor: async () => ({ providerId: 'maa-framework', mode: 'script', packageRoot: 'D:/new', profile }),
        discover: async () => ({ interfaceCandidates: ['interface.json', 'alt.json'],
          candidates: [{ id: 'source', name: 'Source', kind: 'mxu', instanceId: 'one' }], schema }),
        inspect: async () => ({ schema }), preview: async () => ({}), applyPreset: async value => value,
        previewImport: async () => ({ details: {} }),
        publishDraft: (_context, value) => { window.maaDraft = value; },
        saveBinding: async () => {},
      }, 'automation.script.editor');
    });
    const interfaceField = page.locator('nexus-select[aria-label="项目接口"]');
    await fieldHelp(page, interfaceField, '请先选择项目接口，再继续编辑配置。');
    await choose(interfaceField, 'alt.json');
    await page.getByText('高级设置').click();
    await page.getByText('Controller', { exact: true }).waitFor();
    const draft = await page.evaluate(() => window.maaDraft);
    if (draft?.packageRoot !== 'D:/new' || draft?.interfacePath !== 'alt.json' || draft?.sourceBinding !== null || draft?.dependencyLock !== null
      || draft?.authorizedFingerprint !== '')
      throw new Error(`Maa root authority survived change: ${JSON.stringify(draft)}`);
  });

  await test('activities failed Save retains the draft and Cancel keeps confirmed values', async () => {
    await page.evaluate(async () => {
      window.activityWrites = 0;
      const state = { revision: 1, settingsRevision: 1, selectedFeedIds: ['cn'], rotationSeconds: 30,
        gameOrder: ['genshin-impact'], progressions: { 'genshin-impact': 'cn' },
        pauseOnHover: true, pauseWhenHidden: true, feeds: [
          { id: 'cn', game: 'genshin-impact', server: 'CN', progressionId: 'cn', contentLocale: 'zh-CN',
            enabled: true, overview: { title: 'CN' }, events: [] },
          { id: 'jp', game: 'genshin-impact', server: 'JP', progressionId: 'jp', contentLocale: 'ja-JP',
            enabled: true, overview: { title: 'JP' }, events: [] }],
        progressionOptions: { 'genshin-impact': [{ value: 'cn', label: 'CN' }, { value: 'jp', label: 'JP' }] } };
      await window.testMount('game-activities', { readState: async () => state,
        saveSettings: async () => { window.activityWrites++; throw Error('fixture save failed'); },
        refreshAll: async () => state, readCover: async () => new Blob(), subscribe: () => () => {},
      }, 'overview.cards');
    });
    await page.getByRole('button', { name: '活动设置', exact: true }).click();
    const selection = page.locator('nexus-select[aria-label="原神 内容进度"]');
    await choose(selection, 'jp');
    if (await page.evaluate(() => window.activityWrites) !== 0) throw Error('Draft selection submitted before Save');
    await page.locator('nexus-modal').getByRole('button', { name: '保存', exact: true }).click();
    await page.getByText('fixture save failed').waitFor();
    if (await selection.evaluate(element => element.value) !== 'jp' || await page.locator('dialog[open]').count() !== 1)
      throw new Error('Failed Save lost its draft or error surface');
    await page.locator('nexus-modal').getByRole('button', { name: '取消', exact: true }).click();
    await page.locator('nexus-modal').waitFor({ state: 'detached' });
    await page.getByRole('button', { name: '活动设置', exact: true }).click();
    if (await page.locator('nexus-select[aria-label="原神 内容进度"]').evaluate(element => element.value) !== 'cn')
      throw new Error('Activity setting reopened with an uncommitted value');
    if (await page.evaluate(() => window.activityWrites) !== 1) throw new Error('Cancelling an unchanged activity setting wrote settings');
  });

  await test('checkin failed save retains draft through hide and retry', async () => {
    await page.evaluate(async () => {
      let state = { revision: 1, timeZoneId: 'Asia/Shanghai', tasks: [], platforms: [], notificationTasks: [] };
      window.checkinSaves = 0;
      window.checkinReads = 0;
      await window.testMount('game-checkin', { readState: async () => { window.checkinReads++; return state; },
        openEditor: async () => ({ editorSessionId: 'draft', fields: {} }),
        readEditor: async () => ({ editorSessionId: 'draft', fields: {} }),
        closeEditor: async () => {},
        saveTask: async (_operationId, draft) => { if (++window.checkinSaves === 1) throw Error('fixture conflict');
          state = { ...state, revision: 2, tasks: [{ ...draft, id: 'saved', isRunning: false }] }; return state; },
        deleteTask: async () => state, reorderTasks: async () => state, runTask: async () => state,
        revealCredential: async () => ({ value: '', remainingSeconds: 1 }), hasRevealGrant: async () => false, confirmReveal: async () => {},
        beginBrowserLogin: async () => ({ candidateId: '' }), cancelBrowserLogin: async () => {},
        prepareTajiduo: async () => ({ operationId: '' }), sendTajiduoCode: async () => {},
        loginTajiduo: async () => ({ candidateId: '', platformId: '' }), cancelTajiduo: async () => {},
      }, 'route');
    });
    await page.getByText('添加签到任务').click();
    const name = page.locator('.checkin-editor nexus-text-input').first().locator('input');
    await name.fill('冲突后保留');
    await page.getByRole('switch', { name: '启用此任务', exact: true }).click();
    await page.locator('.checkin-editor').getByText('保存', { exact: true }).click();
    await page.getByText('fixture conflict').waitFor();
    await page.evaluate(() => window.fixture.hide());
    const reads = await page.evaluate(() => window.checkinReads);
    await page.waitForTimeout(100);
    if (await page.evaluate(() => window.checkinReads) !== reads) throw new Error('Hidden checkin polled');
    await page.evaluate(() => window.fixture.show());
    if (await name.inputValue() !== '冲突后保留') throw new Error('Hidden draft was lost');
    await page.locator('.checkin-editor').getByText('保存', { exact: true }).click();
    await page.getByText('冲突后保留').waitFor();
    if (await page.evaluate(() => window.checkinSaves) !== 2) throw new Error('Checkin retry did not save');
  });
  const { runLocaleCases } = await import('./locale-cases.mjs');
  await runLocaleCases({ page, test, reportRoot });
  const { checkinEditorCases } = await import('./checkin-editor-cases.mjs');
  await checkinEditorCases({ page, test });
  const { maaEditorCases } = await import('./maa-editor-cases.mjs');
  await maaEditorCases({ page, test });
  const { maaScriptCases } = await import('./maa-project-cases.mjs');
  await maaScriptCases({ page, test });
}
