'use strict';


function march7thRead(input) {
  const resources = configurationResources(input.resources, 'march7th_resource_identity_invalid');
  const main = resources.find(item => item.resourceId === 'main');
  if (!main) throw new Error('march7th_main_resource_required');
  const document = semanticYaml(main, 'march7th');
  if (!protocolObject(document)) throw new Error('march7th_configuration_invalid');
  const get = key => protocolOwn(document, key) ? document[key] : MARCH7TH_DEFAULTS[key];
  const rows = MARCH7TH_TASKS.map(definition => {
    if (typeof get(definition.key) !== 'boolean') throw new Error('march7th_task_switch_invalid:' + definition.key);
    return { ...definition, taskId: 'march7th:' + definition.key, enabled: get(definition.key),
      selected: get(definition.key) && (!definition.parent || get(definition.parent)), known: true };
  });
  for (const key of Object.keys(document).filter(key => key.endsWith('_enable') && !protocolOwn(MARCH7TH_DEFAULTS, key) && !MARCH7TH_NATIVE_SWITCHES.has(key)))
    rows.push({ key, title: key, taskId: 'march7th:' + key, enabled: document[key] === true, selected: false, known: false, role: 'business', parent: null });
  return { main, document, get, rows };
}

function march7thTasks(config) {
  const unknownEnabled = config.rows.some(row => !row.known && row.enabled);
  return config.rows.map(row => ({ taskId: row.taskId, title: row.title, isEnabled: row.enabled, isSelected: row.selected,
    ...(row.known ? { titleLocales: nexusTaskLocales(row.key) } : {}),
    retrySafety: row.known && !unknownEnabled && row.role === 'business' && typeof config.document[row.key] === 'boolean' ? 'safe' : 'unknown',
    workflowRole: row.role, dependencies: row.parent ? ['march7th:' + row.parent] : [],
    retryPrerequisites: row.parent === 'reward_enable' ? ['march7th:reward_enable'] : [],
    ...(row.known && typeof config.document[row.key] === 'boolean' ? {
      projection: taskProjection(config.main, [row.key])
    } : {}) }));
}

function march7thFailurePatterns(config) {
  const template = config.document.notify_template?.InstanceNotCompleted ?? MARCH7TH_DEFAULTS.notify_template.InstanceNotCompleted;
  if (typeof template !== 'string' || template.length > 2048) return [];
  const reasons = ['指定副本未解锁', '未找到指定副本', '传送可能失败', '无法开始挑战'];
  const result = [];
  for (const reason of reasons) {
    let text = '', substitutions = 0;
    for (let i = 0; i < template.length;) {
      if (template.slice(i, i + 2) === '{{') { text += '{'; i += 2; }
      else if (template.slice(i, i + 2) === '}}') { text += '}'; i += 2; }
      else if (template.slice(i, i + 7) === '{error}') { text += reason; substitutions++; i += 7; }
      else if ('{}'.includes(template[i])) return [];
      else text += template[i++];
    }
    const lines = text.split(/\r?\n/).map(line => line.trim()).filter(Boolean);
    if (!substitutions || !lines.length || lines.length > 4) return [];
    result.push({ reason, lines });
  }
  return result;
}
