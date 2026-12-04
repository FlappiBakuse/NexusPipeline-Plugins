'use strict';

function strictConfigurationJson(text, prefix) {
  if (typeof prefix !== 'string' || !/^[a-z][a-z0-9-]{0,79}$/.test(prefix)) throw new Error('adapter_json_prefix_invalid');
  if (typeof text !== 'string' || text.length > 262144) throw new Error(prefix + '_configuration_size_invalid');
  const result = JSON.parse(text);
  if (!result || typeof result !== 'object' || Array.isArray(result)) throw new Error(prefix + '_configuration_unknown');
  return result;
}
