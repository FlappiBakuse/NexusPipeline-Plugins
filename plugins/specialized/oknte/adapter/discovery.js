'use strict';

globalThis.nexusDiscoverScript = defineOkScriptDiscovery({
  id: 'oknte', app: 'ok-nte', task: 'DailyRoutineTask', version: 'v1.5.12',
  origins: { China: 'https://cnb.cool/BnanZ0/ok-nte-update.git', Global: 'https://github.com/BnanZ0/ok-nte-update.git' },
  inputs: ['requirements.txt', 'src/config.py', 'src/tasks/daily/DailyRoutineTask.py'],
  configs: [['main', 'DailyRoutineTask.json'], ['routine-configs', 'DailyRoutineTaskConfigs.json'], ['devices', 'devices.json']]
});
