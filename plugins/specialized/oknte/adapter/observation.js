'use strict';

function oknteSet(state, id, outcome, reasonCode, completionKind) {
  if (state.results[id]?.state === 'failed') return;
  state.results[id] = { state: outcome, reasonCode, completionKind };
}

function oknteAdvance(state) {
  if (state.current && !state.broken && !state.results[state.current])
    oknteSet(state, state.current, 'succeeded', 'oknte_native_returned_none', 'inapplicable');
  state.current = null;
}

function oknteRoutineLine(state, selected, log) {
  if (log.owner === 'DailyRoutineTask' && log.level === 'INFO' && log.message === '开始执行日常任务') {
    if (state.started) state.broken = true;
    state.started = true; state.active = true; state.ended = false; state.cursor = 0; state.current = null; return;
  }
  if (!state.active) {
    const late = log.owner === 'DailyRoutineTask' && log.level === 'INFO' && /^任务失败: (.+)$/.exec(log.message);
    const row = late && selected.find(item => item.title === late[1] && state.visited.includes(item.id));
    if (row) oknteSet(state, row.id, 'failed', 'oknte_late_formal_failure', 'completed');
    return;
  }
  if (log.owner === 'DailyRoutineTask' && log.level === 'INFO') {
    const begin = /^开始任务: (.+)$/.exec(log.message), skip = /^任务不支持当前语言[,，] ?跳过: ([a-z_]+)$/.exec(log.message);
    if (begin || skip) {
      oknteAdvance(state);
      const row = selected[state.cursor];
      if (!row || begin && row.title !== begin[1] || skip && row.id !== skip[1]) { state.broken = true; return; }
      state.cursor++; if (!state.visited.includes(row.id)) state.visited.push(row.id);
      if (skip) oknteSet(state, row.id, 'succeeded', 'oknte_language_unsupported', 'inapplicable');
      else state.current = row.id;
      return;
    }
    const terminal = /^任务(失败|完成): (.+)$/.exec(log.message);
    if (terminal) {
      const row = selected.find(item => item.title === terminal[2] && (item.id === state.current || terminal[1] === '失败' && state.visited.includes(item.id)));
      if (row) oknteSet(state, row.id, terminal[1] === '失败' ? 'failed' : 'succeeded', 'oknte_formal_item_' + (terminal[1] === '失败' ? 'failed' : 'completed'), 'completed');
      else state.broken = true;
      if (row?.id === state.current) state.current = null;
      return;
    }
    if (log.message === '结束执行日常任务') { oknteAdvance(state); state.active = false; state.ended = true; }
  }
  if (log.level !== 'ERROR') return;
  const current = selected.find(item => item.id === state.current);
  if (current && log.owner === 'DailyRoutineTask' && (log.message === '任务运行失败: ' + current.title || log.message.startsWith('任务运行失败: ' + current.title + ' ')))
    oknteSet(state, current.id, 'failed', 'oknte_item_exception', 'completed');
  if (log.owner === 'DailyRoutineTask' && /^DailyRoutineTask error(?: |$)/.test(log.message) ||
      log.owner === 'TaskExecutor' && /^日常任务 exception stopped(?: |$)/.test(log.message)) {
    if (current) oknteSet(state, current.id, 'failed', 'oknte_routine_aborted_in_item', 'completed');
    state.aborted = true; state.active = false;
    state.notExecuted = selected.filter(item => !state.visited.includes(item.id)).map(item => item.id);
  }
}

function oknteObserve(input, config, tasks) {
  const chosen = selectedObservationTasks({ selectedTaskIds: input.selectedTaskIds ?? undefined }, tasks, 'oknte');
  const selected = config.rows.filter(row => row.known && row.enabled && chosen.some(task => task.taskId === 'oknte:' + row.id));
  const binding = observationBinding(input, selected.map(row => row.id));
  const state = fileObservations(input, 'oknte',
    () => ({ binding, epoch: null, sequence: 0, active: false, started: false, ended: false, aborted: false,
      cursor: 0, current: null, broken: false, visited: [], results: {}, notExecuted: [] }),
    saved => protocolObject(saved.results) && Array.isArray(saved.visited) && Array.isArray(saved.notExecuted) &&
      saved.visited.length <= 8 && saved.notExecuted.length <= 8,
    (previous, fresh) => {
      const { started, ended, aborted, visited, notExecuted } = previous, finished = ended || aborted;
      return { ...fresh, broken: started && !finished,
        results: retainObservations(previous.results, item => item.state === 'failed' || finished && item.state === 'succeeded'),
        ...(finished ? { started, ended, aborted, visited, notExecuted } : {}) };
    },
    (state, event) => {
      const log = okScriptLog(event.text);
      if (log?.thread === 'TaskExecutor') oknteRoutineLine(state, selected, log);
    });
  const complete = input.logComplete === true && (state.ended || state.aborted) && !state.broken;
  return observationResponse(tasks.map(task => {
    const id = task.taskId.slice(6), skipped = state.notExecuted.includes(id);
    return observationResult(task.taskId, state.results[id], complete,
      skipped ? 'oknte_aborted_before_item' : 'oknte_item_scope_incomplete', skipped ? 'notExecuted' : undefined);
  }), state);
}
