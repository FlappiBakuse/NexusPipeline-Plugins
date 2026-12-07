'use strict';

globalThis.nexusTaskAdapter = defineTaskAdapter('oknte', {
  read: oknteRead, tasks: oknteTasks, configuration: oknteConfiguration, observe: oknteObserve,
  structured: { dependencies: null, projection: null }, retryNotExecuted: true
});
