import { choose, confirm } from './controls.mjs';

export async function mountEditor(page, draft = false) {
  await page.evaluate(async draft => {
    const profile = { profileId: 'guarded-profile', revision: draft ? '0' : '1', packageRoot: 'D:/fixture', interfacePath: 'interface.json',
      nativeDirectory: '', language: 'zh_cn', controller: 'win', resource: 'main',
      taskOccurrences: [{ occurrenceId: 'daily-one', taskName: 'Daily', order: 0, enabled: true, repeatCount: 1,
        options: {}, pipelineOverride: {} }],
      options: { credentials: { user: 'original-user' } }, resourceOptions: {}, controllerOptions: {},
      sourceSnapshot: { compilation: { compilationFingerprint: 'a'.repeat(64) } } };
    const schema = { projectName: 'Guarded Maa', projectVersion: '1', controllers: [{ name: 'win', label: 'Win32', type: 'Win32' }],
      resources: [{ name: 'main', label: 'Main' }, { name: 'other', label: 'Other' }],
      tasks: [{ name: 'Daily', label: 'Daily', repeatable: true }], presets: [], globalOptions: ['credentials'],
      options: { credentials: { label: 'Credentials', type: 'input', inputs: [{ name: 'user', label: 'User' }, { name: 'secret', label: 'Secret', password: true }] } } };
    window.maaPreviews = []; window.maaSecrets = []; window.maaWrites = []; window.maaDraft = undefined;
    window.maaDiscoveries = 0; window.maaUnknown = false;
    window.maaHashOriginal ??= crypto.subtle.digest.bind(crypto.subtle);
    crypto.subtle.digest = window.maaHashOriginal;
    await window.testMount('maa-framework', {
      readEditor: async () => ({ providerId: 'maa-framework', mode: 'binding', isDraft: draft, profile }),
      discover: async () => { window.maaDiscoveries++; return { interfaceCandidates: ['interface.json'], candidates: [], schema }; },
      inspect: async () => ({ schema }),
      preview: (value, signal) => new Promise(resolve => window.maaPreviews.push({ value, signal, resolve })),
      publishDraft: (_context, value) => { window.maaDraft = value; },
      saveBinding: async (_context, value, _source, _signal, inputs) => {
        window.maaWrites.push(structuredClone(value));
        window.maaSecrets.push(structuredClone(inputs ?? []));
        if (window.maaUnknown) throw Object.assign(Error('synthetic unknown outcome'), { uncertain: true });
      },
    }, 'automation.binding.editor');
  }, draft);
  if (!draft) await page.getByRole('button', { name: '读取项目', exact: true }).click();
  await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).waitFor();
  if (await page.evaluate(() => window.maaDiscoveries) !== (draft ? 1 : 0)) throw Error('Maa binding discovery used the wrong editor lifecycle');
}

export async function maaEditorCases({ page, test }) {
  await test('Maa tray reclaim restores ordinary project fields and clears protected inputs', async () => {
    await mountEditor(page);
    await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).fill('tray-user');
    await page.getByRole('textbox', { name: '导入源相对路径（只读）', exact: true }).fill('source/user.json');
    await page.locator('nexus-text-input[data-sensitive] input').fill('synthetic-tray-secret');
    const encoded = await page.evaluate(() => window.fixture.reclaim());
    if (encoded.includes('synthetic-tray-secret') || encoded.includes('protectedInputs')) throw Error('Maa stored private inputs');
    const ordinary = page.getByRole('textbox', { name: 'Credentials / user', exact: true });
    await ordinary.waitFor();
    if (await ordinary.inputValue() !== 'tray-user' ||
        await page.getByRole('textbox', { name: '导入源相对路径（只读）', exact: true }).inputValue() !== 'source/user.json' ||
        await page.locator('nexus-text-input[data-sensitive] input').inputValue() !== '' ||
        !await page.evaluate(() => window.maaWrites.length === 0))
      throw Error('Maa tray restore lost ordinary form input or retained a protected value');
  });

  await test('Maa new binding discovers sources and retains configuration for its outer account save', async () => {
    await mountEditor(page, true);
    await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).fill('draft-user');
    await page.getByRole('button', { name: '只读执行预览', exact: true }).click();
    await page.waitForFunction(() => window.maaPreviews.length === 1);
    await page.evaluate(() => window.maaPreviews[0].resolve({ ready: true }));
    await page.locator('.maa-output').filter({ hasText: '"ready": true' }).waitFor();
    await page.getByRole('button', { name: '保留到草稿', exact: true }).click(); await confirm(page);
    await page.getByText('已保留到草稿，保存账号后生效。', { exact: true }).waitFor();
    if (!await page.evaluate(() => window.maaWrites.length === 1 && window.maaWrites[0].options.credentials.user === 'draft-user'))
      throw Error('New Maa binding retained the wrong candidate');
  });

  await test('Maa invalid JSON and counts block preview through redraw until corrected', async () => {
    await mountEditor(page);
    const area = page.locator('nexus-text-area[aria-label="资源层选项覆盖（JSON）"]').locator('textarea');
    await area.fill('[]');
    await page.getByRole('button', { name: '只读执行预览', exact: true }).click();
    await page.getByText('请先修正无效输入：资源层选项覆盖（JSON）', { exact: true }).waitFor();
    if (await page.evaluate(() => window.maaPreviews.length)) throw Error('Invalid JSON reached the preview port');
    await choose(page.locator('nexus-select[aria-label="Resource"]'), 'other');
    if (await area.inputValue() !== '[]') throw Error('Redraw discarded an invalid ordinary draft');
    await area.fill('{}');
    const count = page.getByRole('textbox', { name: 'Daily · 重复次数', exact: true });
    for (const value of ['', '1.5', '101']) {
      await count.fill(value); await page.getByRole('button', { name: '只读执行预览', exact: true }).click();
      if (await page.evaluate(() => window.maaPreviews.length)) throw Error('Invalid count reached the preview port');
    }
    await count.fill('12'); await page.getByRole('button', { name: '只读执行预览', exact: true }).click();
    await page.waitForFunction(() => window.maaPreviews.length === 1);
    if (!await page.evaluate(() => window.maaPreviews[0].value.taskOccurrences[0].repeatCount === 12
      && !Array.isArray(window.maaPreviews[0].value.resourceOptions))) throw Error('Corrected fields were not captured');
  });

  await test('Maa execution preview owns an immutable profile and rejects a late changed result', async () => {
    await mountEditor(page);
    await page.getByRole('button', { name: '只读执行预览', exact: true }).click();
    await page.waitForFunction(() => window.maaPreviews.length === 1);
    await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).fill('changed-user');
    if (!await page.evaluate(() => window.maaPreviews[0].value.options.credentials.user === 'original-user'
      && window.maaDraft.options.credentials.user === 'changed-user')) throw Error('In-flight preview input mutated with the draft');
    await page.evaluate(() => window.maaPreviews[0].resolve({ marker: 'obsolete-preview' }));
    await page.getByText('草稿已变化，请重新执行此操作', { exact: true }).waitFor();
    if (await page.locator('.maa-output').textContent()) throw Error('Obsolete execution preview reached the output');
  });

  await test('Maa hidden editor retains input and refuses late local protected staging without writes', async () => {
    await mountEditor(page);
    const secret = page.locator('nexus-text-input[aria-label="Credentials / secret"]').locator('input');
    const value = await page.evaluate(() => crypto.randomUUID());
    await secret.fill(value);
    await page.evaluate(() => {
      window.maaHashes = [];
      crypto.subtle.digest = (...args) => new Promise(resolve => window.maaHashes.push(() => window.maaHashOriginal(...args).then(resolve)));
    });
    await page.getByRole('button', { name: '使用新密钥草稿', exact: true }).click();
    await page.waitForFunction(() => window.maaHashes.length === 1);
    await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).fill('ordinary-user');
    await page.evaluate(async () => { window.fixture.hide(); await window.maaHashes[0](); });
    if (await secret.inputValue()) throw Error('Hidden Maa editor kept its secret input');
    await page.evaluate(() => window.fixture.show());
    if (await secret.inputValue() !== value || await secret.getAttribute('type') !== 'password') throw Error('Maa resume discarded or revealed its protected input');
    if (await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).inputValue() !== 'ordinary-user'
      || await page.evaluate(() => window.maaDraft.options.credentials.secret)) throw Error('Visibility changed ordinary fields or accepted a late secret');
    await secret.fill('synthetic-current-secret'); await page.getByRole('button', { name: '使用新密钥草稿', exact: true }).click();
    await page.waitForFunction(() => window.maaHashes.length === 2);
    await choose(page.locator('nexus-select[aria-label="Resource"]'), 'other');
    await page.evaluate(async () => { await window.maaHashes[1](); crypto.subtle.digest = window.maaHashOriginal; });
    if (await page.evaluate(() => window.maaDraft.options.credentials.secret)) throw Error('Replaced render published a late secret');
    if (await page.evaluate(() => window.maaSecrets.length || window.maaWrites.length)) throw Error('Local staging wrote without explicit save');
  });

  await test('Maa secret set is absent from ordinary preview and written only with confirmed save', async () => {
    await mountEditor(page);
    await page.locator('nexus-text-input[aria-label="Credentials / secret"]').locator('input').fill('fixture-private-save-value');
    await page.getByRole('button', { name: '使用新密钥草稿', exact: true }).click();
    await page.waitForFunction(() => typeof window.maaDraft?.options.credentials.secret?.$maaSecret === 'string');
    if (await page.evaluate(() => JSON.stringify(window.maaDraft).includes('fixture-private-save-value') || window.maaWrites.length))
      throw Error('Secret staging leaked or persisted plaintext');
    await page.getByRole('button', { name: '只读执行预览', exact: true }).click();
    await page.waitForFunction(() => window.maaPreviews.length === 1);
    await page.evaluate(() => window.maaPreviews[0].resolve({ ready: true }));
    await page.locator('.maa-output').filter({ hasText: '"ready": true' }).waitFor();
    await page.getByRole('button', { name: '保存用户配置', exact: true }).click();
    await confirm(page, false);
    if (await page.evaluate(() => window.maaWrites.length || window.maaSecrets.length)) throw Error('Cancelled confirmation wrote secrets');
    await page.getByRole('button', { name: '保存用户配置', exact: true }).click(); await confirm(page);
    await page.waitForFunction(() => window.maaWrites.length === 1);
    if (!await page.evaluate(() => window.maaSecrets.length === 1 && window.maaSecrets[0][0].intent === 'set'
      && window.maaSecrets[0][0].value === 'fixture-private-save-value'
      && !JSON.stringify(window.maaWrites[0]).includes('fixture-private-save-value')))
      throw Error('Confirmed save did not carry one separate transient set intent');
    if (await page.locator('nexus-text-input[aria-label="Credentials / secret"]').locator('input').inputValue())
      throw Error('Save kept the plaintext draft');
  });

  await test('Maa unknown save preserves the draft and blocks repeated writes', async () => {
    await mountEditor(page);
    await page.getByRole('textbox', { name: 'Credentials / user', exact: true }).fill('saved-user');
    await page.getByRole('button', { name: '只读执行预览', exact: true }).click();
    await page.waitForFunction(() => window.maaPreviews.length === 1);
    await page.evaluate(() => { window.maaUnknown = true; window.maaPreviews[0].resolve({ ready: true }); });
    await page.locator('.maa-output').filter({ hasText: '"ready": true' }).waitFor();
    const save = page.getByRole('button', { name: '保存用户配置', exact: true });
    await save.click(); await confirm(page);
    await page.getByText('保存结果待确认，草稿已保留。', { exact: true }).waitFor();
    if (!await save.isDisabled() || await page.locator('nexus-text-input[aria-label="Credentials / user"] input').inputValue() !== 'saved-user'
      || !await page.evaluate(() => window.maaWrites.length === 1 && window.maaWrites[0].options.credentials.user === 'saved-user'))
      throw Error('Unknown save lost its draft or did not retain exactly one frozen write');
  });
}
