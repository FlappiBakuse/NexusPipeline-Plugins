import type { MaaOccurrence, MaaProfile, MaaSchema } from './ports.js';

const privateField = /^(?:__proto__|constructor|prototype|toJSON)$|cookie|token|password|credential|protectedValues|protectedInputs|editorSessionId|secret/iu;
type OptionValue = string | number | boolean | null | OptionValue[] | { fields: [string, OptionValue][] };

function publicOptions(value: Record<string, unknown>, schema?: MaaSchema): [string, OptionValue][] {
  const copy = (item: unknown): OptionValue | undefined => {
    if (Array.isArray(item)) return item.map(value => copy(value) ?? null);
    if (item && typeof item === 'object') {
      if (Object.hasOwn(item, '$maaSecret')) return undefined;
      return { fields: publicOptions(item as Record<string, unknown>) };
    }
    if (item === null || typeof item === 'string' || typeof item === 'number' || typeof item === 'boolean') return item;
  };
  return Object.entries(value).flatMap(([key, item]) => {
    const definition = schema?.options[key];
    if (privateField.test(key) && !(definition && typeof item === 'object' && item && !Array.isArray(item))) return [];
    const protectedNames = new Set((definition?.inputs ?? definition?.hotkeys ?? [])
      .filter(input => input.password).map(input => input.name));
    const ordinary = protectedNames.size && item && typeof item === 'object' && !Array.isArray(item)
      ? Object.fromEntries(Object.entries(item).filter(([name]) => !protectedNames.has(name))) : item;
    const captured = copy(ordinary);
    return captured === undefined ? [] : [[key, captured]];
  });
}

export function ordinaryProfile(profile: MaaProfile, schema?: MaaSchema) {
  const occurrences = (items: MaaOccurrence[]) => items.map(item => ({
    occurrenceId: item.occurrenceId, taskName: item.taskName, sourceTaskId: item.sourceTaskId,
    order: item.order, enabled: item.enabled, repeatCount: item.repeatCount, definitionKnown: item.definitionKnown,
    options: publicOptions(item.options, schema), pipelineOverride: publicOptions(item.pipelineOverride)
  }));
  const binding = profile.sourceBinding;
  const runtime = profile.runtimeInputs;
  const compilation = (profile.sourceSnapshot as { compilation?: { compilationFingerprint?: string } } | undefined)
    ?.compilation?.compilationFingerprint;
  return {
    profileId: profile.profileId, revision: profile.revision, schemaVersion: profile.schemaVersion,
    packageRoot: profile.packageRoot, interfacePath: profile.interfacePath, nativeDirectory: profile.nativeDirectory,
    nativeVersion: profile.nativeVersion, language: profile.language, controller: profile.controller, resource: profile.resource,
    taskOccurrences: occurrences(profile.taskOccurrences),
    pretaskOccurrences: profile.pretaskOccurrences && occurrences(profile.pretaskOccurrences),
    options: publicOptions(profile.options, schema), resourceOptions: publicOptions(profile.resourceOptions, schema),
    controllerOptions: publicOptions(profile.controllerOptions, schema),
    sourceBinding: binding && { sourceKind: binding.sourceKind, sourceInstanceId: binding.sourceInstanceId,
      sourcePath: binding.sourcePath, interfaceRelativePath: binding.interfaceRelativePath },
    sourceSnapshot: compilation && /^[a-f0-9]{64}$/u.test(compilation) ? { compilation: { compilationFingerprint: compilation } } : null,
    runtimeInputs: runtime && { executables: runtime.executables.map(({ program, path }) => ({ program, path })),
      directories: [...runtime.directories] }
  };
}

function preserveReferences(current: Record<string, unknown>, saved: Record<string, unknown>): void {
  for (const [key, value] of Object.entries(saved)) {
    if (!value || typeof value !== 'object' || Array.isArray(value)) continue;
    if (Object.hasOwn(value, '$maaSecret')) {
      current[key] = structuredClone(value);
    } else if (current[key] && typeof current[key] === 'object' && !Array.isArray(current[key])) {
      preserveReferences(current[key] as Record<string, unknown>, value as Record<string, unknown>);
    }
  }
}

export function restoreProfile(snapshot: ReturnType<typeof ordinaryProfile>, saved: MaaProfile): MaaProfile {
  const unpack = (value: OptionValue): unknown => Array.isArray(value) ? value.map(unpack)
    : value && typeof value === 'object' ? fields(value.fields) : value;
  const fields = (entries: [string, OptionValue][]) => Object.fromEntries(entries.map(([key, value]) => [key, unpack(value)]));
  const occurrences = (rows: typeof snapshot.taskOccurrences): MaaOccurrence[] => rows.map(row => ({
    ...row, options: fields(row.options), pipelineOverride: fields(row.pipelineOverride)
  }));
  const profile: MaaProfile = {
    ...snapshot, options: fields(snapshot.options), resourceOptions: fields(snapshot.resourceOptions),
    controllerOptions: fields(snapshot.controllerOptions), taskOccurrences: occurrences(snapshot.taskOccurrences),
    pretaskOccurrences: snapshot.pretaskOccurrences && occurrences(snapshot.pretaskOccurrences)
  };
  const left = profile.sourceBinding, right = saved.sourceBinding;
  if (left?.sourceKind === right?.sourceKind && left?.sourcePath === right?.sourcePath &&
      left?.sourceInstanceId === right?.sourceInstanceId && left?.interfaceRelativePath === right?.interfaceRelativePath) {
    for (const key of ['options', 'resourceOptions', 'controllerOptions'] as const) preserveReferences(profile[key], saved[key]);
    for (const key of ['taskOccurrences', 'pretaskOccurrences'] as const) {
      for (const item of profile[key] ?? []) {
        const original = saved[key]?.find(candidate => candidate.occurrenceId === item.occurrenceId);
        if (original) preserveReferences(item.options, original.options);
      }
    }
  }
  return { ...profile, protectedInputs: saved.protectedInputs };
}
