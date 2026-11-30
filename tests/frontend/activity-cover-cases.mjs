export async function activityCoverCases({ page, test }) {
  await test('activity detail lays out the region, source and long copy around available covers', async () => {
    await page.mouse.move(0, 0);
    const viewport = page.viewportSize();
    try {
      await page.evaluate(async () => {
        const feed = { id: 'one', game: 'genshin-impact', server: 'CN', enabled: true,
          overview: { title: 'Activity detail' }, events: [
            { id: 'loaded', title: '活动介绍', summary: '完整介绍\n' + 'https://example.com/' + 'long'.repeat(55), coverId: 'valid' },
            { id: 'failed', title: '封面无效', coverId: 'invalid' },
            { id: 'absent', title: '无封面' },
          ] };
        const state = { revision: 1, settingsRevision: 1, selectedFeedIds: ['one'], rotationSeconds: -1,
          displayZone: 'Asia/Tokyo', feeds: [feed] };
        const covers = window.layoutCover = { attempted: [] };
        await window.testMount('game-activities', {
          invoke: async operation => operation === 'read-state' ? state : { revision: 1, feed },
          image: async (operation, id) => {
            if (operation === 'read-cached-cover') throw Error('activity_cover_not_cached');
            covers.attempted.push(id);
            if (id === 'invalid') return { blob: new Blob(['invalid'], { type: 'image/png' }), release() {} };
            await new Promise(resolve => { covers.finish = resolve; });
            return { blob: window.fixturePng(), release() {} };
          }, subscribe: () => () => {},
        }, 'overview.cards', 'zh-CN', true);
      });
      await page.getByRole('button', { name: '查看原神活动详情', exact: true }).click();
      const modal = page.locator('nexus-modal');
      const details = modal.locator('.activity-details');
      const title = details.getByRole('heading', { name: '原神', exact: true });
      await title.waitFor();
      const badge = details.locator('nexus-badge');
      const zone = details.getByText(/以下时间按本机时区.*Asia\/Tokyo/);
      const source = details.getByText('数据来源：SRA', { exact: true });
      if (await details.getByText('游戏活动', { exact: true }).count() ||
        await badge.evaluate(element => element.label) !== 'CN')
        throw Error('Activity title and region must use one shared-badge heading without the old subtitle');
      const [titleBox, badgeBox, zoneBox, sourceBox] = await Promise.all([
        title.boundingBox(), badge.boundingBox(), zone.boundingBox(), source.boundingBox()
      ]);
      if (titleBox.x + titleBox.width >= badgeBox.x || zoneBox.x + zoneBox.width >= sourceBox.x ||
        Math.abs(zoneBox.y - sourceBox.y) > 1)
        throw Error('The region and source must be to the right of their related text');
      const cards = details.locator('article');
      const first = cards.first(), copy = first.locator('.activity-event-copy'), cover = first.locator('.activity-event-cover');
      const fullWidth = card => card.evaluate(element => {
        const text = element.querySelector('.activity-event-copy');
        return Math.abs(text.clientWidth - element.clientWidth) < 1;
      });
      await page.waitForFunction(() => typeof window.layoutCover.finish === 'function' &&
        window.layoutCover.attempted.includes('invalid'));
      if (!await fullWidth(first) || await cover.isVisible()) throw Error('Pending covers must not reserve space');
      if (!await fullWidth(cards.nth(1)) || !await fullWidth(cards.nth(2))) throw Error('Unavailable covers must not reserve space');
      await page.evaluate(() => window.layoutCover.finish());
      await page.waitForFunction(() => {
        const image = document.querySelector('.activity-event-cover');
        return image?.naturalWidth === 1 && image.getBoundingClientRect().width > 0;
      });
      const [copyBox, coverBox] = await Promise.all([copy.boundingBox(), cover.boundingBox()]);
      if (copyBox.x + copyBox.width > coverBox.x + .5 || Math.abs(copyBox.width / coverBox.width - 1.5) > .08)
        throw Error('Text must wrap within its 60 percent column and stay clear of the cover');
      const intro = copy.getByText(/完整介绍/);
      if (!await intro.evaluate(element => element.scrollWidth <= element.clientWidth + 1 &&
        getComputedStyle(element).whiteSpace === 'pre-line' &&
        element.clientHeight > parseFloat(getComputedStyle(element).lineHeight) * 2))
        throw Error('Long text and its line break must fit the copy column');
      await page.evaluate(() => window.fixture.setLocale('en-US'));
      await details.getByRole('heading', { name: 'Genshin Impact', exact: true }).waitFor();
      await details.getByText('Data source: SRA', { exact: true }).waitFor();
      await page.setViewportSize({ width: 360, height: 800 });
      const [narrowCopy, narrowCover] = await Promise.all([copy.boundingBox(), cover.boundingBox()]);
      if (narrowCover.y + .5 < narrowCopy.y + narrowCopy.height ||
        !await details.evaluate(element => element.scrollWidth <= element.clientWidth + 1))
        throw Error('Narrow details must stack the cover below the copy without horizontal overflow');
    } finally {
      await page.setViewportSize(viewport);
    }
  });

  await test('activity detail replaces pending modal work after a new revision and deselection', async () => {
    await page.mouse.move(0, 0);
    await page.evaluate(async () => {
      const requests = [], covers = [];
      const feed = { id: 'one', game: 'genshin-impact', server: 'CN', enabled: true, overview: { title: 'Activity detail' } };
      let state = { revision: 1, settingsRevision: 1, selectedFeedIds: ['one'], rotationSeconds: -1, feeds: [feed] };
      const controls = window.activityRevision = { requests, covers };
      await window.testMount('game-activities', {
        invoke: async (operation, _input, signal) => {
          if (operation === 'read-state') return state;
          const revision = state.revision;
          return new Promise(resolve => requests.push({ revision, signal, complete: () => resolve({ revision, feed: {
            ...feed, events: [{ id: 'event', title: 'Revision ' + revision, coverId: 'cover-' + revision }]
          } }) }));
        },
        image: async (operation, id) => {
          covers.push([operation, id]);
          return { blob: window.fixturePng(), release() {} };
        },
        subscribe: deliver => {
          controls.publish = selected => {
            state = { ...state, revision: state.revision + 1, selectedFeedIds: selected ? ['one'] : [] };
            deliver();
          };
          return () => {};
        }
      }, 'overview.cards', 'zh-CN', true);
    });
    await page.getByRole('button', { name: '查看原神活动详情', exact: true }).click();
    const modal = page.locator('nexus-modal');
    await modal.waitFor();
    await page.evaluate(() => window.activityRevision.publish(true));
    await page.waitForFunction(() => window.activityRevision.requests.length === 2, null, { timeout: 2500 });
    if (!await page.evaluate(() => window.activityRevision.requests[0].signal.aborted))
      throw Error('Open detail did not cancel the superseded revision');
    await page.evaluate(() => window.activityRevision.requests.forEach(request => request.complete()));
    await modal.getByRole('heading', { name: 'Revision 2', exact: true }).waitFor();
    if (await modal.getByRole('heading', { name: 'Revision 1', exact: true }).count() ||
      await page.evaluate(() => window.activityRevision.covers.some(([, id]) => id === 'cover-1')))
      throw Error('Superseded detail reached the open modal');
    await page.evaluate(() => window.activityRevision.publish(true));
    await page.waitForFunction(() => window.activityRevision.requests.length === 3);
    await page.evaluate(() => window.activityRevision.publish(false));
    await page.waitForFunction(() => window.activityRevision.requests[2].signal.aborted);
    await page.evaluate(() => window.activityRevision.requests[2].complete());
    if (!await modal.evaluate(element => element.open) || await modal.getByRole('heading', { name: 'Revision 3', exact: true }).count())
      throw Error('Deselecting the feed closed the modal or published its late detail');
  });

  await test('activity detail retries a failed hover cover and keeps the second image independent', async () => {
    await page.mouse.move(0, 0);
    await page.evaluate(async () => {
      const calls = [], controls = window.activityRetry = { calls };
      const feed = { id: 'one', game: 'genshin-impact', server: 'CN', enabled: true, overview: { title: 'Activity detail' },
        events: [{ id: 'first', title: 'First event', coverId: 'first-cover' },
          { id: 'second', title: 'Second event', coverId: 'second-cover' }] };
      const state = { revision: 1, settingsRevision: 1, selectedFeedIds: ['one'], rotationSeconds: -1, feeds: [feed] };
      let first = true;
      await window.testMount('game-activities', {
        invoke: async operation => operation === 'read-state' ? state : { revision: 1, feed },
        image: async (operation, id) => {
          calls.push([operation, id]);
          if (operation === 'read-cached-cover') {
            await new Promise(resolve => { controls.miss = resolve; });
            throw Error('activity_cover_not_cached');
          }
          if (id === 'first-cover' && first) {
            first = false;
            throw Error('Hover request failed');
          }
          return { blob: window.fixturePng(), release() {} };
        }, subscribe: () => () => {},
      }, 'overview.cards', 'zh-CN', true);
    });
    const target = page.getByRole('button', { name: '查看原神活动详情', exact: true });
    await target.hover();
    await page.waitForFunction(() => typeof window.activityRetry.miss === 'function');
    await page.evaluate(() => window.activityRetry.miss());
    await page.waitForFunction(() => window.activityRetry.calls.some(([operation, id]) =>
      operation === 'read-cover' && id === 'first-cover'));
    await target.click();
    await page.waitForFunction(() => document.querySelector('.activity-event-cover')?.naturalWidth === 1, null, { timeout: 2500 });
    const attempts = await page.evaluate(() => window.activityRetry.calls.filter(([operation, id]) =>
      operation === 'read-cover' && id === 'first-cover').length);
    if (attempts !== 2) throw Error('Open did not retry the failed hover cover once');

    await page.locator('nexus-modal').getByRole('button', { name: '关闭', exact: true }).click();
    await page.locator('nexus-modal').waitFor({ state: 'detached' });
    await page.mouse.move(0, 0);
    await page.evaluate(() => document.querySelector('.activity-hit').click());
    await page.waitForFunction(() => window.activityRetry.calls.filter(([operation, id]) =>
      operation === 'read-cover' && id === 'second-cover').length === 2, null, { timeout: 2500 });
    const state = await page.evaluate(() => ({
      local: window.activityRetry.calls.filter(([operation]) => operation === 'read-cached-cover').length,
      network: window.activityRetry.calls.filter(([operation, id]) => operation === 'read-cover' && id === 'first-cover').length
    }));
    if (state.local !== 2 || state.network !== 2) throw Error('Second cover waited behind the first local read');
  });

  await test('activity detail leaves lower covers to visibility and keeps text when a cover fails', async () => {
    await page.setViewportSize({ width: 360, height: 600 });
    await page.mouse.move(0, 0);
    try {
      await page.evaluate(async () => {
        const requests = [];
        const feed = { id: 'one', game: 'genshin-impact', server: 'CN', enabled: true,
          overview: { title: 'Activity detail' }, events: [
            { id: 'first', title: 'Text only' }, { id: 'second', title: 'Readable second', coverId: 'early-cover' },
            { id: 'third', title: 'Visible on scroll', coverId: 'later-cover' }
          ] };
        const state = { revision: 1, settingsRevision: 1, selectedFeedIds: ['one'], rotationSeconds: -1, feeds: [feed] };
        window.activityRequests = requests;
        await window.testMount('game-activities', {
          invoke: async operation => operation === 'read-state' ? state : { revision: 1, feed },
          image: async (operation, id) => {
            requests.push([operation, id]);
            if (id === 'early-cover') throw Error('Controlled offline cover');
            return { blob: window.fixturePng(), release() {} };
          }, subscribe: () => () => {},
        }, 'overview.cards', 'zh-CN', true);
      });
      await page.waitForFunction(() => window.activityRequests.some(([operation]) => operation === 'read-cached-cover'));
      await page.getByRole('button', { name: '查看原神活动详情', exact: true }).click();
      await page.getByRole('heading', { name: 'Readable second', exact: true }).waitFor();
      await page.waitForFunction(() => window.activityRequests.some(([operation, id]) =>
        operation === 'read-cover' && id === 'early-cover'));
      const observed = await page.evaluate(() => window.activityRequests);
      if (observed.some(([, id]) => id === 'later-cover')) throw Error('Lower activity fetched before it was visible');
      const cover = page.locator('.activity-event-cover').first();
      if (await cover.isVisible() || await cover.getAttribute('src')) throw Error('Failed cover exposed a broken image');
      await page.getByRole('heading', { name: 'Visible on scroll', exact: true }).scrollIntoViewIfNeeded();
      await page.waitForFunction(() => window.activityRequests.some(([operation, id]) =>
        operation === 'read-cover' && id === 'later-cover'));
    } finally { await page.setViewportSize({ width: 1280, height: 800 }); }
  });

  await test('activity detail pre-reads the active feed and hands off the first cover', async () => {
    await page.mouse.move(0, 0);
    await page.evaluate(async () => {
      const calls = [], pending = new Map();
      const feed = { id: 'one', game: 'genshin-impact', server: 'CN', enabled: true,
        overview: { title: 'Cover timing' }, events: [] };
      const detail = { ...feed, events: [
        { id: 'first', title: 'First event', coverId: 'first-cover' },
        { id: 'second', title: 'Second event', coverId: 'second-cover' },
        { id: 'ended', title: 'Ended event', endsAt: '2020-01-01T00:00:00Z', coverId: 'ended-cover' }
      ] };
      const other = { ...feed, id: 'two', game: 'honkai-star-rail' };
      const state = { revision: 1, settingsRevision: 1, selectedFeedIds: ['one', 'two'], rotationSeconds: -1,
        feeds: [feed, other] };
      window.activityTiming = { calls, pending };
      await window.testMount('game-activities', {
        invoke: async (operation, input) => {
          if (operation === 'read-state') return state;
          calls.push([operation, input.feedId]);
          return { revision: 1, feed: input.feedId === 'one' ? detail : other };
        },
        image: async (operation, id, signal) => {
          calls.push([operation, id]);
          if (operation === 'read-cached-cover') throw Error('activity_cover_not_cached');
          if (id !== 'first-cover' && id !== 'second-cover') throw Error('Unexpected cover');
          await new Promise(resolve => pending.set(id, { resolve, signal }));
          return { blob: window.fixturePng(), release() { calls.push(['release', id]); } };
        }, subscribe: () => () => {},
      }, 'overview.cards', 'zh-CN', true);
    });
    await page.waitForFunction(() => window.activityTiming.calls.some(([operation, id]) =>
      operation === 'read-cached-cover' && id === 'first-cover'), null, { timeout: 2500 });
    const assertCalls = async expected => {
      const calls = await page.evaluate(() => window.activityTiming.calls);
      if (JSON.stringify(calls) !== JSON.stringify(expected)) throw Error('Unexpected requests: ' + JSON.stringify(calls));
    };
    const cached = [['read-feed', 'one'], ['read-cached-cover', 'first-cover']];
    await assertCalls(cached);
    const target = page.getByRole('button', { name: '查看原神活动详情' });
    await target.hover();
    await page.waitForFunction(() => window.activityTiming.pending.has('first-cover'));
    await assertCalls([...cached, ['read-cover', 'first-cover']]);
    await target.click();
    await page.getByRole('heading', { name: 'First event' }).waitFor();
    await page.waitForFunction(() => window.activityTiming.pending.has('second-cover'));
    await assertCalls([...cached, ['read-cover', 'first-cover'], ['read-cover', 'second-cover']]);
    await page.evaluate(() => window.activityTiming.pending.get('first-cover').resolve());
    await page.waitForFunction(() => document.querySelector('.activity-event-cover')?.naturalWidth === 1);
    await page.locator('nexus-modal').getByRole('button', { name: '关闭', exact: true }).click();
    if (!await page.evaluate(() => window.activityTiming.pending.get('second-cover').signal.aborted))
      throw Error('Closing the activity detail did not cancel the second image');
    await page.evaluate(() => window.activityTiming.pending.get('second-cover').resolve());
    await page.waitForFunction(() => window.activityTiming.calls.some(([operation, id]) =>
      operation === 'release' && id === 'second-cover'));
  });

  await test('activity first mount includes decoded overview cover while detail read is pending', async () => {
    const result = await page.evaluate(async () => {
      let summaries = 0, details = 0, local = 0, network = 0, releaseDetail;
      const feed = { id: 'one', game: 'blue-archive', server: 'CN', enabled: true,
        overview: { title: 'Prepared cover', coverId: 'one-cover' } };
      const state = { revision: 1, settingsRevision: 1, selectedFeedIds: ['one'],
        gameOrder: ['blue-archive'], rotationSeconds: 30, feeds: [feed] };
      await window.testMount('game-activities', {
        invoke: async operation => {
          if (operation === 'read-state') { summaries++; return state; }
          details++;
          await new Promise(resolve => { releaseDetail = resolve; });
          return { revision: 1, feed: { ...feed, events: [] } };
        },
        image: async operation => {
          if (operation === 'read-cached-cover') local++; else network++;
          return { blob: window.fixturePng(), release() {} };
        }, subscribe: () => () => {}
      }, 'overview.cards', 'zh-CN', true);
      const image = document.querySelector('.activity-cover');
      releaseDetail?.();
      return { summaries, details, local, network, width: image?.naturalWidth, hidden: image?.hidden };
    });
    if (result.summaries !== 1 || result.details !== 1 || result.local !== 1 || result.network !== 0 ||
      result.width !== 1 || result.hidden) throw Error(JSON.stringify(result));
  });

  await test('activity detail discards late reads after switching cards and accepts the current revision', async () => {
    await page.mouse.move(0, 0);
    await page.evaluate(async () => {
      const first = { id: 'one', game: 'genshin-impact', server: 'CN', enabled: true, overview: { title: 'First game' } };
      const second = { ...first, id: 'two', game: 'honkai-star-rail', overview: { title: 'Second game' } };
      const request = { calls: [], covers: [], publish: undefined };
      let state = { revision: 1, settingsRevision: 1, selectedFeedIds: ['one', 'two'], rotationSeconds: -1,
        feeds: [first, second] };
      window.detailRequest = request;
      await window.testMount('game-activities', {
        invoke: async (operation, input, signal) => {
          if (operation === 'read-state') return state;
          const revision = state.revision;
          return new Promise(resolve => request.calls.push({ id: input.feedId, revision, signal, resolve: (valid = true) => {
            const feed = input.feedId === first.id ? first : second;
            resolve({ revision: valid ? revision : revision - 1, feed: { ...feed,
              events: [{ id: 'event', title: 'Event ' + revision, coverId: 'cover-' + feed.id + '-' + revision }] } });
          } }));
        },
        image: async (operation, id) => {
          request.covers.push([operation, id]);
          return { blob: window.fixturePng(), release() {} };
        },
        subscribe: deliver => {
          request.publish = () => { state = { ...state, revision: state.revision + 1 }; deliver(); };
          return () => {};
        },
      }, 'overview.cards', 'zh-CN', true);
    });
    const count = expected => page.waitForFunction(value => window.detailRequest.calls.length === value, expected);
    await count(1);
    await page.getByRole('button', { name: '下一款游戏', exact: true }).click();
    await count(2);
    await page.evaluate(() => window.detailRequest.publish());
    await count(3);
    const requests = await page.evaluate(() => window.detailRequest.calls.map(({ id, revision, signal }) => [id, revision, signal.aborted]));
    if (JSON.stringify(requests) !== JSON.stringify([['one', 1, true], ['two', 1, true], ['two', 2, false]]))
      throw Error('Unexpected preview ownership: ' + JSON.stringify(requests));
    await page.evaluate(() => {
      const requests = window.detailRequest.calls;
      requests[0].resolve();
      requests[1].resolve();
      requests[2].resolve(false);
    });
    const target = page.getByRole('button', { name: '查看崩坏：星穹铁道活动详情', exact: true });
    await target.click();
    await count(4);
    await page.evaluate(() => window.detailRequest.calls[3].resolve());
    await page.getByRole('heading', { name: 'Event 2' }).waitFor();
    await page.waitForFunction(() => document.querySelector('.activity-event-cover')?.naturalWidth === 1);
    const covers = await page.evaluate(() => window.detailRequest.covers);
    if (covers.length !== 1 || covers[0][1] !== 'cover-two-2')
      throw Error('Late or wrong revision prepared an image: ' + JSON.stringify(covers));
  });
  await test('activity cover recovery and centered toolbar', async () => {
    await page.evaluate(async () => {
      window.coverAttempts = 0;
      const feed = { id: 'one', game: 'blue-archive', server: 'CN', enabled: true,
        overview: { title: 'Recoverable cover', coverId: 'one-cover' }, events: [] };
      const empty = { ...feed, id: 'empty', overview: { title: 'No source cover' } };
      const state = { revision: 1, settingsRevision: 1, selectedFeedIds: ['one', 'empty'],
        gameOrder: ['blue-archive'], rotationSeconds: 30, feeds: [feed, empty] };
      const canvas = document.createElement('canvas'); canvas.width = canvas.height = 4;
      const blob = await new Promise(resolve => canvas.toBlob(resolve, 'image/png'));
      await window.testMount('game-activities', {
        invoke: async (operation, input) => operation === 'read-feed'
          ? { revision: 1, feed: input.feedId === 'one' ? feed : empty } : state,
        image: async operation => {
          if (operation === 'read-cached-cover') throw Error('activity_cover_not_cached');
          if (++window.coverAttempts === 1) throw Error('controlled first download failure');
          return { blob, release() {} };
        }, subscribe: () => () => {}
      }, 'overview.cards', 'zh-CN', true);
    });
    await page.waitForFunction(() => window.coverAttempts === 1);
    if (await page.locator('.activity-cover').first().isVisible()) throw Error('A failed cover must keep its background');
    await page.getByRole('button', { name: '刷新', exact: true }).click();
    await page.waitForFunction(() => document.querySelector('.activity-cover')?.naturalWidth === 4);
    if (await page.locator('.activity-cover').nth(1).isVisible()) throw Error('An absent source cover must not show a broken image');
    const firstAttempts = await page.evaluate(() => window.coverAttempts);
    await page.getByRole('button', { name: '刷新', exact: true }).click();
    if (await page.evaluate(() => window.coverAttempts) !== firstAttempts) throw Error('A loaded cover was downloaded again');
    for (const name of ['放大卡片', '暂停轮播', '刷新', '活动设置']) {
      const button = page.getByRole('button', { name, exact: true }); await button.hover();
      if (await button.evaluate(element => !!element.getRootNode().host.closest('nexus-tooltip')))
        throw Error(name + ' repeats its action name in a delayed bubble');
      const offset = await button.evaluate(element => {
        const glyph = element.getRootNode().host.querySelector('[slot=icon]').getBoundingClientRect();
        const box = element.getBoundingClientRect();
        return { x: Math.abs(glyph.x + glyph.width / 2 - box.x - box.width / 2),
          y: Math.abs(glyph.y + glyph.height / 2 - box.y - box.height / 2) };
      });
      if (offset.x > 0.5 || offset.y > 0.5) throw Error(name + ': ' + JSON.stringify(offset));
    }
    for (const direction of ['previous', 'next']) {
      const arrow = page.locator('button.activity-' + direction);
      const size = await arrow.locator('svg').boundingBox();
      if (!size || size.height < size.width * 1.5) throw Error('Navigation must use tall narrow SVG chevrons');
      await page.mouse.move(0, 0);
      const read = () => arrow.evaluate(button => {
        const style = getComputedStyle(button);
        return { width: button.getBoundingClientRect().width, background: style.backgroundColor,
          border: style.borderWidth, color: style.color, filter: getComputedStyle(button.querySelector('svg')).filter };
      });
      const idle = await read();
      await arrow.hover();
      const hover = await read();
      if (idle.width !== 44 || idle.background !== 'rgba(0, 0, 0, 0)' || hover.background !== idle.background ||
        idle.border !== '0px' || hover.border !== idle.border || hover.color === idle.color || hover.filter === idle.filter)
        throw Error('Navigation did not highlight the bare arrow: ' + JSON.stringify({ idle, hover }));
    }
    const cached = await page.evaluate(() => {
      window.fixture.hide(); window.fixture.show();
      const image = document.querySelector('.activity-cover');
      return { width: image.naturalWidth, hidden: image.hidden, attempts: window.coverAttempts };
    });
    if (cached.width !== 4 || cached.hidden || cached.attempts !== firstAttempts)
      throw Error('Returning to overview did not display the loaded cover immediately: ' + JSON.stringify(cached));
  });
  await test('activity cover recovers after hide show during download', async () => {
    await page.evaluate(async () => {
      window.coverAttempts = 0;
      const canvas = document.createElement('canvas'); canvas.width = canvas.height = 4;
      const blob = await new Promise(resolve => canvas.toBlob(resolve, 'image/png'));
      const feed = { id: 'one', game: 'blue-archive', server: 'CN', enabled: true,
        overview: { title: 'Delayed cover', coverId: 'delayed' }, events: [] };
      const state = { revision: 1, settingsRevision: 1, selectedFeedIds: ['one'],
        gameOrder: ['blue-archive'], rotationSeconds: 30, feeds: [feed] };
      await window.testMount('game-activities', {
        invoke: async operation => operation === 'read-feed' ? { revision: 1, feed } : state,
        image: async operation => {
          if (operation === 'read-cached-cover') throw Error('activity_cover_not_cached');
          if (++window.coverAttempts === 1) await new Promise(resolve => { window.releaseCover = resolve; });
          return { blob, release() {} };
        }, subscribe: () => () => {}
      }, 'overview.cards', 'zh-CN', true);
    });
    await page.waitForFunction(() => window.coverAttempts === 1);
    await page.evaluate(() => { window.fixture.hide(); window.fixture.show(); });
    await page.waitForFunction(() => document.querySelector('.activity-cover')?.naturalWidth === 4);
    await page.evaluate(() => window.releaseCover());
    if (await page.locator('.activity-cover').isHidden()) throw Error('The cancelled download replaced the current visible cover');
  });

}
