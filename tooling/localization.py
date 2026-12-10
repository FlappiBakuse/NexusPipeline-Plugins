"""Project package metadata and adapter titles from one handwritten locale source."""
import json
import re
from pathlib import PurePosixPath
from source_snapshot import sha

LOCALE = re.compile(r'^[a-z]{2,3}(?:-[A-Z][a-z]{3})?(?:-[A-Z]{2}|-[0-9]{3})?$')


def locale_error(reason, alternative):
    return ValueError(
        f"{reason}\n"
        f"  原因: {reason}\n"
        "  禁止绕过: locale.ts 是词条的唯一事实源，禁止手改生成的 i18n JSON 或包内 manifest。\n"
        f"  替代方案: {alternative}\n"
        "  复验命令: python -B tooling/build_plugins_batch.py --sdk-receipt \"$sdkReceipt\" "
        "--output \"$buildRoot\" --extension \"$extensionId\""
    )

def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise locale_error(f"Duplicate localization key: {key}",
                               "删除重复键，每个 locale 的 manifest、tasks 和 diagnostics 各键只声明一次。")
        result[key] = value
    return result

def read_locales(plugin, manifest):
    declaration = manifest.get('localization')
    if declaration is None:
        return {}, []
    if set(declaration) != {'defaultLocale', 'locales'} or not isinstance(declaration['locales'], dict) or not 1 <= len(declaration['locales']) <= 16:
        raise locale_error("Localization declaration invalid",
                           "在 extension.json 声明 defaultLocale 和 1 至 16 个 locales。")
    path = plugin / 'locale.ts'
    if path.is_symlink() or path.is_junction() or plugin.is_symlink() or plugin.is_junction():
        raise locale_error("Linked localization source",
                           "把 locale.ts 放在插件目录内并使用普通文件。")
    try:
        data = path.read_bytes()
    except OSError as error:
        error.add_note(str(locale_error(str(error), "检查插件源码目录中是否存在可读的 locale.ts。")))
        raise
    if len(data) > 1048576:
        raise locale_error("Localization source exceeds package bound",
                           "将 locale.ts 控制在 1 MiB 内，精简重复词条。")
    try:
        text = data.decode('utf-8')
    except UnicodeDecodeError as error:
        error.add_note(str(locale_error(str(error), "将 locale.ts 保存为 UTF-8。")))
        raise
    match = re.fullmatch(r'export const locales = (\{.*\}) as const;\s*', text, re.DOTALL)
    if match is None:
        raise locale_error("Localization source must export a literal locales dictionary",
                           "在 locale.ts 中使用 export const locales = {…} as const; 和 JSON 对象字面量。")
    try:
        dictionaries = json.loads(match[1], object_pairs_hook=unique)
    except json.JSONDecodeError as error:
        error.add_note(str(locale_error(str(error), "将 locale.ts 的对象修复为有效的 JSON 字面量。")))
        raise
    if not isinstance(dictionaries, dict) or dictionaries.keys() != declaration['locales'].keys():
        raise locale_error("Localization source differs from declared locales",
                           "使 locale.ts 的语言键与 extension.json 的 locales 一一对应。")
    dictionaries = {locale: dictionaries[locale] for locale in declaration['locales']}
    records = [{'path': 'locale.ts', 'sha256': sha(data)}]
    for locale, name in declaration['locales'].items():
        relative = PurePosixPath(name)
        if not LOCALE.fullmatch(locale) or relative.parts != ('i18n', locale + '.json'):
            raise locale_error("Localization must use its declared portable locale path",
                               "将 extension.json 的路径声明为 i18n/<语言标签>.json。")
        value = dictionaries[locale]
        if not isinstance(value, dict) or len(locale_bytes(value)) > 262144:
            raise locale_error("Localization document exceeds package bound",
                               "将每种语言投影后的 JSON 控制在 256 KiB 内。")
        if set(value) != {'manifest', 'tasks', 'diagnostics'} or set(value['manifest']) != {'displayName', 'gameName', 'summary'}:
            raise locale_error("Localization groups invalid",
                               "在每种语言中声明 manifest、tasks、diagnostics，并补齐显示名、游戏名和摘要字段。")
        for key, maximum in (('displayName', 120), ('gameName', 120), ('summary', 1024)):
            text = value['manifest'][key]
            if not isinstance(text, str) or len(text) > maximum or key == 'displayName' and not text.strip():
                raise locale_error("Localization metadata invalid",
                                   "修正当前语言的元数据。显示名不能为空，显示名、游戏名和摘要分别最多 120、120、1024 字符。")
        if not isinstance(value['tasks'], dict) or len(value['tasks']) > 4096 or not isinstance(value['diagnostics'], dict):
            raise locale_error("Localization dictionary invalid",
                               "使用对象字典，单个语言的 tasks 最多 4096 条。")
        for key, task in value['tasks'].items():
            if not key or len(key) > 120 or not isinstance(task, dict) or set(task) != {'title'} or not isinstance(task['title'], str) or not 1 <= len(task['title']) <= 256:
                raise locale_error("Localized task title invalid",
                                   "使用非空任务键和单个 title 字段，键最多 120 字符、标题 1 至 256 字符。")
        if any(not isinstance(code, str) or not isinstance(text, str) or not text or len(text) > 2048 for code, text in value['diagnostics'].items()):
            raise locale_error("Localized diagnostic invalid",
                               "将诊断文本写成非空字符串，每条最多 2048 字符。")
        dictionaries[locale] = value
    fallback = dictionaries.get(declaration['defaultLocale'])
    if fallback is None or any(manifest.get(key) != text for key, text in fallback['manifest'].items()):
        raise locale_error("Default manifest differs from its locale source",
                           "以 locale.ts 的默认语言词条为准，同步 extension.json 顶层 displayName、gameName 和 summary。")
    return dictionaries, records

def project_metadata(plugin, manifest, *, dictionaries=None):
    if dictionaries is None:
        dictionaries, _ = read_locales(plugin, manifest)
    if not dictionaries:
        return manifest
    metadata = {'defaultLocale': manifest['localization']['defaultLocale'],
        **dictionaries[manifest['localization']['defaultLocale']]['manifest'],
        'tags': manifest.get('tags', []), 'locales': {locale: value['manifest'] for locale, value in dictionaries.items()}}
    if manifest.get('author'):
        metadata['author'] = manifest['author']
    return {**manifest, 'metadata': metadata}

def adapter_titles(plugin, manifest):
    dictionaries, records = read_locales(plugin, manifest)
    if not dictionaries:
        return b'', records
    fallback = dictionaries[manifest['localization']['defaultLocale']]['tasks']
    titles = {}
    for key, task in fallback.items():
        values = {locale: value['tasks'][key]['title'] for locale, value in dictionaries.items() if key in value['tasks']}
        titles[key] = values
        titles.setdefault(task['title'], values)
    payload = json.dumps(titles, ensure_ascii=False, separators=(',', ':'))
    code = 'const nexusTaskLocales = (() => { const titles = ' + payload + '; return id => Object.prototype.hasOwnProperty.call(titles, id) ? { ...titles[id] } : undefined; })();\n'
    code += 'const nexusTitleEquals = (first, second) => { const a = first || {}, b = second || {}; return Object.keys(a).length === Object.keys(b).length && Object.keys(a).every(key => a[key] === b[key]); };\n'
    return code.encode('utf-8'), records


def locale_bytes(value):
    return (json.dumps(value, ensure_ascii=False, indent=2) + '\n').encode('utf-8')


def locale_members(plugin, manifest, *, dictionaries=None):
    if dictionaries is None:
        dictionaries, _ = read_locales(plugin, manifest)
    return {manifest['localization']['locales'][locale]: locale_bytes(value)
            for locale, value in dictionaries.items()}


def write_locales(plugin, manifest, output):
    records = []
    for name, data in locale_members(plugin, manifest).items():
        target = output / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
        records.append({'member': name, 'path': str(target), 'sha256': sha(data)})
    return records
