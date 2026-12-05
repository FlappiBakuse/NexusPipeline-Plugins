import type { FrontendExtensionContext } from '@nexuspipeline/extension-sdk';

export type Translate = ((text: string) => string) & {
  watch?: (listener: () => void, signal: AbortSignal) => void;
  locale?: () => string;
};

export function localize(context: FrontendExtensionContext, english: Readonly<Record<string, string>>): Translate {
  const listeners = new Set<() => void>();
  let stop: (() => void) | undefined;
  const release = () => {
    stop?.(); stop = undefined; listeners.clear();
    context.scope.signal.removeEventListener('abort', release);
  };
  const translate: Translate = text => {
    const error = errorMessages[text];
    if (error) return error[context.locale === 'en-US' ? 1 : 0];
    if (text.startsWith('保存结果待确认：'))
      return (context.locale === 'en-US' ? 'Save outcome unknown: ' : '保存结果待确认：') + text.slice(8);
    const translated = context.translate(text);
    if (translated !== text) return translated;
    return context.locale === 'en-US' ? english[text] ?? text : text;
  };
  translate.locale = () => context.locale;
  translate.watch = (listener, signal) => {
    if (signal.aborted || context.scope.signal.aborted) return;
    if (!listeners.size) context.scope.signal.addEventListener('abort', release, { once: true });
    listeners.add(listener);
    stop ??= context.onLocaleChanged(() => {
      for (const refresh of listeners) refresh();
    });
    signal.addEventListener('abort', () => {
      listeners.delete(listener);
      if (!listeners.size) release();
    }, { once: true });
  };
  return translate;
}

function watchLocale(t: Translate, signal: AbortSignal, apply: () => void): void {
  if (signal.aborted) return;
  apply();
  t.watch?.(apply, signal);
}

const bindings = new WeakMap<object, Map<string, { apply: () => void; signal: AbortSignal }>>();

export function bindLocale(t: Translate, signal: AbortSignal, target: object, key: string, apply: () => void): void {
  if (signal.aborted) return;
  let entries = bindings.get(target);
  if (!entries) { entries = new Map(); bindings.set(target, entries); }
  const previous = entries.get(key);
  if (previous?.signal === signal) {
    previous.apply = apply;
    apply();
    return;
  }
  const entry = { apply, signal };
  entries.set(key, entry);
  watchLocale(t, signal, () => {
    if (entries.get(key) === entry) entry.apply();
  });
  signal.addEventListener('abort', () => {
    if (entries.get(key) === entry) entries.delete(key);
  }, { once: true });
}

export const errorMessages: Readonly<Record<string, readonly [string, string]>> = {
  "activity_feed_identity_invalid": ["活动数据与所选游戏不匹配，请刷新活动。", "Activity data does not match the selected game. Refresh activities."],
  "activity_feed_unknown": ["活动来源已失效，请重新选择游戏。", "The activity feed is unavailable. Select the game again."],
  "activity_settings_revision_required": ["活动设置版本缺失，请重新读取设置。", "The activity settings revision is missing. Reload settings."],
  "activity_state_invalid": ["活动数据无效，请刷新活动。", "Activity data is invalid. Refresh activities."],
  "code_request_throttled": ["验证码请求过于频繁，请稍后重试。", "Verification codes were requested too frequently. Try again later."],
  "maa_editor_controller_unbound": ["Maa 控制器与当前配置不匹配，请重新读取配置。", "The Maa controller does not match this configuration. Reload it."],
  "maa_editor_depth": ["Maa 配置层级过深，无法打开编辑器。", "The Maa configuration is nested too deeply to open."],
  "maa_editor_discovery_invalid": ["Maa 配置发现结果无效，请重新读取。", "The Maa discovery result is invalid. Read it again."],
  "maa_editor_format_unknown": ["Maa 配置格式不受支持，请检查配置来源。", "The Maa configuration format is unsupported. Check its source."],
  "maa_editor_interface_required": ["请先选择 Maa 接口配置。", "Select a Maa interface configuration first."],
  "maa_editor_operation_missing": ["没有可查询的原保存操作。", "There is no original save operation to inspect."],
  "maa_editor_operation_unbound": ["Maa 保存结果与原操作不匹配，请查询原操作。", "The Maa save result does not match the original operation. Inspect that operation."],
  "maa_editor_option_unsupported": ["此 Maa 配置选项类型不受支持。", "This Maa configuration option type is unsupported."],
  "maa_editor_page_changed": ["Maa 配置分页已变化，请重新读取配置。", "The Maa configuration pages changed. Reload the configuration."],
  "maa_editor_page_invalid": ["Maa 配置分页无效，请重新读取配置。", "The Maa configuration page is invalid. Reload the configuration."],
  "maa_editor_preview_expired_or_unbound": ["Maa 配置预览已失效，请重新预览。", "The Maa configuration preview expired or does not match. Preview it again."],
  "maa_editor_preview_invalid": ["Maa 配置预览无效，请重新预览。", "The Maa configuration preview is invalid. Preview it again."],
  "maa_editor_provider_unbound": ["Maa 配置提供方不匹配，请重新打开编辑器。", "The Maa configuration provider does not match. Reopen the editor."],
  "maa_editor_response_invalid": ["Maa 编辑器响应无效，请重新读取配置。", "The Maa editor returned an invalid response. Reload the configuration."],
  "maa_editor_secret_state_invalid": ["Maa 受保护字段状态无效，请重新读取。", "The Maa protected-field state is invalid. Read it again."],
  "maa_editor_source_required": ["请先选择 Maa 配置来源。", "Select a Maa configuration source first."],
  "maa_editor_windows_invalid": ["Maa 窗口列表无效，请刷新窗口列表。", "The Maa window list is invalid. Refresh it."],
  "media_preview_dimensions_invalid": ["预览图片尺寸无效或超过限制。", "The preview image dimensions are invalid or exceed the limit."],
  "media_preview_format_invalid": ["预览图片格式无效。", "The preview image format is invalid."],
  "media_preview_frame_missing": ["预览画面暂不可用，请重新捕获。", "The preview frame is unavailable. Capture it again."],
  "wallpaper_asset_invalid": ["壁纸文件无效，请重新选择图片。", "The wallpaper file is invalid. Select another image."],
  "wallpaper_order_invalid": ["壁纸顺序无效，请刷新壁纸列表。", "The wallpaper order is invalid. Refresh the wallpaper list."],
  "wallpaper_state_invalid": ["壁纸设置无效，请重新读取设置。", "Wallpaper settings are invalid. Reload settings."],
  "PNG 图片无效": ["PNG 图片无效。", "The PNG image is invalid."],
  "图片像素超过预览限制": ["图片像素超过预览限制。", "The image exceeds the preview pixel limit."],
  "图片格式或大小不符合预览限制": ["图片格式或大小不符合预览限制。", "The image format or size exceeds preview limits."],
  "无法读取图片像素": ["无法读取图片像素。", "Could not read the image pixels."],
};
