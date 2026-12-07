'use strict';

globalThis.nexusDiscoverScript = defineOkScriptDiscovery({
  id: 'okww', app: 'ok-ww', task: 'DailyTask', version: 'v3.8.14',
  origins: { China: 'https://cnb.cool/ok-oldking/ok-ww-update2.git', Global: 'https://github.com/ok-oldking/ok-ww-update.git' },
  inputs: ['requirements.txt', 'config.py', 'src/task/DailyTask.py'],
  configs: [['main', 'DailyTask.json'], ['devices', 'devices.json'], ['farm-4c', 'FarmEchoTask.json', true], ['nightmare', 'NightmareNestTask.json', true]],
  accountPreview: okwwAccountPreview
});
