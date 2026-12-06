import { resource, request, events, intent } from '../maa-fixture.mjs';

const name = '领取每日奖励', entry = '采购_入口', key = name + '<|||>' + entry;
const metadata = () => ({ 'interface.json': { name: 'MaaStellaSora', controller: [{ name: 'Win32', type: 'Win32' }],
  resource: [{ name: 'Default' }], task: [{ name, entry, repeatable: true }], option: {} } });
const item = (extra = {}) => ({ name, entry, default_check: true, repeat_count: 1, ...extra });
const document = (tasks = [item()]) => ({ TaskItems: tasks, CurrentTasks: [key], AfterTask: 'None' });
const input = (phase, doc = document(), global = {}, extra = {}) => request('maas', phase,
  [resource('main', doc, 'config/instances/stable.json'), resource('global', global, 'config/config.json'), resource('settings', { DefaultConfig: 'Default' })], extra);
const logs = (texts, instance = 'stable', first = 1) => events(texts, 'file:0', '[INF] [cfg=Default][inst=' + instance + '][src=Monitor][op=MonitorLog] ', first);

export function cases(invoke) {
  const rows = [], sources = metadata();
  const add = (name, value, expect, error, sourceFiles = sources) => rows.push({ name, input: value, sourceFiles, expect, ...(error ? { error } : {}) });
  add('stable file id owns configuration', input('discover'), { 'tasks.0.taskId': 'maas:stable/0', 'tasks.0.isSelected': true });
  const snapshot = input('discover');
  snapshot.resources = snapshot.resources.map(row => ({ ...row, sourcePath: row.relativePath, relativePath: '' }));
  add('file snapshots retain stable source identity discover', snapshot, { 'tasks.0.taskId': 'maas:stable/0',
    'tasks.0.projection': { resourceId: 'main', relativePath: '', selector: ['TaskItems', 0, 'default_check'] } });
  add('file snapshots retain stable source identity retry', request('maas', 'retry', snapshot.resources, {
    tasks: invoke(snapshot, sources).tasks, idempotencyKey: 'file-source',
    observations: [{ taskId: 'maas:stable/0', state: 'failed' }]
  }), { selectedTaskIds: ['maas:stable/0'] });
  add('custom name and duplicate occurrences retained', input('discover', document([item({ remark: 'My name' }), item()])),
    { 'tasks.0.title': 'My name', 'tasks.1.taskId': 'maas:stable/1' });
  for (const enabled of [false, true]) add('unknown ' + enabled + ' remains unselected with warning',
    input('discover', document([item(), item({ name: 'Future', entry: 'Future', default_check: enabled, unknown: { keep: 9 } })])),
    { 'tasks.1.title': 'Future', 'tasks.1.isEnabled': enabled, 'tasks.1.isSelected': false, 'tasks.1.retrySafety': 'unknown',
      'diagnostics.maas_unknown_task_preserved': 'warning' });
  for (const [label, doc, globals] of [
    ['local', { TaskItems: [item({ remark: 'local' })], CurrentTasks: [key] }, { ['Instance.stable.TaskItems']: [item({ remark: 'stable' })] }],
    ['stable', {}, { ['Instance.stable.TaskItems']: [item({ remark: 'stable' })], ['Instance.default.TaskItems']: [item({ remark: 'default' })] }],
    ['default', {}, { ['Instance.default.TaskItems']: [item({ remark: 'default' })], TaskItems: [item({ remark: 'global' })] }],
    ['global', {}, { TaskItems: [item({ remark: 'global' })] }],
  ]) add('configuration inheritance ' + label, input('discover', doc, globals), { 'tasks.0.title': label });
  const frozen = invoke(input('discover'), sources).tasks;
  const observe = (lines, extra = {}) => input('observe', document(), {}, { tasks: frozen, logEvents: lines, logComplete: true, ...extra });
  add('ordered task and terminal success', observe(logs(['Starting task: ' + name, 'All tasks have been completed!'])), { 'observations.0.state': 'succeeded' });
  add('official GUI display name and stable id own Chinese task progress',
    observe(logs(['开始任务：' + name, '任务已全部完成！'], 'D isolated/stable')), { 'observations.0.state': 'succeeded' });
  for (const [source, operation] of [['MonitorLog', 'Monitor'], ['Worker', 'MonitorLog']]) {
    const wrong = logs(['Starting task: ' + name, 'All tasks have been completed!']).map(event => ({ ...event,
      text: event.text.replace('[src=Monitor][op=MonitorLog]', '[src=' + source + '][op=' + operation + ']') }));
    add('unbound source and operation ignored ' + source, observe(wrong), { 'observations.0.state': 'unknown' });
  }
  add('other instance ignored', observe(logs(['Starting task: ' + name, 'All tasks have been completed!'], 'foreign')), { 'observations.0.state': 'unknown' });
  add('terminal alone cannot invent progress', observe(logs(['All tasks have been completed!'])), { 'observations.0.state': 'unknown' });
  add('async named failure wins after terminal', observe(logs(['Starting task: ' + name, 'All tasks have been completed!', 'Task failed: ' + name])),
    { 'observations.0.state': 'failed' });
  const continued = document([item({ remark: 'failed' }), item({ remark: 'later' })]);
  const continuedTasks = invoke(input('discover', continued), sources).tasks;
  add('native queue failure summary does not fail the later task', input('observe', continued, {}, {
    tasks: continuedTasks, logComplete: true, logEvents: logs([
      '开始任务：failed', '任务失败：failed', '开始任务：later', '任务运行失败！',
    ], 'one/stable'),
  }), { 'observations.0.state': 'failed', 'observations.1.state': 'unknown' });
  add('unattributed queue failure keeps task outcome unknown',
    observe(logs(['Starting task: ' + name, 'Task execution failed!'])), { 'observations.0.state': 'unknown' });
  const duplicates = document([item(), item()]);
  add('named failure cannot be attributed to either duplicate', input('observe', duplicates, {}, {
    tasks: invoke(input('discover', duplicates), sources).tasks, logComplete: true,
    logEvents: logs(['Starting task: ' + name, 'Starting task: ' + name, 'Task failed: ' + name, 'Task execution failed!']),
  }), { 'observations.0.state': 'unknown', 'observations.1.state': 'unknown' });
  add('drain incomplete does not publish success', observe(logs(['Starting task: ' + name, 'All tasks have been completed!']), { logComplete: false }),
    { 'observations.0.state': 'unknown' });
  add('gap invalidates order proof', observe([...logs(['Starting task: ' + name]), ...logs(['All tasks have been completed!'], 'stable', 3)]),
    { 'observations.0.state': 'unknown' });
  add('retry known failed local task', input('retry', document(), {}, { tasks: frozen, idempotencyKey: 'bounded',
    observations: [{ taskId: 'maas:stable/0', state: 'failed' }] }), { selectedTaskIds: ['maas:stable/0'] });
  for (const continues of [false, true]) {
    const stopped = { ...document([item({ remark: 'first' }), item({ remark: 'pending' })]), ContinueRunningWhenError: continues };
    add('a scoped failed queue only proves pending work when configured to stop ' + continues, input('observe', stopped, {}, {
      tasks: invoke(input('discover', stopped), sources).tasks, logComplete: true,
      logEvents: logs(['Starting task: first', 'Task failed: first', 'Task execution failed!'])
    }), { 'observations.1': { taskId: 'maas:stable/1', state: 'unknown', ...(continues
      ? { reasonCode: 'maas_native_scope_incomplete' } : { reasonCode: 'maas_queue_stopped_before_task', completionKind: 'notExecuted' }) } });
  }
  const repeated = document([item({ repeat_count: 3 })]), repeatedTasks = invoke(input('discover', repeated), sources).tasks;
  add('repeated task carries a stable execution identity for Host admission', input('discover', repeated), {
    'tasks.0.executionTaskId': 'maas:stable/0', 'tasks.0.repetitionLimit': 3,
    'tasks.0.projection.repetitionSelector': ['TaskItems', 0, 'repeat_count'],
  });
  const trace = (outcomes, pid = 9504) => outcomes.flatMap((outcome, index) =>
    ['Starting', outcome].map((event, part) => ({ sourceId: 'file:1', epoch: 1, sequence: index * 2 + part + 1,
      text: '[2026-11-24 11:47:49.763][INF][Px' + pid + '][Tx4384][Utils/EventDispatcher.hpp][L65]' +
        '[MaaNS::EventDispatcher::notify] !!!OnEventNotify!!! [handle=true] [msg=Tasker.Task.' + event + '] [details=' +
        JSON.stringify({ entry, hash: '37a77cd793c798e9', task_id: 200000001 + index, uuid: '0000000000040706' }) + '] ' })));
  const repeatObservation = (outcomes, pid = 9504, completed = 0) => input('observe', repeated, {}, {
    tasks: repeatedTasks, upstreamProcessId: 9504, logComplete: true,
    ...(completed ? { repetitionOffsets: [{ taskId: repeatedTasks[0].taskId, completedRepetitions: completed }] } : {}),
    logEvents: [...logs([...outcomes.map(() => 'Starting task: ' + name), ...(outcomes.includes('Failed')
      ? ['Task failed: ' + name, 'Task execution failed!'] : ['All tasks have been completed!'])]), ...trace(outcomes, pid)]
  });
  add('native task identities prove exactly one completed repetition', repeatObservation(['Succeeded', 'Failed', 'Failed']),
    { 'observations.0.state': 'failed', 'observations.0.completedRepetitions': 1 });
  add('native remaining repetitions account for the bound prior offset', repeatObservation(['Succeeded', 'Succeeded'], 9504, 1),
    { 'observations.0.state': 'succeeded', 'observations.0.completedRepetitions': 3 });
  add('a different native process cannot authorize replay', repeatObservation(['Succeeded', 'Failed', 'Failed'], 2632),
    { 'observations.0': { taskId: repeatedTasks[0].taskId, state: 'failed', reasonCode: 'maas_named_or_queue_failure' } });
  for (const completed of [0, 2, 3]) add('retry finite repeated task completed ' + completed,
    input('retry', repeated, {}, { tasks: repeatedTasks, idempotencyKey: 'repeat',
      observations: [{ taskId: 'maas:stable/0', state: 'failed', completedRepetitions: completed }] }),
    { selectedTaskIds: completed < 3 ? ['maas:stable/0'] : [] });
  const disabled = document([item({ default_check: false })]);
  add('retry does not enable disabled task', input('retry', disabled, {}, { tasks: invoke(input('discover', disabled), sources).tasks,
    idempotencyKey: 'disabled', observations: [{ taskId: 'maas:stable/0', state: 'failed' }] }), { selectedTaskIds: [] });
  for (const [purpose, before, after, revision] of [['editPrepare', null, 'True', 7], ['editCommit', 'True', 'False', 8]]) {
    const settings = { DefaultConfig: 'Default', ordinary: 'preserve', ...(before === null ? {} : { NoAutoStart: before }) };
    const binding = { ...resource('settings', settings, 'appsettings.json'), revision };
    const edit = input('configuration', document(), {}, { purpose });
    edit.resources[2] = binding;
    add('editor hook ' + purpose, edit, { configPatches: [{
      format: 'nexus.config.patch', version: 1, operationId: edit.operationId, resourceId: 'settings',
      expectedRevision: revision, sourceSha256: binding.sha256,
      edits: [{ selector: ['NoAutoStart'], expected: before, ...(before === null ? { expectedExists: false } : {}), value: after }]
    }] });
  }
  const edit = input('configuration'); edit.configurationIntents = [intent(edit, [{ selector: ['TaskItems', 0, 'default_check'], expected: true, value: false }])];
  add('local selection edit is exact CAS patch', edit, { configPatches: edit.configurationIntents });
  add('stale user field refuses edit', { ...edit, configurationIntents: [intent(edit, [{ selector: ['TaskItems', 0, 'default_check'], expected: false, value: false }])] }, {}, 'edit_conflict');
  const retained = { name: 'retired', entry: 'unknown', default_check: false, progress: { counter: 9 },
    option: [{ name: 'unknown', data: { untouched: 'yes' } }] };
  const inherited = document([item(), retained]);
  const overlay = input('configuration', {}, inherited);
  add('materialization binds absent task list', overlay, {
    configPatches: [intent(overlay, [
      { selector: ['TaskItems'], expected: null, expectedExists: false, value: inherited.TaskItems },
      { selector: ['CurrentTasks'], expected: null, expectedExists: false, value: [key, 'retired<|||>unknown'] }
    ])]
  });
  add('explicit null queue does not read another layer', input('configuration', { TaskItems: null }, inherited), {}, 'maas_task_items_invalid');
  add('explicit empty queue does not revive default tasks', input('discover', { TaskItems: [], KeepEmptyTaskQueue: true }),
    { tasks: [] });
  add('saved empty queue defaults to keeping empty', input('discover', { TaskItems: [] }), { tasks: [] });
  add('inherited empty queue defaults to keeping empty', input('discover', {}, { 'Instance.stable.TaskItems': [] }), { tasks: [] });
  add('unsaved queue projects defaults', input('discover', {}), { 'tasks.0.taskId': 'maas:stable/default-0' });
  add('saved empty queue can explicitly restore defaults', input('discover', { TaskItems: [], KeepEmptyTaskQueue: false }),
    { 'tasks.0.taskId': 'maas:stable/default-0' });
  add('deleted tasks do not revive when a matching definition exists',
    input('discover', { TaskItems: [], KeepEmptyTaskQueue: false, DeletedTaskNames: [name] }),
    { tasks: [] });
  add('materialized local tasks need no patch', input('configuration'), { configPatches: [] });
  const defaults = metadata();
  defaults['interface.json'].task.push({ name: '领取邮箱奖励', entry: '邮箱_入口', default_check: false, option: ['Choice'] });
  defaults['interface.json'].option = {
    Choice: { type: 'select', default_case: 'B', cases: [{ name: 'A' }, { name: 'B', option: ['Count'] }] },
    Count: { type: 'input', inputs: [{ name: 'number', default: '12', pipeline_type: 'int' }] }
  };
  add('new task materializes selected option branch', input('configuration'), {
    'configPatches.0.edits.0.value.1.default_check': false,
    'configPatches.0.edits.0.value.1.option': [{ name: 'Choice', index: 1, sub_options: [{ name: 'Count', data: { number: '12' } }] }]
  }, undefined, defaults);
  add('v2 materialization keeps default option values omitted', input('configuration', { ...document(), OptionStorageVersion: 2 }), {
    'configPatches.0.edits.0.value.1.option': [{ name: 'Choice', sub_options: [{ name: 'Count' }] }]
  }, undefined, defaults);
  const checkbox = metadata();
  checkbox['interface.json'].task[0].option = ['Features'];
  checkbox['interface.json'].option = {
    Features: { type: 'checkbox', default_case: ['On'], cases: [{ name: 'On', option: ['Count'] }] },
    Count: { type: 'input', inputs: [{ name: 'number', default: '12', pipeline_type: 'int' }] }
  };
  const selected = [{ name: 'Features', sub_options: [{ name: 'Count' }] }];
  const checkboxEdit = input('configuration', { ...document([item({ option: selected })]), OptionStorageVersion: 2 });
  checkboxEdit.configurationIntents = [intent(checkboxEdit, [{ selector: ['TaskItems', 0, 'option'], expected: selected,
    value: [{ name: 'Features', sub_options: [{ name: 'Count', data: { number: '42' } }] }] }])];
  add('v2 edits a child reachable from singular checkbox defaults', checkboxEdit,
    { configPatches: checkboxEdit.configurationIntents }, undefined, checkbox);
  const v2 = { ...inherited, OptionStorageVersion: 2, DeletedTaskNames: ['retired default'],
    MissingTaskSessions: { retired: 'original-session' }, KeepEmptyTaskQueue: false, FutureField: { keep: false } };
  const inheritV2 = input('configuration', {}, v2);
  add('v2 materialization preserves inherited queue state and unknown task fields', inheritV2, {
    configPatches: [intent(inheritV2, Object.entries({
      TaskItems: v2.TaskItems, CurrentTasks: [key, 'retired<|||>unknown'], DeletedTaskNames: v2.DeletedTaskNames,
      MissingTaskSessions: v2.MissingTaskSessions, KeepEmptyTaskQueue: false, OptionStorageVersion: 2,
    }).map(([key, value]) => ({ selector: [key], expected: null, expectedExists: false, value })))]
  });
  const catalogue = metadata(), pi = catalogue['interface.json'], towerEntry = '星塔_入口_agent';
  const loginName = '登录_选择服务器', interactionName = '领取任务奖励_与旅人互动';
  const tower = { name: '自动爬塔', entry: towerEntry };
  const vita = { name: '自动爬塔（维塔）', entry: towerEntry };
  const login = { name: '登录游戏', entry: '登录_登录' };
  const rewards = { name: '领取任务奖励', entry: '任务_入口' };
  pi.controller = [{ name: '安卓端', type: 'Adb' }, ...pi.controller];
  pi.resource = [{ name: '官服' }];
  pi.task = [tower, vita, { ...login, option: [loginName] }, { ...rewards, option: [interactionName] }];
  pi.option = {
    [loginName]: { type: 'select', controller: ['安卓端'], resource: ['官服'], default_case: '官服',
      cases: [{ name: '官服' }, { name: 'B服' }] },
    [interactionName]: { type: 'switch', default_case: 'Yes', cases: [{ name: 'Yes' }, { name: 'No' }] },
  };
  const savedV2 = { ...v2, TaskItems: [
    { ...tower, default_check: true }, { ...vita, default_check: true },
    { ...login, default_check: true, option: [{ name: loginName, future: { keep: 0 } }, ...retained.option] },
    { ...rewards, default_check: true, option: [{ name: interactionName }] }, retained,
    { ...tower, name: '新版爬塔', default_check: true },
  ] };
  add('same-entry towers bind by their complete identities', input('discover', savedV2), {
    'tasks.0.title': tower.name, 'tasks.0.titleLocales.en-US': 'Auto Tower', 'tasks.0.retrySafety': 'safe',
    'tasks.1.title': vita.name, 'tasks.1.titleLocales.en-US': 'Auto Tower (Vita)', 'tasks.1.retrySafety': 'safe',
    'tasks.5.title': '新版爬塔', 'tasks.5.isSelected': false, 'tasks.5.retrySafety': 'unknown',
  }, undefined, catalogue);
  add('v2 already-saved option objects and queue metadata require no patch', input('configuration', savedV2),
    { configPatches: [] }, undefined, catalogue);
  const optionsEdit = input('configuration', savedV2);
  optionsEdit.configurationIntents = [intent(optionsEdit, [
    { selector: ['TaskItems', 2, 'option'], expected: savedV2.TaskItems[2].option,
      value: [{ ...savedV2.TaskItems[2].option[0], selected_case: 'B服', index: 1 }, ...retained.option] },
    { selector: ['TaskItems', 3, 'option'], expected: savedV2.TaskItems[3].option,
      value: [{ name: interactionName, selected_case: 'No' }] },
  ])];
  add('v2 config permits scoped login and interaction changes while preserving other fields', optionsEdit,
    { configPatches: optionsEdit.configurationIntents }, undefined, catalogue);
  const wrongController = input('configuration', { ...savedV2, CurrentControllerName: 'Win32' });
  wrongController.configurationIntents = [intent(wrongController, [optionsEdit.configurationIntents[0].edits[0]])];
  add('login server option stays scoped to Android', wrongController, {}, 'maas_configuration_edit_not_supported', catalogue);
  const tombstone = input('configuration', { CurrentTasks: [key] }, { TaskItems: [] });
  add('history prevents deleted default revival', tombstone,
    { configPatches: [intent(tombstone, [{ selector: ['TaskItems'], expected: null, expectedExists: false, value: [] }])] });
  add('repeat limit rejected at boundary', input('discover', document([item({ repeat_count: 0 })])), {}, 'repeat_count_finite_required');
  add('wrong project rejected', input('discover'), {}, 'project_unbound', { 'interface.json': { ...sources['interface.json'], name: 'Foreign' } });
  add('missing interface rejected', input('discover'), {}, 'ambiguous_or_missing', {});
  return rows;
}
