import { button, field, type Panel } from '../../../frontend-ui/src/elements.js';
import { fieldHelp } from '../../../frontend-ui/src/elements.js';
import type { MaaProfile } from './ports.js';
import { bindLocale } from '../../../frontend-ui/src/localize.js';

export function readRuntime(value: unknown): Pick<MaaProfile, 'nativeDirectory' | 'runtimeInputs'> {
  const runtime = value as { NativeDirectory?: string; Executables?: Record<string, string>; Directories?: string[] } | undefined;
  return { nativeDirectory: runtime?.NativeDirectory ?? '', runtimeInputs: runtime ? {
    executables: Object.entries(runtime.Executables ?? {}).map(([program, path]) => ({ program, path })),
    directories: runtime.Directories ?? []
  } : null };
}

export function runtimeSelection(profile: MaaProfile): Record<string, unknown> | undefined {
  const inputs = profile.runtimeInputs;
  if (!profile.nativeDirectory && !inputs?.executables.length && !inputs?.directories.length) return undefined;
  const failure = runtimeError(profile);
  if (failure) throw Error(failure.message);
  return { NativeDirectory: profile.nativeDirectory || null,
    Executables: Object.fromEntries((inputs?.executables ?? []).map(item => [item.program, item.path])),
    Directories: [...(inputs?.directories ?? [])] };
}

type RuntimeError = { field?: 'program' | 'path' | 'directory' | 'native'; index?: number; message: string };

function validRelativePath(path: string): boolean {
  return !!path.trim() && path.length <= 1024 && !/[\\:\p{Cc}]/u.test(path) &&
    path.split('/').every(part => !!part && part !== '.' && part !== '..' && !/[ .]$/.test(part));
}

function runtimeError(profile: MaaProfile): RuntimeError | undefined {
  const { runtimeInputs: inputs, nativeDirectory } = profile;
  if (nativeDirectory && !validRelativePath(nativeDirectory))
    return { field: 'native', message: '请填写有效的原生 DLL 相对目录' };
  const executables: Record<string, string> = Object.create(null);
  if ((inputs?.executables.length ?? 0) > 32 || (inputs?.directories.length ?? 0) > 32)
    return { message: '运行程序和附加目录分别最多 32 项' };
  for (const [index, item] of (inputs?.executables ?? []).entries()) {
    if (!item.program.trim() || item.program.length > 4096 || /\p{Cc}/u.test(item.program) || Object.hasOwn(executables, item.program))
      return { field: 'program', index, message: '请填写有效且不重复的程序名称' };
    if (!validRelativePath(item.path))
      return { field: 'path', index, message: '请填写有效的程序或解释器相对路径' };
    executables[item.program] = item.path;
  }
  const directories = new Set<string>();
  for (const [index, path] of (inputs?.directories ?? []).entries()) {
    const key = path.toUpperCase();
    if (!validRelativePath(path) || directories.has(key))
      return { field: 'directory', index, message: '请填写有效且不重复的附加运行目录相对路径' };
    directories.add(key);
  }
}

export function drawRuntime(panel: Panel, parent: HTMLElement, profile: MaaProfile,
  native: HTMLElement, changed: (redraw?: boolean) => void): () => void {
  const section = document.createElement('details');
  section.className = 'maa-runtime-inputs';
  const summary = document.createElement('summary');
  bindLocale(panel.t, panel.signal, summary, 'textContent', () => { summary.textContent = panel.t('项目运行文件'); });
  section.append(summary);
  parent.append(section);
  const inputs = profile.runtimeInputs ??= { executables: [], directories: [] };
  const programs: HTMLElement[] = [], paths: HTMLElement[] = [], directories: HTMLElement[] = [];
  const clearNames = () => programs.forEach(control => control.removeAttribute('aria-invalid'));
  const clearDirectories = () => directories.forEach(control => control.removeAttribute('aria-invalid'));
  section.open = inputs.executables.length > 0 || inputs.directories.length > 0;
  inputs.executables.forEach((item, index) => {
    const row = document.createElement('div');
    row.className = 'maa-runtime-program';
    section.append(row);
    programs.push(field(panel, row, '项目程序名称', item.program, value => { item.program = value; clearNames(); changed(); }, 'text'));
    const input = field(panel, row, '程序或解释器相对路径', item.path, value => {
      item.path = value;
      input.removeAttribute('aria-invalid');
      changed();
    }, 'text');
    paths.push(input);
    fieldHelp(panel, input, '路径相对于所选脚本目录；保存不会启动程序或安装依赖。', panel.signal);
    button(panel, row, '移除程序', () => { inputs.executables.splice(index, 1); changed(true); }, panel.signal);
  });
  button(panel, section, '添加运行程序', () => {
    if (inputs.executables.length >= 32) throw Error('运行程序和附加目录分别最多 32 项');
    inputs.executables.push({ program: '', path: '' }); changed(true);
  }, panel.signal);
  inputs.directories.forEach((directory, index) => {
    const row = document.createElement('div');
    row.className = 'maa-runtime-directory';
    section.append(row);
    const input = field(panel, row, '附加运行目录', directory, value => {
      inputs.directories[index] = value; clearDirectories(); changed();
    }, 'text');
    directories.push(input);
    fieldHelp(panel, input, '路径相对于所选脚本目录；保存不会启动程序或安装依赖。', panel.signal);
    button(panel, row, '移除目录', () => { inputs.directories.splice(index, 1); changed(true); }, panel.signal);
  });
  button(panel, section, '添加运行目录', () => {
    if (inputs.directories.length >= 32) throw Error('运行程序和附加目录分别最多 32 项');
    inputs.directories.push(''); changed(true);
  }, panel.signal);
  const controls = { program: programs, path: paths, directory: directories };
  return () => {
    const failure = runtimeError(profile);
    if (!failure) return;
    const { field, index } = failure;
    const control = field === 'native' ? native : field && index !== undefined ? controls[field][index] : undefined;
    if (control) {
      if (field !== 'native') section.open = true;
      control.setAttribute('aria-invalid', 'true');
      control.focus();
    }
    throw Error(failure.message);
  };
}
