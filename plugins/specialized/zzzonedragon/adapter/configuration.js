'use strict';

function zzzAllowed(config, resourceId, selector, value) {
  if (!Array.isArray(selector)) return false;
  if (resourceId === 'account:' + config.id) return selector.length === 1 && selector[0] === 'game_path' && typeof value === 'string' && !!value.trim() && value.length <= 4096;
  if (resourceId === 'global') return selector.length === 1 && (selector[0] === 'after_done' && ['无', '关闭游戏'].includes(value) ||
    selector[0] === 'instance_run' && value === '仅运行当前');
  if (resourceId !== config.main.resourceId || !config.modern) return false;
  if (selector.length === 3 && selector[0] === 'app_list' && selector[2] === 'enabled' && typeof value === 'boolean' && selector[1]?.match?.property === 'app_id') {
    const row = config.rows.find(item => item.id === selector[1].match.value);
    return row?.known && (row.id !== 'one_dragon' || value === false);
  }
  if (selector.length === 1 && selector[0] === 'app_list' && Array.isArray(value) && value.length === config.document.app_list?.length) {
    const remaining = config.document.app_list.map(item => JSON.stringify(item));
    for (const item of value) { const index = remaining.indexOf(JSON.stringify(item)); if (index < 0) return false; remaining.splice(index, 1); }
    return true;
  }
  return false;
}

function zzzIntents(input, config) {
  return visitConfigPatches(input, 'zzzonedragon', 3, (patch, resource) =>
    visitConfigEdits(patch, 'zzzonedragon', (selector, value) => zzzAllowed(config, resource.resourceId, selector, value), edit => {
      const previous = resolveConfigSelector(config.documents[resource.resourceId], edit.selector, 'zzzonedragon');
      if (JSON.stringify(previous) !== JSON.stringify(edit.expected)) throw new Error('zzzonedragon_configuration_edit_conflict');
    }, JSON.stringify));
}

function zzzConfiguration(input, config) {
  const diagnostics = [], patches = [], add = (code, resourceId, severity) => diagnostics.push({ code, resourceId, severity });
  if (config.rows.some(row => !row.known && row.enabled)) add('zzzonedragon_unknown_enabled_application_preserved', config.main.resourceId, 'blocking');
  if (config.rows.some(row => row.id === 'one_dragon' && row.enabled)) add('zzzonedragon_recursive_group_application_unsupported', config.main.resourceId, 'blocking');
  if (!config.modern) add('zzzonedragon_legacy_group_read_only', config.main.resourceId, 'warning');
  const global = config.documents.global, account = config.documents['account:' + config.id];
  if (!account || typeof account.game_path !== 'string' || !account.game_path.trim()) add('zzzonedragon_bound_game_path_required', 'account:' + config.id, 'blocking');
  if (!global) add('zzzonedragon_single_instance_global_required', 'global', 'blocking');
  else {
    if (zzzOwn(global, 'instance_list')) {
      const instances = global.instance_list;
      const active = Array.isArray(instances) ? instances.filter(item => item?.active === true) : [];
      if (active.length !== 1 || active[0].idx !== Number(config.id))
        add('zzzonedragon_bound_instance_inactive', 'global', 'blocking');
    }
    const edits = [];
    if ((global.instance_run ?? '全部实例') !== '仅运行当前') {
      add('zzzonedragon_single_current_instance_required', 'global', 'blocking');
      const exists = zzzOwn(global, 'instance_run');
      edits.push({ selector: ['instance_run'], expected: exists ? global.instance_run : null,
        ...(exists ? {} : { expectedExists: false }), value: '仅运行当前' });
    }
    if (!['无', '关闭游戏'].includes(global.after_done ?? '无')) {
      add('zzzonedragon_finish_action_requires_host_policy', 'global', 'blocking');
      if (typeof global.after_done === 'string') edits.push({ selector: ['after_done'], expected: global.after_done, value: '无' });
    }
    const resource = input.resources.find(item => item.resourceId === 'global');
    if (edits.length && Number.isSafeInteger(resource.revision) && resource.revision > 0) patches.push(configPatch(input, resource, edits));
  }
  const intents = zzzIntents(input, config);
  return { diagnostics, configPatches: intents.length ? intents : patches };
}
