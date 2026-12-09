import { choose } from './controls.mjs';

export async function activitySurfaceCases({page,test}) {

  await test('activity settings apply only on Save and discard Cancel or Close', async () => {
    for (const action of ['取消', '关闭', '保存']) {
      await mount();
      const before = await page.evaluate(() => structuredClone(window.activityState));
      await page.getByRole('button', { name: '活动设置', exact: true }).click();
      await page.getByRole('switch', { name: '原神', exact: true }).click();
      await choose(page.locator('nexus-select[aria-label="蔚蓝档案 内容进度"]'), 'jp');
      await page.locator('.activity-game-row[data-item-id="honkai-star-rail"] nexus-drag-handle').press('ArrowUp');
      await page.getByRole('spinbutton', { name: '轮播频率（秒）', exact: true }).fill('45');
      if (!await page.evaluate(before => window.activityWrites === 0 && JSON.stringify(window.activityState) === JSON.stringify(before), before))
        throw Error('Editing settings changed the effective subscriptions before Save');
      await page.locator('nexus-modal').getByRole('button', { name: action, exact: true }).click();
      await page.locator('nexus-modal').waitFor({ state: 'detached' });
      if (action === '保存') {
        if (!await page.evaluate(() => window.activityWrites === 1 && window.activityState.rotationSeconds === 45 &&
          !window.activityState.selectedFeedIds.includes('gi') && window.activityState.progressions['blue-archive'] === 'jp' &&
          window.activityState.gameOrder[0] === 'honkai-star-rail')) throw Error('Save did not apply the entire draft once');
      } else if (!await page.evaluate(before => window.activityWrites === 0 && JSON.stringify(window.activityState) === JSON.stringify(before), before))
        throw Error(action + ' changed the saved activity settings');
      await page.evaluate(() => window.fixture.dispose());
    }
  });
  await test('activity rotation validates empty, business and native bounds before saving', async () => {
    await mount();
    await page.getByRole('button', { name: '活动设置', exact: true }).click();
    const field = page.locator('nexus-number-input[aria-label="轮播频率（秒）"]');
    const input = field.getByRole('spinbutton');
    const save = page.locator('nexus-modal').getByRole('button', { name: '保存', exact: true });
    for (const raw of ['', '0', '9', '121']) {
      await input.fill(raw);
      await save.click();
      if (await field.getAttribute('aria-invalid') !== 'true' || await input.inputValue() !== raw ||
          !await input.evaluate(element => element.getRootNode().activeElement === element))
        throw Error('Rotation did not retain, mark and focus invalid input: ' + raw);
      if (await page.evaluate(() => window.activityWrites) !== 0) throw Error('Invalid rotation was written');
      await input.fill('45');
      if (raw === '0' || raw === '9') {
        if (await field.getAttribute('aria-invalid') === 'true') throw Error('Business error did not clear on edit');
      }
      await input.press('Tab');
      if (await field.getAttribute('aria-invalid') === 'true') throw Error('Rotation error did not clear after correction');
    }
    await input.fill('-1');
    await save.click();
    await page.locator('nexus-modal').waitFor({ state: 'detached' });
    if (!await page.evaluate(() => window.activityWrites === 1 && window.activityState.rotationSeconds === -1))
      throw Error('The allowed -1 setting did not save');
    await page.evaluate(() => window.fixture.dispose());
  });

  async function mount(localZone=false) {
    await page.evaluate(async localZone=>{
      const point={instantUtc:'2030-01-01T00:00:00Z',rawValue:'',timeBasis:'utc',sourceZone:'UTC'};
      const feed=(game,id,title,progression='cn')=>({id,game,server:progression==='cn'?'国服':'日服',progressionId:progression,
        contentLocale:'zh-CN',enabled:true,overview:{title,coverId:id,end:point},
        events:[{id:id+'-event',title:title+' Event',start:{...point,instantUtc:'2020-01-01T00:00:00Z'},playEnd:point}]});
      let state={revision:1,selectedFeedIds:['gi','hsr'],gameOrder:['genshin-impact','honkai-star-rail','blue-archive'],
        rotationSeconds:30,pauseOnHover:true,pauseWhenHidden:true,pauseOnInteraction:true,displayZone:'Asia/Shanghai',
        progressions:{'blue-archive':'cn'},progressionOptions:{'blue-archive':[{value:'cn',label:'国服'},{value:'jp',label:'日服'}]},
        feeds:[feed('genshin-impact','gi','Alpha'),feed('honkai-star-rail','hsr','Beta'),
          feed('blue-archive','ba-cn','Blue Archive'),feed('blue-archive','ba-jp','Blue Archive JP','jp')]};
      if(localZone)delete state.displayZone;
      window.activityReads=0;window.activityWrites=0;window.activityState=state;
      await window.testMount('game-activities',{readState:async()=>state,subscribe:(deliver,failed)=>{
        window.activitySubscription={deliver,failed};return()=>{};
      },refreshAll:async()=>state,
        readCover:async()=>{window.activityReads++;return window.fixturePng();},
        saveSettings:async value=>{window.activityWrites++;state={...value,revision:state.revision+1};window.activityState=state;return state;}},'overview.cards');
    },localZone);
    await page.locator('.activity-slide[aria-hidden=false]').getByText('Alpha',{exact:true}).waitFor();
  }



  await test('activity selection preserves focus and returns from details',async()=>{
    await mount();
    await page.getByRole('button',{name:'下一款游戏',exact:true}).click();
    await page.locator('.activity-slide[aria-hidden=false]').getByText('Beta',{exact:true}).waitFor();
    if(!await page.getByRole('button',{name:'下一款游戏',exact:true}).evaluate(element=>element.matches(':focus-within')||document.activeElement===element))
      throw Error('Activity navigation lost keyboard focus');
    await page.getByRole('button',{name:'查看崩坏：星穹铁道活动详情',exact:true}).click();
    await page.getByRole('heading',{name:'Beta Event',exact:true}).waitFor();
    await page.keyboard.press('Escape');
    await page.mouse.click(2, 2);
    const dialog = page.locator('nexus-modal');
    if (!await dialog.evaluate(element => element.open)) throw Error('Implicit dismissal closed the activity details');
    await dialog.getByRole('button', { name: '关闭', exact: true }).click();
    const exit=await page.evaluate(()=>{
      const modal=document.querySelector('nexus-modal');
      return {connected:!!modal,open:modal?.open,inert:modal?.inert,content:modal?.textContent.includes('Beta Event')};
    });
    if(!exit.connected||exit.open||!exit.inert||!exit.content)throw Error('Modal discarded its normal exit content: '+JSON.stringify(exit));
    await page.locator('nexus-modal').waitFor({state:'detached'});
    if(!await page.evaluate(()=>document.activeElement?.classList.contains('activity-hit')))throw Error('Modal did not return focus to the active card');
    await page.evaluate(()=>window.fixture.hide());
    await page.evaluate(()=>window.fixture.show());
    await page.locator('.activity-slide[aria-hidden=false]').getByText('Beta',{exact:true}).waitFor();
  });


}
