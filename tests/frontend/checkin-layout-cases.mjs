import path from 'node:path';
import { leaveCheckinSettings } from './checkin-editor-cases.mjs';

export async function checkinLayoutCases({ page, test, hostRoot, reportRoot }) {
  await test('checkin form spacing follows the Host at both viewport widths', async () => {
    const viewport = page.viewportSize();
    try {
      await page.evaluate(async () => {
        const task = { id: 'spacing', name: 'Fixture', remark: '', enabled: true, games: {}, schedules: [],
          notification: { enabled: false, notificationTaskIds: [] }, isRunning: false };
        const platforms = [
          { id: 'cn', name: '米游社', games: [{ id: 'cn-game', name: '原神' }],
            browserLogin: { ready: true, status: 'ready' } },
          { id: 'tajiduo', name: '塔吉多', games: [{ id: 'tajiduo-game', name: 'Fixture' }],
            browserLogin: { ready: true, status: 'ready' } }
        ];
        const state = { revision: 1, timeZoneId: 'UTC', platforms, notificationTasks: [], tasks: [task] };
        await window.testMount('game-checkin', { readState: async () => state,
          openEditor: async () => ({ editorSessionId: 'spacing',
            fields: { cn: { configured: true, source: 'browser', fieldGeneration: 1 } }, task }),
          prepareTajiduo: async () => ({ operationId: 'spacing-login' }), cancelTajiduo: async () => {},
          closeEditor: async () => {} },
        'route', 'en-US');
      });
      await page.getByRole('button', { name: 'Edit check-in', exact: true }).click();
      const editor = page.locator('.checkin-editor');
      const entry = editor.locator('.checkin-game-entry');
      const error = editor.locator('.checkin-game-error');
      await entry.waitFor();
      for (const [width, locale] of [[1280, 'en-US'], [360, 'zh-CN']]) {
        await page.setViewportSize({ width, height: 800 });
        await page.evaluate(language => window.fixture.setLocale(language), locale);
        const spacing = await editor.evaluate(element => {
          const [name, note, enabled] = element.querySelector('.checkin-main-fields').children;
          const entry = element.querySelector('.checkin-game-entry');
          const gap = (first, last) => Math.round(last.getBoundingClientRect().top - first.getBoundingClientRect().bottom);
          return [gap(name.firstElementChild, name.querySelector('nexus-text-input')),
            gap(note.firstElementChild, note.querySelector('nexus-text-area')),
            gap(name, note), gap(note, enabled), gap(enabled, entry)];
        });
        if (String(spacing) !== '6,6,18,18,18') throw Error(`Unexpected check-in form spacing at ${width}px (${locale}): ${spacing}`);
      }

      await editor.getByText('保存', { exact: true }).click();
      await error.waitFor();
      const feedbackSpacing = await error.evaluate(message => {
        const entry = message.previousElementSibling;
        const group = message.parentElement;
        const gap = (first, last) => Math.round(last.getBoundingClientRect().top - first.getBoundingClientRect().bottom);
        return [gap(entry, message), gap(group, group.nextElementSibling)];
      });
      if (String(feedbackSpacing) !== '8,18') throw Error('The error must stay in the game entry group: ' + feedbackSpacing);

      await entry.click();
      const gameGrid = editor.locator('.checkin-game-grid');
      await gameGrid.waitFor();
      const gameSpacing = await gameGrid.evaluate(grid => {
        const [first, second] = grid.children;
        const credential = grid.nextElementSibling;
        const label = credential.querySelector('.checkin-label');
        const gap = (before, after) => Math.round(after.getBoundingClientRect().top - before.getBoundingClientRect().bottom);
        return [gap(first.firstElementChild, first.querySelector('nexus-select')), gap(first, second),
          gap(grid, credential), gap(label.firstElementChild, label.querySelector('.checkin-credential-controls'))];
      });
      if (String(gameSpacing) !== '6,18,18,6') throw Error('Unexpected game and credential form spacing: ' + gameSpacing);

      await page.evaluate(() => window.fixture.setLocale('en-US'));
      const credential = editor.locator('.checkin-credential-controls').first();
      const credentialLayout = await credential.evaluate(controls => {
        const bounds = controls.getBoundingClientRect();
        const input = controls.querySelector('nexus-text-input').getBoundingClientRect();
        const eye = controls.querySelector('.checkin-secret-eye').getBoundingClientRect();
        return { fits: [...controls.children].every(child => child.getBoundingClientRect().right <= bounds.right + 1),
          inputWidth: input.width, eyeWidth: eye.width, joined: Math.abs(input.right - eye.left) <= 1 };
      });
      if (!credentialLayout.fits || !credentialLayout.joined || credentialLayout.inputWidth < credentialLayout.eyeWidth)
        throw Error('Credential controls do not fit their group: ' + JSON.stringify(credentialLayout));

      await editor.getByText('Tajiduo login', { exact: true }).click();
      const login = page.locator('.checkin-login');
      await login.waitFor();
      const loginSpacing = await login.evaluate(form => {
        const [mode, phone] = form.querySelectorAll(':scope > .plugin-field');
        const codeGroup = form.querySelector('.checkin-login-code');
        const [code, send] = codeGroup.children;
        const gap = (before, after) => Math.round(after.getBoundingClientRect().top - before.getBoundingClientRect().bottom);
        return [gap(mode.firstElementChild, mode.querySelector('nexus-select')), gap(phone.firstElementChild, phone.querySelector('nexus-text-input')),
          gap(code.firstElementChild, code.querySelector('nexus-text-input')), gap(mode, phone), gap(phone, codeGroup), gap(code, send)];
      });
      if (String(loginSpacing) !== '6,6,6,18,18,8') throw Error('Unexpected login form spacing: ' + loginSpacing);
    } finally {
      await page.setViewportSize(viewport);
    }
  });

  await test('checkin edit breadcrumb fits at narrow and wide modal sizes', async () => {
    const viewport = page.viewportSize();
    const styles = [];
    try {
      for (const file of ['styles/theme.css', 'styles/workspace.css'])
        styles.push(await page.addStyleTag({ path: path.join(hostRoot, 'apps/web/src', file) }));
      await page.evaluate(async () => {
        const task = { id: 'fixture', name: 'Fixture', remark: '', enabled: true, games: { cn: ['game'] },
          schedules: [{ id: 'fixture-time', time: '09:00', days: [1], enabled: true }],
          notification: { enabled: false, notificationTaskIds: [] }, isRunning: false };
        const platforms = [{ id: 'cn', name: '米游社', games: [{ id: 'game', name: '原神' }] }];
        const state = { revision: 1, timeZoneId: 'UTC', platforms, notificationTasks: [], tasks: [task] };
        await window.testMount('game-checkin', { readState: async () => state,
          openEditor: async () => ({ editorSessionId: 'existing-task', fields: {}, task }), closeEditor: async () => {} },
        'route', 'en-US');
      });
      await page.setViewportSize({ width: 360, height: 460 });
      await page.getByRole('button', { name: 'Edit check-in', exact: true }).click();
      const editor = page.locator('.checkin-editor');
      const entry = editor.getByRole('button', { name: 'Automatic game check-in', exact: true });
      await entry.focus();
      const parentScroll = await editor.evaluate(element => {
        element.scrollTop = 48;
        return element.scrollTop;
      });
      if (parentScroll !== 48) throw Error('The test viewport did not produce a scrollable parent editor');
      await page.keyboard.press('Enter');
      const dialog = page.getByRole('dialog', { name: 'Automatic game check-in', exact: true });
      await dialog.waitFor();
      const ancestor = editor.getByRole('link', { name: 'Edit check-in task', exact: true });
      const current = editor.getByRole('heading', { name: 'Automatic game check-in', exact: true });
      if (!await current.evaluate(element => document.activeElement === element)) throw Error('The current page title did not receive keyboard focus');
      await page.keyboard.press('Tab');
      if (!await ancestor.evaluate(element => document.activeElement === element)) throw Error('The ancestor link was skipped in keyboard navigation');
      await page.emulateMedia({ forcedColors: 'active' });
      const ring = await ancestor.evaluate(element => getComputedStyle(element).outlineWidth);
      if (ring !== '2px') throw Error('Forced colors hid the ancestor focus ring');
      await page.emulateMedia({ forcedColors: 'none' });
      for (const width of [360, 768, 1280]) {
        await page.setViewportSize({ width, height: 460 });
        const [title, close, modal] = await Promise.all([current.boundingBox(),
          dialog.getByRole('button', { name: 'Close', exact: true }).boundingBox(), dialog.boundingBox()]);
        if (!title || !close || !modal || title.x < modal.x - 1 || title.x + title.width > close.x + 1
          || modal.x + modal.width > width + 1) throw Error(`The edit breadcrumb overflows at ${width}px`);
        await page.screenshot({ path: path.join(reportRoot, `checkin-details-${width}.png`), fullPage: true, animations: 'disabled' });
      }
      await page.setViewportSize({ width: 360, height: 460 });
      await page.evaluate(() => window.fixture.setLocale('zh-CN'));
      await leaveCheckinSettings(page);
      const restoredEntry = editor.getByRole('button', { name: '游戏自动签到', exact: true });
      await restoredEntry.waitFor();
      if (!await restoredEntry.evaluate(element => document.activeElement === element)
        || await editor.evaluate(element => element.scrollTop) !== parentScroll) throw Error('Return did not restore the parent entry and scroll position');
    } finally {
      await Promise.all(styles.map(style => style.evaluate(element => element.remove())));
      await page.emulateMedia({ forcedColors: 'none' });
      await page.setViewportSize(viewport);
    }
  });

  await test('checkin empty card shares Host background, dimensions and typography', async () => {
    await page.evaluate(async () => {
      const state = { revision: 1, timeZoneId: 'UTC', platforms: [], notificationTasks: [], tasks: [] };
      await window.testMount('game-checkin', { readState: async () => state }, 'route');
    });
    await page.getByText('还没有签到任务', { exact: true }).waitFor();
    // The console treats controls inside the plugin panel as embedded surfaces.
    const style = await page.addStyleTag({ content: 'nexus-card > .plugin-body { --content-embedded-fill: transparent; }' });
    try {
      for (const [width, fill] of [[360, 'rgb(251, 252, 254)'], [768, 'rgb(25, 34, 51)'], [1280, 'rgba(25, 34, 51, 0.8)']]) {
        await page.setViewportSize({ width, height: 900 });
        const dimensions = await page.locator('.checkin-empty').evaluate((empty, fill) => {
          document.body.style.setProperty('--content-card', fill);
          const reference = document.createElement('nexus-empty-state');
          reference.title = empty.title; reference.description = empty.description;
          reference.style.width = empty.getBoundingClientRect().width + 'px';
          document.body.append(reference);
          const measure = element => {
            const title = getComputedStyle(element.shadowRoot.querySelector('h3'));
            const description = getComputedStyle(element.shadowRoot.querySelector('p'));
            return { background: getComputedStyle(element).backgroundColor,
              height: element.getBoundingClientRect().height, titleSize: title.fontSize, titleWeight: title.fontWeight,
              descriptionSize: description.fontSize, descriptionWeight: description.fontWeight };
          };
          const result = { actual: measure(empty), reference: measure(reference) };
          reference.remove();
          return result;
        }, fill);
        if (JSON.stringify(dimensions.actual) !== JSON.stringify(dimensions.reference) || dimensions.actual.background !== fill ||
          dimensions.actual.height !== 147 ||
          dimensions.actual.titleSize !== '15px' || dimensions.actual.titleWeight !== '700' ||
          dimensions.actual.descriptionSize !== '13px' || dimensions.actual.descriptionWeight !== '400')
          throw Error('Check-in empty card differs from Host empty states: ' + JSON.stringify({ width, ...dimensions }));
      }
    } finally {
      await style.evaluate(element => element.remove());
      await page.evaluate(() => document.body.style.removeProperty('--content-card'));
    }
  });
  await test('checkin unchanged page waits for events and resumes current state after hiding', async () => {
    await page.evaluate(async () => {
      window.stateReads = 0; window.stateSubscriptions = 0;
      window.eventState = { revision: 1, timeZoneId: 'UTC', platforms: [], notificationTasks: [], tasks: [] };
      await window.testMount('game-checkin', {
        readState: async () => { window.stateReads++; return window.eventState; },
        subscribe: listener => {
          window.stateSubscriptions++; window.stateListener = listener;
          return () => { window.stateSubscriptions--; window.stateListener = undefined; };
        }
      }, 'route');
    });
    await page.getByText('还没有签到任务', { exact: true }).waitFor();
    const reads = await page.evaluate(() => window.stateReads);
    await page.waitForTimeout(5500);
    if (await page.evaluate(() => window.stateReads) !== reads) throw Error('Unchanged page issued a periodic state read');
    await page.evaluate(() => {
      window.eventState = { ...window.eventState, revision: 2, tasks: [{ id: 'event-task', name: 'Event task', remark: '', enabled: false,
        games: {}, schedules: [], notification: { enabled: false, notificationTaskIds: [] }, isRunning: false }] };
      window.stateListener();
    });
    await page.getByText('Event task', { exact: true }).waitFor();
    await page.evaluate(() => window.fixture.hide());
    if (await page.evaluate(() => window.stateSubscriptions) !== 0) throw Error('Hidden page retained a subscription');
    await page.evaluate(() => {
      window.eventState = { ...window.eventState, revision: 3, tasks: [{ ...window.eventState.tasks[0], name: 'Visible return' }] };
      window.fixture.show();
    });
    await page.getByText('Visible return', { exact: true }).waitFor();
    await page.evaluate(() => window.fixture.dispose());
    if (await page.evaluate(() => window.stateSubscriptions) !== 0) throw Error('Disposed page retained a subscription');
  });
  await test('checkin responsive task cards and grid reorder', async () => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.evaluate(async () => {
      const platforms = [{ id: 'cn', name: '米游社', games: [
        { id: 'one', name: '原神' }, { id: 'two', name: '绝区零' },
        { id: 'three', name: '星穹铁道' }, { id: 'four', name: '崩坏3' }
      ] }];
      const recentRun = { status: 'unknown', startedAt: '2026-01-01T00:00:00Z', results: [
        { platform: 'cn', gameCode: 'one', success: true, message: '今日已签到' },
        { platform: 'cn', gameCode: 'two', success: false, effectState: 'unknown', message: '结果待确认' },
        { platform: 'cn', gameCode: 'three', success: false, message: '官方请求失败' },
        { platform: 'cn', gameCode: 'four', success: true, message: '签到状态已确认' }
      ] };
      let state = { revision: 1, configurationRevision: 7, timeZoneId: 'UTC', platforms, notificationTasks: [],
        tasks: ['first', 'second', 'third', 'fourth'].map((id, index) => ({
          id, name: id, remark: 'A note', enabled: true, games: { cn: ['one', 'two', 'three'] }, schedules: [],
          notification: { enabled: false, notificationTaskIds: [] }, isRunning: index === 1,
          recentRun: index < 2 ? recentRun : null
        })) };
      window.checkinReorders = [];
      await window.testMount('game-checkin', {
        readState: async () => state,
        reorderTasks: async (ids, signal, revision) => {
          window.checkinReorders.push({ ids, revision });
          state = { ...state, revision: state.revision + 1, configurationRevision: revision + 1,
            tasks: ids.map(id => state.tasks.find(task => task.id === id)) };
          return state;
        }
      }, 'route');
    });
    const task = id => page.locator(`.checkin-task[data-item-id="${id}"]`);
    const first = task('first');
    await first.waitFor();
    const marks = await first.locator('.checkin-game-mark').allTextContents();
    const ratio = await first.locator('.checkin-outcome-bar > span').evaluateAll(parts =>
      parts.map(part => [part.dataset.tone, part.style.flexGrow]));
    if (String(marks) !== '✓,!,✕,✓' || JSON.stringify(ratio) !== '[["success","2"],["warning","1"],["danger","1"]]' ||
        !await first.locator('.checkin-latest time').count())
      throw Error('Latest results must show the per-game outcomes, their ratio, timestamp and tooltip');
    const tile = first.getByRole('img', { name: '原神', exact: true });
    await tile.focus();
    await tile.locator('nexus-tooltip').getByText('米游社 · 原神 · 今日已签到', { exact: true }).waitFor();
    await page.keyboard.press('Escape');
    if (await task('second').locator('.checkin-status-ring').getAttribute('data-status') !== 'running' ||
        await task('third').locator('.checkin-status-ring').getAttribute('data-status') !== 'idle' ||
        await task('second').locator('.checkin-game-mark').first().textContent() !== '•' ||
        await task('third').locator('.checkin-game-tile').count() !== 3 ||
        !await task('second').getByRole('button', { name: '立即签到' }).isDisabled())
      throw Error('Running and idle cards must show the current state and configured games');
    const summary = first.locator('.checkin-records > summary');
    await summary.press('Enter');
    await first.locator('.checkin-records').getByText('米游社 · 原神 · 今日已签到', { exact: true }).waitFor();
    await summary.press('Enter');

    const handle = first.locator('nexus-drag-handle');
    const from = await handle.boundingBox();
    const across = await task('second').boundingBox();
    const below = await task('fourth').boundingBox();
    await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
    await page.mouse.down();
    await page.mouse.move(across.x + across.width / 2, across.y + across.height / 2, { steps: 8 });
    await task('second').and(page.locator('[data-drop-target]')).waitFor();
    await page.mouse.move(below.x + below.width / 2, below.y + below.height / 2, { steps: 8 });
    await task('fourth').and(page.locator('[data-drop-target]')).waitFor();
    await page.mouse.up();
    await page.waitForFunction(() => document.querySelector('.checkin-task:last-child')?.dataset.itemId === 'first');
    await handle.locator('button').press('ArrowUp');
    await page.waitForFunction(() => document.querySelector('.checkin-task:nth-child(3)')?.dataset.itemId === 'first');
    const reorders = await page.evaluate(() => window.checkinReorders);
    if (JSON.stringify(reorders) !== '[{"ids":["second","third","fourth","first"],"revision":7},{"ids":["second","third","first","fourth"],"revision":8}]' ||
        !await handle.evaluate(element => element.matches(':focus-within')))
      throw Error('Pointer and keyboard reorder must commit the current configuration revision and restore focus');

    if (await page.locator('.checkin-eyebrow').count()) throw Error('Page eyebrow remains');
    for (const width of [1280, 961, 960, 320]) {
      await page.setViewportSize({ width, height: 900 });
      const layout = await page.locator('.checkin-task').first().evaluate((row, width) => {
        const [head, latest, footer] = row.querySelector('.checkin-card-body').children;
        const actions = [...footer.querySelectorAll('nexus-icon-button')];
        const boxes = actions.map(element => element.getBoundingClientRect());
        const [first, second, third] = [...row.parentElement.children].map(card => card.getBoundingClientRect());
        return {
          responsive: width > 960 ? first.top === second.top && first.right < second.left && third.top > first.bottom
            : first.bottom < second.top && first.left === second.left && first.width === second.width,
          fitsCard: row.scrollWidth <= row.clientWidth,
          tiers: head.getBoundingClientRect().bottom < latest.getBoundingClientRect().top &&
            latest.getBoundingClientRect().bottom < footer.getBoundingClientRect().top,
          squareActions: boxes.length === 3 && boxes.every(box => box.width === box.height && box.top === boxes[0].top),
          rightAligned: Math.abs(boxes.at(-1).right - footer.getBoundingClientRect().right) < 1,
          labeledIcons: actions.every(element => {
            const button = element.shadowRoot.querySelector('button');
            return Boolean(button.getAttribute('aria-label') && !button.textContent.trim() && button.querySelector('svg path'));
          })
        };
      }, width);
      if (Object.values(layout).some(value => !value)) throw Error(JSON.stringify({ width, layout }));
    }
    await page.evaluate(() => window.fixture.dispose());
  });
  await test('checkin records and nested diagnostics share the disclosure chevron', async () => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.evaluate(async () => {
      const run = { id: 'run', status: 'failed', startedAt: '2026-01-01T00:00:00Z', results: [],
        diagnostics: [{ description: 'Fixture' }] };
      const task = { id: 'task', name: 'Task', remark: '', enabled: false, games: {}, schedules: [],
        notification: { enabled: false, notificationTaskIds: [] }, isRunning: false, recentRun: run };
      const state = { revision: 1, timeZoneId: 'UTC', platforms: [], notificationTasks: [], tasks: [task] };
      await window.testMount('game-checkin', { readState: async () => state }, 'route');
    });
    for (const summary of [page.locator('.checkin-records > summary'), page.locator('[data-run-id="run"] > summary')]) {
      const arrow = summary.locator('nexus-icon');
      const state = () => arrow.evaluate(icon => [icon.name, getComputedStyle(icon).rotate]);
      if (String(await state()) !== 'chevronRight,none') throw Error('Collapsed record must point right');
      await summary.click();
      if (String(await state()) !== 'chevronRight,90deg') throw Error('Expanded record must point down');
    }
  });
}
