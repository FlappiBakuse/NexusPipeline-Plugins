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

}
