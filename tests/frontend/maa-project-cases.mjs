import { choose, confirm } from './controls.mjs';
const bindingSurface = 'automation.binding.editor';

export async function mountProject(page, surface, fresh, sourcePreviewAllowed = fresh, connectionKind = 'local') {
  await page.evaluate(async ({ surface, fresh, sourcePreviewAllowed, connectionKind }) => {
    const source = { Kind: 'mxu', Path: 'config/mxu.json', InstanceId: 'one' };
    const selection = { InterfacePath: 'assets/interface.json', ClientKind: 'mxu', Language: 'zh_cn', Source: source };
    const id = 'a03b85a1-cd1f-447b-b397-4ab756789012';
    const imported = { Controller: 'win', Resource: 'main', Tasks: [{ Id: id, SourceId: 'source-task-one', Name: 'Daily',
      Order: 0, Enabled: true, RepeatCount: 1, Options: {}, DefinitionKnown: true }], Pretasks: [],
      GlobalOptions: { Login: { user: 'original-user' } }, ResourceOptions: {}, ControllerOptions: {} };
    const schema = { name: 'Production Maa', version: '1', controller: [{ name: 'win', label: 'Win32', type: 'Win32' },
      { name: 'android', label: 'Android', type: 'Adb' }],
      resource: [{ name: 'main', label: 'Main' }], task: [{ name: 'Daily', label: 'Daily', default_check: true, repeatable: true }],
      option: { Login: { label: 'Credentials', type: 'input', inputs: [{ name: 'user' }, { name: 'secret', password: true }] },
        Mode: { label: 'Run mode', type: 'select', default_case: 'normal', cases: [
          { name: 'normal', label: 'Normal', option: ['Details'] }, { name: 'fast', label: 'Fast' }] },
        Details: { label: 'Details', type: 'input', inputs: [{ name: 'count', default: '3' }] } },
      global_option: ['Login', 'Mode'], preset: [{ name: 'daily-only', label: 'Daily only' }] };
    const state = { revision: fresh ? 0 : 1, selection: fresh ? null : selection,
      calls: [], attempts: [], commits: 0, previews: new Map() };
    const view = chosen => {
      const profile = { ...structuredClone(imported), ...structuredClone(chosen.Profile ?? {}) };
      for (const key of ['Tasks', 'Pretasks']) profile[key] = profile[key].map(row => ({ ...row,
        SourceId: row.SourceId || 'nexus-profile:' + row.Id, DefinitionKnown: true }));
      return { format: 'maa.editor.index', version: 1, selection: chosen,
        compilation: { canExecute: true, snapshotFingerprint: 'a'.repeat(64), compilationFingerprint: 'b'.repeat(64) },
        schema, translations: {}, configurationBindings: [], diagnostics: [], profile };
    };
    const listeners = new Set();
    state.wake = () => listeners.forEach(listener => listener());
    const transport = { connectionKind, subscribe: listener => { listeners.add(listener); return () => listeners.delete(listener); },
      async project(_context, action, input, _signal, operationId) {
        state.calls.push({ action, input: structuredClone(input), operationId });
        if (action === 'context') return { providerId: 'maa-framework', compilerId: 'project', ...(surface === 'automation.script.editor' ? { scriptRevision: 1 } : { bindingRevision: 1 }),
          selectionRevision: state.revision, sourcePreviewAllowed, scriptName: 'Production Maa', selection: structuredClone(state.selection) };
        if (action === 'discover') return { Interfaces: ['assets/interface.json'], Sources: [
          { Id: 'mxu-one', Name: 'one', ...source },
          ...(fresh ? [{ Id: 'mxu-two', Name: 'two', ...source, InstanceId: 'two' }] : [])] };
        if (action === 'preview') {
          if (input.selection?.SourcePreview && !sourcePreviewAllowed) throw Error('fixture_mounted_source_preview_forbidden');
          if (fresh && sourcePreviewAllowed && (!input.selection?.SourcePreview || input.selection.Source?.InstanceId !== 'one' ||
            input.selection.Runtime?.NativeDirectory !== 'native')) throw Error('fixture_unsaved_source_preview_unbound');
          const encoder = new TextEncoder(), previewId = crypto.randomUUID(), rootIndex = 'editor-index';
          const encode = value => encoder.encode(JSON.stringify(value));
          const base64 = bytes => btoa(String.fromCharCode(...bytes));
          const projection = view(input.selection ?? state.selection);
          const assets = new Map([[rootIndex, encode(projection)]]);
          if (fresh && sourcePreviewAllowed) {
            projection.translations = { fixture: '跨页' };
            const bytes = encode(projection);
            const split = bytes.indexOf(encoder.encode('跨')[0]) + 1;
            const pages = ['editor-data-0', 'editor-data-1'];
            assets.set(rootIndex, encode({ pages }));
            assets.set(pages[0], encode(base64(bytes.slice(0, split))));
            assets.set(pages[1], encode(base64(bytes.slice(split))));
          }
          state.previews.set(previewId, assets);
          return { previewId, rootIndex };
        }
        if (action === 'page') {
          const bytes = state.previews.get(input.previewId)?.get(input.asset);
          if (!bytes) throw Error('fixture_preview_unbound');
          return { contentBase64: btoa(String.fromCharCode(...bytes)) };
        }
        if (action === 'release') return { released: state.previews.delete(input.previewId) };
        if (action !== 'select' || !operationId) throw Error('fixture_operation_unbound');
        state.attempts.push({ operationId, input: structuredClone(input) });
        if (input.expectedSelectionRevision !== state.revision) throw Error('fixture_revision_conflict');
        state.selection = structuredClone(input.selection);
        state.commits++;
        state.revision++;
        return { operationId, revision: state.revision, isNew: true };
      },
      invoke: async () => { throw Error('fixture_unexpected_generic_operation'); }
    };
    window.maaProject = state;
    window.maaTransport = transport;
    await window.testMount('maa-framework', transport, surface, 'zh-CN', true);
  }, { surface, fresh, sourcePreviewAllowed, connectionKind });
  if (fresh) return;
  if (surface === 'automation.script.editor') await page.getByRole('button', { name: '高级设置', exact: true }).click();
  await page.getByRole('button', { name: '读取项目', exact: true }).click();
  await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).waitFor();
}

export async function previewSave(page, mode = '') {
  await page.getByRole('button', { name: '只读执行预览', exact: true }).click();
  await page.locator('.maa-output').filter({ hasText: '"canExecute": true' }).waitFor();
  await page.evaluate(value => { window.maaProject.mode = value; }, mode);
  await page.getByRole('button', { name: '保存用户配置', exact: true }).click();
  await confirm(page);
}

export async function maaProjectCases({ page, test }) {
  await test('Maa script and project actions share spacing and reflow without clipping', async () => {
    const initial = page.viewportSize();
    try {
      await mountProject(page, 'automation.script.editor', true);
      for (const width of [1280, 402, 360, 320]) {
        await page.setViewportSize({ width, height: 874 });
        const groups = await page.locator('.maa-actions').evaluateAll(nodes => nodes.map(group => ({
          gap: getComputedStyle(group).gap,
          boxes: [...group.querySelectorAll('nexus-button')].map(item => {
            const { left, right, top, bottom, height } = item.getBoundingClientRect();
            return { left, right, top, bottom, height };
          })
        })));
        const gap = width === 1280 ? 12 : 10;
        const [script, project] = groups;
        if (groups.length !== 2 || groups.some(group => group.gap !== gap + 'px') ||
            project.boxes[0].top - script.boxes.at(-1).bottom !== gap)
          throw Error('Inconsistent action spacing at ' + width);
        const buttons = groups.flatMap(group => group.boxes);
        if (buttons.some(box => box.left < 0 || box.right > width || (width < 720 && box.height < 46)) ||
            (width <= 360 && buttons.some(box => box.left !== buttons[0].left)) ||
            (width === 402 && (buttons[1].left - buttons[0].right !== gap ||
              buttons.at(-1).left !== buttons[0].left || buttons.at(-1).right !== buttons[1].right)))
          throw Error('Incorrect action layout at ' + width);
      }
    } finally {
      await page.setViewportSize(initial);
    }
  });
  await test('Maa validation opens invalid runtime fields and blocks incomplete project actions', async () => {
    await mountProject(page, bindingSurface, false);
    const button = name => page.getByRole('button', { name, exact: true });
    const input = name => page.locator(`nexus-text-input[aria-label="${name}"]`);
    const marked = async (field, message) => {
      await page.getByText(message, { exact: true }).waitFor();
      if (await field.getAttribute('aria-invalid') !== 'true' ||
          !await field.evaluate(element => document.activeElement === element))
        throw Error('Expected a marked, focused Maa field: ' + message);
    };
    const correct = async (field, value) => {
      await field.locator('input').fill(value);
      if (await field.getAttribute('aria-invalid') === 'true') throw Error('Maa error did not clear');
    };
    const before = await page.evaluate(() => window.maaProject.calls.length);
    const runtime = page.locator('.maa-runtime-inputs');
    const fold = runtime.locator('summary');
    const save = button('保存用户配置');
    await fold.click();
    await button('添加运行程序').click();
    const program = input('项目程序名称');
    const path = input('程序或解释器相对路径');
    await program.locator('input').fill('   ');
    await fold.click();
    await save.click();
    await marked(program, '请填写有效且不重复的程序名称');
    if (!await runtime.evaluate(node => node.open) || await program.locator('input').inputValue() !== '   ')
      throw Error('Maa runtime did not reveal or retain the invalid program');
    await correct(program, 'python');
    await path.locator('input').fill('../python.exe');
    await save.click();
    await marked(path, '请填写有效的程序或解释器相对路径');
    await correct(path, 'bin/python.exe');
    await button('添加运行程序').click();
    await program.last().locator('input').fill('python');
    await save.click();
    await marked(program.last(), '请填写有效且不重复的程序名称');
    await correct(program.last(), 'runner');
    await correct(path.last(), 'bin/runner.exe');
    await button('添加运行目录').click();
    const directory = input('附加运行目录');
    await directory.locator('input').fill('C:/outside');
    await fold.click();
    await save.click();
    await marked(directory, '请填写有效且不重复的附加运行目录相对路径');
    await correct(directory, 'runtime/lib');

    const previewImport = button('预览显式导入');
    const source = input('导入源相对路径（只读）');
    const instance = input('源实例精确 ID');
    await source.locator('input').fill('   ');
    await previewImport.click();
    await marked(source, '请填写导入源相对路径');
    await correct(source, 'config/mxu.json');
    await previewImport.click();
    await marked(instance, '请填写有效的源实例精确 ID');
    await correct(instance, 'one');

    const preset = page.locator('nexus-select[aria-label="任务预设"]');
    await button('应用所选预设到草稿').click();
    await marked(preset, '请先选择预设');
    await choose(preset, 'daily-only');
    if (await preset.getAttribute('aria-invalid') === 'true') throw Error('Preset selection did not clear its error');
    const secret = input('Credentials / secret');
    await button('使用新密钥草稿').click();
    await marked(secret, '请输入新密钥');
    await correct(secret, 'fixture-secret');
    await correct(secret, '');
    if (await page.evaluate(() => window.maaProject.calls.length) !== before) throw Error('Invalid Maa action reached the transport');
    await previewSave(page);
    await page.getByText('已保存', { exact: true }).waitFor();
    if (await page.evaluate(() => window.maaProject.attempts.some(item => Object.hasOwn(item.input, 'protectedInputs'))))
      throw Error('Ordinary save submitted an untouched secret');
  });

  await test('Maa protects remote and insecure secret controls while saving ordinary fields', async () => {
    for (const [kind, secure] of [['remote', true], ['local', false]]) {
      if (!secure) await page.evaluate(() => Object.defineProperty(crypto, 'subtle', { value: undefined, configurable: true }));
      try {
        await mountProject(page, bindingSurface, false, false, kind);
        await page.getByText('请在宿主本机界面编辑受保护密钥', { exact: true }).waitFor();
        for (const name of ['使用新密钥草稿', '清除已存密钥']) {
          if (!await page.getByRole('button', { name, exact: true }).isDisabled())
            throw Error('A restricted secret action was enabled');
        }
        if (!await page.locator('nexus-text-input[aria-label="Credentials / secret"] input').isDisabled())
          throw Error('Restricted secret accepted plaintext');
        await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).fill('edited-without-secrets');
        await previewSave(page);
        await page.getByText('已保存', { exact: true }).waitFor();
        if (!await page.evaluate(() => window.maaProject.commits === 1 &&
            window.maaProject.selection.Profile.GlobalOptions.Login.user === 'edited-without-secrets' &&
            !Object.hasOwn(window.maaProject.attempts[0].input, 'protectedInputs')))
          throw Error('Restricted secret UI affected the ordinary configuration save');
      } finally {
        await page.evaluate(() => { window.fixture?.dispose(); delete crypto.subtle; });
      }
    }
  });

  await test('Production Maa editor previews an unsaved choice against mounted configurations', async () => {
    await mountProject(page, bindingSurface, true, false);
    const read = page.getByRole('button', { name: '读取项目', exact: true });
    await page.getByRole('textbox', { name: '原生 DLL 相对目录', exact: true }).fill('native');
    await read.click();
    await choose(page.locator('nexus-select[aria-label="来源配置"]'), 'mxu-one');
    await read.click();
    await page.locator('.maa-occurrence').filter({ hasText: 'Daily' }).first().waitFor();
    const preview = await page.evaluate(() => window.maaProject.calls.find(call => call.action === 'preview')?.input.selection);
    if (preview?.Source?.InstanceId !== 'one' || Object.hasOwn(preview, 'SourcePreview'))
      throw Error('Mounted configuration preview requires the selected source without the source preview flag');
  });
  await test('Production Maa editor reads a discovered source and previews tasks before saving', async () => {
    await mountProject(page, bindingSurface, true);
    const read = page.getByRole('button', { name: '读取项目', exact: true });
    await page.getByRole('textbox', { name: '原生 DLL 相对目录', exact: true }).fill('native');
    await read.click();
    await choose(page.locator('nexus-select[aria-label="来源配置"]'), 'mxu-one');
    await read.click();
    await page.locator('.maa-occurrence').filter({ hasText: 'Daily' }).first().waitFor();
    await page.getByRole('button', { name: '载入项目默认勾选任务', exact: true }).click();
    await page.getByRole('button', { name: '只读执行预览', exact: true }).click();
    await page.locator('.maa-output').filter({ hasText: '"canExecute": true' }).waitFor();
    const calls = await page.evaluate(() => window.maaProject.calls.map(call => call.action));
    if (calls.includes('select') || calls.filter(action => action === 'preview').length !== 2)
      throw Error('Maa source preview required a saved user configuration');
  });

  await test('Production Maa editor saves the controller and points device selection to NexusPipeline', async () => {
    await mountProject(page, bindingSurface, false);
    const guidance = page.getByText('请在 NexusPipeline 的运行目标配置中选择 PC 窗口或 Android 设备。', { exact: true });
    if (!await guidance.isVisible() || await page.getByText('运行时窗口选择', { exact: true }).count() ||
        await page.getByRole('button', { name: '查找并选择 Win32 窗口', exact: true }).count())
      throw Error('Win32 editor offered obsolete device selection or omitted the NexusPipeline target location');
    await choose(page.locator('nexus-select[aria-label="Controller"]'), 'android');
    if (!await guidance.isVisible() || await page.getByRole('textbox', { name: 'ADB.exe', exact: true }).count() ||
        await page.getByRole('textbox', { name: '精确 ADB serial/address', exact: true }).count())
      throw Error('Android editor offered obsolete device fields or omitted the NexusPipeline target location');
    await previewSave(page);
    await page.getByText('已保存', { exact: true }).waitFor();
    const saved = await page.evaluate(() => window.maaProject.selection.Profile);
    if (saved.Controller !== 'android' || saved.Resource !== 'main' || saved.GlobalOptions.Login.user !== 'original-user')
      throw Error('Maa project selection lost the controller, resource or options');
  });

  await test('Production Maa frontend edits independent tasks and saves its actual projected draft', async () => {
    await mountProject(page, bindingSurface, false);
    if (await page.locator('nexus-select[aria-label="Run mode"] input[role=combobox]').inputValue() !== 'Normal' ||
        await page.getByRole('textbox', { name: 'Details / count', exact: true }).inputValue() !== '3')
      throw Error('Production editor did not display projected defaults and their nested fields');
    await choose(page.locator('nexus-select[aria-label="添加任务条目"]'), 'Daily');
    await page.locator('.maa-occurrence').nth(1).waitFor();
    await page.getByRole('textbox', { name: 'Daily · 重复次数', exact: true }).first().fill('2');
    await page.evaluate(() => {
      const clone = window.structuredClone;
      window.maaProfileClones = 0;
      window.structuredClone = (value, options) => {
        if (value?.profileId && Array.isArray(value.taskOccurrences)) window.maaProfileClones++;
        return clone(value, options);
      };
      window.restoreMaaClone = () => { window.structuredClone = clone; };
    });
    try {
      await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).fill('edited-user');
      if (!await page.evaluate(() => window.maaProfileClones === 1)) throw Error('Maa input did not use one isolated profile copy');
    } finally { await page.evaluate(() => window.restoreMaaClone()); }
    await page.getByRole('textbox', { name: '原生 DLL 相对目录', exact: true }).fill('runtime/native');
    await page.locator('.maa-runtime-inputs summary').click();
    await page.getByRole('button', { name: '添加运行程序', exact: true }).click();
    await page.getByRole('textbox', { name: '项目程序名称', exact: true }).fill('python');
    await page.getByRole('textbox', { name: '程序或解释器相对路径', exact: true }).fill('python/python.exe');
    await page.getByRole('button', { name: '添加运行目录', exact: true }).click();
    await page.getByRole('textbox', { name: '附加运行目录', exact: true }).fill('python/Lib');
    await page.locator('.maa-occurrences').evaluate(element => {
      element.dispatchEvent(new CustomEvent('nexus-reorder', { detail: { ids: [...element.ids].reverse() } }));
    });
    await previewSave(page);
    await page.getByText('已保存', { exact: true }).waitFor();
    if (!await page.evaluate(() => {
      const state = window.maaProject, draft = state.selection.Profile;
      return state.commits === 1 && draft.Tasks.length === 2 && draft.Tasks[0].Id !== draft.Tasks[1].Id &&
        draft.Tasks[0].Order === 0 && draft.Tasks[1].RepeatCount === 2 && draft.GlobalOptions.Login.user === 'edited-user' &&
        !Object.hasOwn(draft.GlobalOptions, 'Mode') && !Object.hasOwn(draft.GlobalOptions, 'Details') &&
        state.calls.filter(call => call.action === 'preview').some(call => call.input.selection?.Profile?.Tasks.length === 2) &&
        state.selection.Runtime.NativeDirectory === 'runtime/native' &&
        state.selection.Runtime.Executables.python === 'python/python.exe' && state.selection.Runtime.Directories[0] === 'python/Lib';
    })) throw Error('Production frontend failed to retain task identity, order, repeat or input through preview and CAS save');
    await page.evaluate(async () => {
      window.fixture.dispose();
      await window.testMount('maa-framework', window.maaTransport, 'automation.binding.editor', 'zh-CN', true);
    });
    await page.getByRole('button', { name: '读取项目', exact: true }).click();
    if (await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).inputValue() !== 'edited-user')
      throw Error('Production frontend could not reopen its saved profile');
    await page.locator('.maa-occurrence').nth(1).waitFor();
    if (await page.getByRole('textbox', { name: '原生 DLL 相对目录', exact: true }).inputValue() !== 'runtime/native' ||
        await page.getByRole('textbox', { name: '程序或解释器相对路径', exact: true }).inputValue() !== 'python/python.exe' ||
        await page.getByRole('textbox', { name: '附加运行目录', exact: true }).inputValue() !== 'python/Lib')
      throw Error('Production frontend lost saved runtime files when reopening');
    await page.getByRole('textbox', { name: '导入源相对路径（只读）', exact: true }).fill('config/mxu.json');
    await page.getByRole('textbox', { name: '源实例精确 ID', exact: true }).fill('one');
    await page.getByRole('button', { name: '预览显式导入', exact: true }).click();
    await page.locator('.maa-output').filter({ hasText: '"canExecute": true' }).waitFor();
    if (!await page.evaluate(() => {
      const state = window.maaProject, selection = state.calls.filter(call => call.action === 'preview').at(-1).input.selection;
      return !selection.Profile && state.commits === 1 && selection.Runtime.NativeDirectory === 'runtime/native' &&
        selection.Runtime.Executables.python === 'python/python.exe' && selection.Runtime.Directories[0] === 'python/Lib';
    })) throw Error('Readonly configuration import lost runtime mapping or persisted the draft');
  });

}

export async function maaScriptCases({ page, test }) {
  await test('Production script editor saves and reopens independent choices without account authority or secret drafts', async () => {
    await mountProject(page, 'automation.script.editor', false);
    if (await page.locator('input[type=password]').count()) throw Error('Script editor offered account secret writes');
    await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).fill('script-project-user');
    await page.getByRole('button', { name: '只读执行预览', exact: true }).click();
    await page.locator('.maa-output').filter({ hasText: '"canExecute": true' }).waitFor();
    await page.getByRole('button', { name: '保存脚本项目配置', exact: true }).click();
    await confirm(page);
    await page.getByText('已保存', { exact: true }).waitFor();
    if (!await page.evaluate(() => window.maaProject.commits === 1 && window.maaProject.calls
      .filter(call => ['discover', 'preview', 'select'].includes(call.action))
      .every(call => call.input.expectedScriptRevision === 1 && !Object.hasOwn(call.input, 'expectedBindingRevision') &&
        !Object.hasOwn(call.input, 'protectedInputs')))) throw Error('Script command borrowed binding authority');
    await page.evaluate(async () => {
      window.fixture.dispose();
      await window.testMount('maa-framework', window.maaTransport, 'automation.script.editor', 'zh-CN', true);
    });
    await page.getByRole('button', { name: '高级设置', exact: true }).click();
    await page.getByRole('button', { name: '读取项目', exact: true }).click();
    if (await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).inputValue() !== 'script-project-user')
      throw Error('Reopened script choice lost its ordinary configuration');
  });
}
