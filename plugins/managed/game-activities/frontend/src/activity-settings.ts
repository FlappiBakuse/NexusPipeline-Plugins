import { bindLocale } from '../../../frontend-ui/src/localize.js';
import { fieldHelp } from '../../../frontend-ui/src/elements.js';
import type { Panel } from '../../../frontend-ui/src/elements.js';
import type { UiElement } from '@nexuspipeline/extension-sdk';
import { button } from '../../../frontend-ui/src/elements.js';
import { createModal } from '../../../frontend-ui/src/elements.js';
import type { ActivityFeed, ActivityState } from './ports.js';
import { activityGames, gameName } from './messages.js';
import { rebaseSettings, type SettingsWrites } from '../../../frontend-ui/src/settings-writes.js';
import { surfaceToast } from '../../../frontend-ui/src/draft-presentation.js';

const readSettings = (value: ActivityState) => ({ selectedFeedIds: [...value.selectedFeedIds],
  gameOrder: [...(value.gameOrder || [])], progressions: { ...value.progressions }, rotationSeconds: value.rotationSeconds });
type Settings = ReturnType<typeof readSettings>;
export type ActivitySettingsDraft = { baseline: Settings; draft: Settings; rotationSeconds: number | null };

export function openActivitySettings(
  panel: Panel,
  state: ActivityState,
  locale: string,
  writer: SettingsWrites<ActivityState>,
  update: (state: ActivityState) => void,
  onClose: () => void,
  restored: ActivitySettingsDraft | undefined,
  visible: boolean
) {
  const modal = createModal(panel, '活动设置', true, onClose, undefined, visible);
  modal.body.className = 'activity-settings';
  let saving = false;
  const baseline = restored?.baseline ?? readSettings(state);
  const draft = restored?.draft ?? readSettings(state);
  const heading = document.createElement('h3');
  bindLocale(panel.t, modal.signal, heading, 'textContent', () => {
    heading.textContent = panel.t('游戏订阅');
  });
  modal.body.append(heading);
  const list = document.createElement('nexus-sortable-list') as UiElement<'nexus-sortable-list'>;
  list.className = 'activity-game-list';
  list.dataset.surface = 'raised';
  modal.body.append(list);
  const known = [...activityGames.map((item) => item[0] as string), ...state.feeds.map((item) => item.game)];
  const order = [...new Set([...(draft.gameOrder ?? []), ...known])];
  list.ids = order;
  const rows = new Map<string, HTMLElement>();
  for (const game of order) {
    const row = document.createElement('div');
    row.className = 'activity-game-row';
    row.dataset.itemId = game;
    rows.set(game, row);
    list.append(row);
    const handle = document.createElement('nexus-drag-handle') as UiElement<'nexus-drag-handle'>;
    handle.itemId = game;
    bindLocale(panel.t, modal.signal, handle, 'label', () => {
      handle.label = panel.t('调整') + gameName(game, panel.t) + panel.t('的顺序');
    });
    row.append(handle);
    fieldHelp(panel, handle, '所有游戏均可排序，未订阅游戏也可调整；聚焦把手后可用上下方向键排序，保存后生效。', modal.signal);
    const title = document.createElement('strong');
    bindLocale(panel.t, modal.signal, title, 'textContent', () => {
      title.textContent = gameName(game, panel.t);
    });
    row.append(title);
    const feeds = state.feeds.filter((item) => item.game === game);
    let selected: ActivityFeed | undefined =
      feeds.find((item) => draft.selectedFeedIds.includes(item.id)) ??
      feeds.find((item) => item.progressionId === draft.progressions[game]) ?? feeds[0];
    const options = state.progressionOptions?.[game] ?? [];
    const enabled = document.createElement('nexus-switch') as UiElement<'nexus-switch'>;
    enabled.value = !!selected && draft.selectedFeedIds.includes(selected.id);
    enabled.disabled = !selected;
    bindLocale(panel.t, modal.signal, enabled, 'aria-label', () => {
      enabled.setAttribute('aria-label', gameName(game, panel.t));
    });
    const select = document.createElement('nexus-select') as UiElement<'nexus-select'>;
    select.value = draft.progressions[game] ?? selected?.progressionId ?? '';
    select.options = options.map((item) => ({ id: item.value, label: item.label }));
    bindLocale(panel.t, modal.signal, select, 'aria-label', () => {
      select.setAttribute('aria-label', gameName(game, panel.t) + ' ' + panel.t('内容进度'));
    });
    const change = () => {
      draft.selectedFeedIds = draft.selectedFeedIds.filter((id) => !feeds.some((item) => item.id === id));
      if (enabled.value && selected) draft.selectedFeedIds.push(selected.id);
    };
    enabled.addEventListener('nexus-change', change, { signal: modal.signal });
    select.addEventListener(
      'nexus-change',
      (event) => {
        const progression = (event as CustomEvent<{ value: string }>).detail.value;
        draft.progressions[game] = progression;
        selected = feeds.find((item) => item.progressionId === progression);
        change();
      },
      { signal: modal.signal }
    );
    if (options.length > 1) {
      row.append(select);
      fieldHelp(panel, select, '选择该游戏的内容进度；显示语言不会改变区服，保存后生效。', modal.signal);
    }
    row.append(enabled);
  }
  list.addEventListener(
    'nexus-reorder',
    (event) => {
      if (writer.unknown) return;
      const ids = (event as CustomEvent<{ ids: string[] }>).detail.ids;
      if (ids.length !== rows.size || new Set(ids).size !== ids.length || ids.some((id) => !rows.has(id)))
        return;
      list.ids = ids;
      draft.gameOrder = ids;
      for (const id of ids) list.append(rows.get(id)!);
    },
    { signal: modal.signal }
  );
  const label = document.createElement('label');
  label.className = 'activity-frequency';
  const caption = document.createElement('span');
  bindLocale(panel.t, modal.signal, caption, 'textContent', () => {
    caption.textContent = panel.t('轮播频率（秒）');
  });
  label.append(caption);
  const interval = document.createElement('nexus-number-input') as UiElement<'nexus-number-input'>;
  interval.value = restored ? restored.rotationSeconds : draft.rotationSeconds;
  interval.min = -1;
  interval.max = 120;
  interval.setAttribute('aria-required', 'true');
  bindLocale(panel.t, modal.signal, interval, 'aria-label', () => {
    interval.setAttribute('aria-label', panel.t('轮播频率（秒）'));
  });
  label.append(interval);
  modal.body.append(label);
  const selectedFeed = state.feeds.find((item) => state.selectedFeedIds.includes(item.id));
  fieldHelp(panel, interval, () => {
    const rule = panel.t('填写 10–120 秒；-1 关闭自动轮播，保存后生效。');
    if (!selectedFeed?.lastGoodAt) return rule;
    const zone = state.displayZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
    return rule + '\n' +
        panel.t(selectedFeed.cacheState === 'stale' ? '缓存待更新' : '缓存有效') +
        ' · ' +
        panel.t('最近成功') +
        ' ' +
      new Intl.DateTimeFormat(panel.t.locale?.() ?? locale, { dateStyle: 'medium', timeStyle: 'short', timeZone: zone }).format(
        new Date(selectedFeed.lastGoodAt!)
        ) +
        ' (' +
        zone +
        ')';
  }, modal.signal);
  const toast = surfaceToast(modal.footer, panel.t, modal.signal);
  let businessInvalid = false;
  interval.addEventListener('input', () => {
    if (!businessInvalid) return;
    businessInvalid = false;
    interval.removeAttribute('aria-invalid');
  }, { signal: modal.signal });
  interval.addEventListener('nexus-change', () => {
    businessInvalid = false;
  }, { signal: modal.signal });
  function valid(): boolean {
    const seconds = interval.value;
    if (interval.getAttribute('aria-invalid') === 'true' || seconds === null ||
        !Number.isInteger(seconds) || seconds !== -1 && (seconds < 10 || seconds > 120)) {
      if (interval.getAttribute('aria-invalid') !== 'true') {
        businessInvalid = true;
        interval.setAttribute('aria-invalid', 'true');
      }
      toast.show('请输入 10–120 之间的整数，或 -1。', 'danger');
      return false;
    }
    return true;
  }
  button(panel, modal.footer, '取消', () => modal.close('cancel'), modal.signal);
  const save = button(panel, modal.footer, '保存', async () => {
    if (saving || writer.unknown) return;
    if (!valid()) { interval.focus(); return; }
    saving = true; synchronize();
    try {
      const patch = rebaseSettings(readSettings(writer.snapshot), baseline, { ...draft, rotationSeconds: interval.value! });
      const saved = await writer.patch(patch);
      update(saved);
      if (!writer.error && modal.alive()) modal.close('saved');
    } catch (reason) {
      if (modal.alive() && !writer.error)
        toast.show(reason instanceof Error ? reason.message : String(reason), 'danger');
    } finally { saving = false; synchronize(); }
  }, modal.signal) as UiElement<'nexus-button'>;
  save.tone = 'info';
  let submitted = false;
  let lastError = '';
  const synchronize = () => {
    if (!modal.alive()) return;
    list.disabled = saving || writer.unknown; modal.body.inert = saving || writer.unknown;
    save.busy = saving || writer.unknown && writer.busy;
    save.disabled = writer.unknown && !save.busy;
    bindLocale(panel.t, modal.signal, save, 'textContent', () => {
      save.textContent = panel.t(save.busy ? writer.unknown ? '正在确认…' : '正在保存…' : '保存');
    });
    if (writer.error && writer.error !== lastError) toast.show(writer.error, 'danger');
    lastError = writer.error || '';
    if (writer.unknown && saving) submitted = true;
    if (submitted && !saving && !writer.unknown && !writer.error) {
      update(writer.snapshot);
      modal.close('saved');
    }
  };
  const stop = writer.listen(synchronize);
  modal.signal.addEventListener('abort', stop, { once: true });
  void writer.resume(); synchronize();
  modal.element.append(modal.footer);
  return { ...modal, capture: (): ActivitySettingsDraft => ({ baseline, draft, rotationSeconds: interval.value }) };
}
