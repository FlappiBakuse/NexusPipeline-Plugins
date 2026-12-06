import type { CheckInRun, CheckInState, CheckInTask } from './ports.js';

interface Outcome {
  label: string;
  tone: 'neutral' | 'success' | 'info' | 'danger' | 'warning';
  mark: string;
}

const runStatuses: Record<string, Outcome> = {
  success: { label: '全部成功', tone: 'success', mark: '✓' },
  partial: { label: '部分成功', tone: 'warning', mark: '!' },
  failed: { label: '全部失败', tone: 'danger', mark: '✕' },
  running: { label: '运行中', tone: 'info', mark: '•' },
  cancelled: { label: '已取消', tone: 'neutral', mark: '⊘' },
  interrupted: { label: '程序关闭时中断', tone: 'warning', mark: 'Ⅱ' },
  unknown: { label: '结果待确认', tone: 'warning', mark: '?' },
  idle: { label: '尚未运行', tone: 'neutral', mark: '–' }
};

export function runOutcome(status: string): Outcome {
  return runStatuses[status] ?? runStatuses.unknown!;
}

export function gameNames(state: CheckInState, platformId: string, gameCode: string): [string, string] {
  const platform = state.platforms.find(({ id }) => id === platformId);
  return [platform?.name || platformId, platform?.games.find(({ id }) => id === gameCode)?.name || gameCode];
}

export function gameOutcome(result: CheckInRun['results'][number]): Outcome {
  if (result.code === 'running' || result.code === 'pending')
    return { label: result.code === 'pending' ? '等待签到' : '运行中', tone: 'info', mark: '•' };
  if (result.success) return { label: result.message, tone: 'success', mark: '✓' };
  const uncertain = result.effectState === 'unknown' || result.code === 'cancelled' || result.code === 'not_executed';
  return { label: result.message, tone: uncertain ? 'warning' : 'danger', mark: uncertain ? '!' : '✕' };
}

export function recentRuns(task: CheckInTask): readonly CheckInRun[] {
  return (task.runs?.length ? task.runs : task.recentRun ? [task.recentRun] : []).slice(0, 3);
}

export function runTime(value: string, locale: string, shortToday: boolean): string {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  const clock: Intl.DateTimeFormatOptions = { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' };
  if (shortToday && date.toDateString() === new Date().toDateString())
    return new Intl.DateTimeFormat(locale, clock).format(date);
  const format = new Intl.DateTimeFormat(locale, { ...clock, month: '2-digit', day: '2-digit' });
  if (!locale.toLowerCase().startsWith('zh')) return format.format(date);
  const parts = Object.fromEntries(format.formatToParts(date).map(({ type, value }) => [type, value]));
  return `${parts.month}-${parts.day} ${parts.hour}:${parts.minute}`;
}
