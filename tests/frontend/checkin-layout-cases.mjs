import path from 'node:path';
import { leaveCheckinSettings } from './checkin-editor-cases.mjs';

export async function checkinLayoutCases({ page, test, hostRoot, reportRoot }) {

  await test('checkin editor switches pages in the same modal at narrow and wide sizes', async () => {
    const viewport = page.viewportSize();
    const styles = [];
    try {
      for (const file of ['styles/theme.css', 'styles/painted-controls.css', 'styles/workspace.css'])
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
      const shell = await editor.elementHandle();
      const entry = editor.getByRole('button', { name: 'Automatic game check-in', exact: true });
      await entry.focus();
      const parentScroll = await editor.evaluate(element => {
        element.scrollTop = 48;
        return element.scrollTop;
      });
      if (parentScroll !== 48) throw Error('The test viewport did not produce a scrollable parent editor');
      await page.keyboard.press('Enter');
      const title = 'Edit check-in task · Automatic game check-in';
      const dialog = page.getByRole('dialog', { name: title, exact: true });
      await dialog.waitFor();
      const back = editor.getByRole('button', { name: 'Back', exact: true });
      const current = editor.getByRole('heading', { name: title, exact: true });
      const activePage = editor.locator('.checkin-editor-page:visible');
      if (await activePage.evaluate(element => getComputedStyle(element).animationName) !== 'none')
        throw Error('Game settings should appear without a page animation');
      if (!await back.evaluate(element => document.activeElement === element))
        throw Error('Opening the game settings did not focus the header return button');
      await back.evaluate(button => {
        const reference = document.createElement('button');
        button.after(reference);
        const actual = getComputedStyle(button);
        const expected = getComputedStyle(reference);
        for (const property of ['min-height', 'padding', 'border', 'border-radius', 'color',
          'background-color', 'box-shadow', 'font', 'transition']) {
          if (actual.getPropertyValue(property) !== expected.getPropertyValue(property))
            throw Error(`Check-in return button differs from the Host button style for ${property}`);
        }
        reference.remove();
        if (actual.gap !== '12px') throw Error('Check-in return button must use the Host step heading gap');
      });
      await page.keyboard.press('Tab');
      if (!await dialog.getByRole('button', { name: 'Close', exact: true }).evaluate(
        button => button.getRootNode().activeElement === button
      )) throw Error('Tab from the return button must reach the close button');
      await page.keyboard.press('Shift+Tab');
      await page.emulateMedia({ forcedColors: 'active' });
      const ring = await back.evaluate(element => getComputedStyle(element).outlineWidth);
      if (ring !== '2px') throw Error('Forced colors hid the return focus ring');
      await page.emulateMedia({ forcedColors: 'none' });
      for (const width of [360, 768, 1280]) {
        await page.setViewportSize({ width, height: 800 });
        const [heading, close, modal] = await Promise.all([current.boundingBox(),
          dialog.getByRole('button', { name: 'Close', exact: true }).boundingBox(), dialog.boundingBox()]);
        const extent = await page.evaluate(() => document.documentElement.scrollWidth);
        if (!heading || !close || !modal || heading.x < modal.x - 1 || heading.x + heading.width > close.x + 1
          || modal.x + modal.width > width + 1 || extent > width)
          throw Error(`The editor heading or page overflows at ${width}px`);
        if (width === 1280) {
          await page.evaluate(() => window.fixture.setLocale('zh-CN'));
          await page.getByRole('dialog', { name: '编辑签到任务 · 游戏自动签到', exact: true }).waitFor();
        }
        await page.screenshot({ path: path.join(reportRoot, `checkin-details-${width}.png`), animations: 'disabled' });
      }
      await page.setViewportSize({ width: 360, height: 460 });
      await page.getByRole('dialog', { name: '编辑签到任务 · 游戏自动签到', exact: true }).waitFor();
      await editor.getByRole('button', { name: '返回', exact: true }).press('Enter');
      const restoredEntry = editor.getByRole('button', { name: '游戏自动签到', exact: true });
      await restoredEntry.waitFor();
      if (await activePage.evaluate(element => getComputedStyle(element).animationName) !== 'none')
        throw Error('The main editor should reappear without a page animation');
      if (!await restoredEntry.evaluate(element => document.activeElement === element)
        || await editor.evaluate(element => element.scrollTop) !== parentScroll) throw Error('Return did not restore the parent entry and scroll position');
      if (!await editor.evaluate((element, original) => element === original && element.open, shell))
        throw Error('Page navigation replaced or closed the editor modal');
      await page.emulateMedia({ reducedMotion: 'reduce' });
      await restoredEntry.press('Enter');
      if (await activePage.evaluate(element => getComputedStyle(element).animationName) !== 'none')
        throw Error('Game settings should also be immediate in reduced motion mode');
      await leaveCheckinSettings(page);
    } finally {
      await Promise.all(styles.map(style => style.evaluate(element => element.remove())));
      await page.emulateMedia({ forcedColors: 'none', reducedMotion: 'no-preference' });
      await page.setViewportSize(viewport);
    }
  });

  await test('checkin responsive task cards and grid reorder', async () => {
    await page.setViewportSize({ width: 1280, height: 800 });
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
          id, name: id, remark: index === 0 ? 'A long check-in note '.repeat(20) : 'A note', enabled: true, games: { cn: ['one', 'two', 'three'] }, schedules: [],
          nextRunAt: index === 0 ? '2030-01-01T00:00:00Z' : null,
          notification: { enabled: false, notificationTaskIds: [] }, isRunning: index === 1,
          recentRun: index < 2 ? recentRun : index === 3 ? { ...recentRun, results: recentRun.results.slice(0, 2) } : null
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
        await task('third').locator('.checkin-game-chip').count() !== 3 ||
        !await task('second').getByRole('button', { name: '立即签到' }).isDisabled())
      throw Error('Running and idle cards must show the current state and configured games');
    await task('third').getByText('原神 · 待签到', { exact: true }).waitFor();
    await task('third').getByText('点击右下角立即运行测试签到', { exact: true }).waitFor();
    await task('fourth').getByText('原神', { exact: true }).waitFor();
    if (await task('fourth').locator('.checkin-game-chip').count() !== 2 || await task('fourth').locator('.checkin-game-tile').count())
      throw Error('A two-game run must render named outcome chips');
    const remark = first.locator('.checkin-footer-left .checkin-remark');
    const noteViewport = remark.locator('.checkin-remark-viewport.scrolling');
    await noteViewport.waitFor();
    if (await first.locator('.checkin-task-head .checkin-remark').count() ||
        !await remark.getAttribute('title') || await task('third').locator('.checkin-remark-viewport.scrolling').count())
      throw Error('Remarks must stay in the footer and only overflowed remarks may scroll');
    await noteViewport.focus();
    const track = noteViewport.locator('.checkin-remark-track');
    if (await track.evaluate(element => getComputedStyle(element).animationPlayState) !== 'paused')
      throw Error('Keyboard focus must pause the remark');
    await page.emulateMedia({ reducedMotion: 'reduce' });
    const motion = await track.evaluate(element => {
      const style = getComputedStyle(element);
      return [style.animationName, style.textOverflow];
    });
    await page.emulateMedia({ reducedMotion: 'no-preference' });
    if (String(motion) !== 'none,ellipsis') throw Error('Reduced motion must replace the marquee with truncation');
    const canvas = await page.locator('.checkin-page').evaluate(element => {
      const style = getComputedStyle(element);
      const header = element.querySelector('.checkin-heading').getBoundingClientRect();
      const grid = element.querySelector('.checkin-task-list').getBoundingClientRect();
      return [style.borderTopWidth, style.paddingTop, style.backgroundColor, style.boxShadow, header.height, grid.top - header.bottom];
    });
    if (String(canvas) !== '0px,0px,rgba(0, 0, 0, 0),none,50,16')
      throw Error('Check-in page must sit on the workspace with a 50px heading and a 16px header gap: ' + canvas);
    await first.getByRole('button', { name: '运行记录', exact: true }).click();
    const fallback = page.locator('.checkin-records-modal');
    await fallback.locator('.checkin-record-run[open]').getByText('原神', { exact: true }).waitFor();
    if (await fallback.locator('.checkin-record-run').count() !== 1) throw Error('Latest-run-only state must display one record');
    await fallback.locator('.checkin-records-footer').getByRole('button', { name: '关闭', exact: true }).click();
    await fallback.waitFor({ state: 'detached' });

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
      if (width === 320) await page.evaluate(() => window.fixture.setLocale('en-US'));
      const layout = await page.locator('.checkin-task').first().evaluate((row, width) => {
        const [head, latest, footer] = row.querySelector('.checkin-card-body').children;
        const actions = [...footer.querySelectorAll('nexus-icon-button')];
        const boxes = actions.map(element => element.getBoundingClientRect());
        const [first, second, third] = [...row.parentElement.children].map(card => card.getBoundingClientRect());
        return {
          responsive: width > 960 ? first.top === second.top && first.right < second.left && third.top > first.bottom
            : first.bottom < second.top && first.left === second.left && first.width === second.width,
          fitsCard: [...row.parentElement.children].every(card => card.scrollWidth <= card.clientWidth),
          badgesFit: [...row.parentElement.querySelectorAll('.checkin-meta > nexus-badge')].every(badge => {
            const box = badge.getBoundingClientRect();
            const text = badge.shadowRoot.querySelector('span');
            return box.height === 24 && box.right <= badge.parentElement.getBoundingClientRect().right &&
              text.clientWidth >= text.scrollWidth;
          }),
          alignedHead: [...head.children].filter(child => child.getClientRects().length).every(child => {
            const childBox = child.getBoundingClientRect();
            const avatar = head.querySelector('.checkin-avatar').getBoundingClientRect();
            return Math.abs((childBox.top + childBox.bottom - avatar.top - avatar.bottom) / 2) < 0.5;
          }),
          tiers: head.getBoundingClientRect().bottom < latest.getBoundingClientRect().top &&
            latest.getBoundingClientRect().bottom < footer.getBoundingClientRect().top,
          squareActions: boxes.length === 3 && boxes.every(box => Math.abs(box.width - (width <= 600 ? 44 : 34)) < 0.1 && box.width === box.height && box.top === boxes[0].top),
          rightAligned: Math.abs(boxes.at(-1).right - footer.getBoundingClientRect().right) < 1,
          labeledIcons: actions.every(element => {
            const button = element.shadowRoot.querySelector('button');
            return Boolean(button.getAttribute('aria-label') && !button.textContent.trim() && button.querySelector('svg path'));
          })
        };
      }, width);
      if (Object.values(layout).some(value => !value)) throw Error(JSON.stringify({ width, layout }));
      if (width === 1280) {
        await page.setViewportSize({ width, height: 800 });
        await page.evaluate(() => window.scrollTo(0, 0));
        if (await page.evaluate(() => document.documentElement.scrollWidth) > width)
          throw Error('Check-in cards overflow the viewport');
        await page.screenshot({ path: path.join(reportRoot, 'checkin-cards-1280.png'), animations: 'disabled' });
      }
    }
    await page.evaluate(() => window.fixture.dispose());
  });
  await test('checkin idle cards show compact pending games, empty setup and live run feedback', async () => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.evaluate(async () => {
      const games = ['原神', '星穹铁道', '绝区零', '崩坏3', '鸣潮'].map((name, index) => ({ id: String(index), name }));
      const base = { remark: '每日签到', enabled: true, schedules: [], nextRunAt: null, recentRun: null,
        notification: { enabled: false, notificationTaskIds: [] }, isRunning: false };
      const state = { revision: 1, timeZoneId: 'UTC', notificationTasks: [],
        platforms: [{ id: 'cn', name: '测试平台', games }],
        tasks: [
          { ...base, id: 'empty', name: 'Empty', games: {} },
          { ...base, id: 'pending', name: 'Pending', games: { cn: games.map(game => game.id) } }
        ]
      };
      const run = Promise.withResolvers();
      window.finishCheckinRun = () => run.resolve(state);
      await window.testMount('game-checkin', { readState: async () => state, runTask: () => run.promise }, 'route');
    });
    const empty = page.locator('[data-item-id="empty"].checkin-task');
    await empty.getByText('暂未配置签到游戏', { exact: true }).waitFor();
    const pending = page.locator('[data-item-id="pending"].checkin-task');
    if (await pending.locator('.checkin-game-tile').count() !== 5 || await pending.locator('.checkin-game-chip').count())
      throw Error('Five pending games must use compact tiles');
    const footer = pending.locator('.checkin-footer-left');
    const remark = footer.locator('.checkin-remark[title="每日签到"]');
    await remark.waitFor();
    await pending.getByRole('button', { name: '立即签到' }).click();
    await footer.getByRole('status').getByText('正在提交签到…', { exact: true }).waitFor();
    if (await footer.locator('.checkin-remark').isVisible()) throw Error('Run feedback must occupy the remark slot');
    await page.evaluate(() => window.finishCheckinRun());
    await remark.waitFor();
  });

  await test('checkin narrow run records show the newest three runs and restore focus', async () => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.evaluate(async () => {
      const results = [
        { platform: 'cn', gameCode: 'one', success: true, message: '今日已签到' },
        { platform: 'cn', gameCode: 'two', success: false, effectState: 'unknown', message: '结果待确认' },
        { platform: 'cn', gameCode: 'three', success: false, message: '官方请求失败' }
      ];
      const runs = ['partial', 'failed', 'success', 'unknown'].map((status, index) => ({
        id: String(index), status, trigger: index === 0 ? 'manual' : 'scheduled',
        startedAt: `2026-06-0${4 - index}T03:00:00Z`, results,
        diagnostics: index === 0 ? [{ code: 'fixture' }] : []
      }));
      const task = { id: 'task', name: 'Task', remark: '', enabled: true, games: { cn: ['one', 'two', 'three'] },
        schedules: [], notification: { enabled: false, notificationTaskIds: [] }, isRunning: false, recentRun: runs[0], runs };
      const platforms = [{ id: 'cn', name: '米游社', games: [
        { id: 'one', name: '原神' }, { id: 'two', name: '绝区零' }, { id: 'three', name: '星穹铁道' }
      ] }];
      const state = { revision: 1, timeZoneId: 'UTC', platforms, notificationTasks: [], tasks: [task] };
      await window.testMount('game-checkin', { readState: async () => state }, 'route');
    });
    const trigger = page.getByRole('button', { name: '运行记录', exact: true });
    const card = page.locator('.checkin-task');
    const modal = page.locator('.checkin-records-modal');
    const dialog = modal.getByRole('dialog', { name: '运行记录 · Task', exact: true });
    await trigger.waitFor();
    const height = (await card.boundingBox()).height;
    await trigger.press('Enter');
    await dialog.waitFor();
    const runs = modal.locator('.checkin-record-run');
    const summaries = runs.locator(':scope > summary');
    const open = await runs.evaluateAll(items => items.map(item => item.open));
    const size = await modal.evaluate(element => element.size);
    if (String(open) !== 'true,false,false' || size !== 'normal' ||
        await card.locator('details').count() || (await card.boundingBox()).height !== height)
      throw Error('Records must use the Host normal size, open the newest of three runs and leave card height unchanged');
    for (const [index, label] of ['部分成功', '全部失败', '全部成功'].entries()) {
      await summaries.nth(index).getByText(label, { exact: true }).waitFor();
      await summaries.nth(index).getByText(index === 0 ? '手动' : '定时', { exact: true }).waitFor();
    }
    await summaries.first().getByText('1/3', { exact: true }).waitFor();
    const games = runs.first().locator('.checkin-record-games');
    if (String(await games.locator('.checkin-record-mark').allTextContents()) !== '✓,!,✕')
      throw Error('Record game rows must show individual outcomes');
    await games.getByText('原神', { exact: true }).waitFor();
    await games.getByText('今日已签到', { exact: true }).waitFor();
    const diagnostic = runs.first().locator('.checkin-record-diagnostic');
    const disclosure = diagnostic.locator('summary');
    const arrowState = () => disclosure.locator('nexus-icon').evaluate(icon => [icon.name, getComputedStyle(icon).rotate]);
    if (String(await arrowState()) !== 'chevronRight,none') throw Error('Collapsed diagnostics must point right');
    await disclosure.press('Enter');
    if (!await diagnostic.locator('pre').isVisible() || !(await diagnostic.locator('pre').textContent()).includes('"code": "fixture"') ||
        String(await arrowState()) !== 'chevronRight,90deg') throw Error('Expanded diagnostics must reveal JSON and point down');

    const headerClose = dialog.locator('header button.close');
    const footerClose = modal.locator('.checkin-records-footer').getByRole('button', { name: '关闭', exact: true });
    await page.keyboard.press('Escape');
    if (!await modal.evaluate(element => element.open)) throw Error('Escape bypassed explicit modal dismissal');
    await page.mouse.click(8, 8);
    if (!await modal.evaluate(element => element.open)) throw Error('Backdrop bypassed explicit modal dismissal');

    const closePaths = [() => headerClose.click(), () => footerClose.click()];
    for (let index = 0; index < closePaths.length; index++) {
      if (index) await trigger.click();
      if (index === closePaths.length - 1) {
        await page.setViewportSize({ width: 360, height: 460 });
        const bounds = await dialog.boundingBox();
        if (bounds.x < 0 || bounds.x + bounds.width > 360) throw Error('Records modal overflows a narrow viewport');
      }
      if (!await headerClose.isEnabled() || !await footerClose.isEnabled()) throw Error('Visible close controls must be enabled');
      await closePaths[index]();
      await modal.waitFor({ state: 'detached' });
      if (!await trigger.evaluate(element => element === document.activeElement))
        throw Error(`Records dismissal ${index + 1} did not restore focus to the trigger`);
    }
  });
}
