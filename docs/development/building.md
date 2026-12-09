# SDK、切片与插件包构建

以下命令均在 Plugins 仓库根目录执行，所有尖括号占位符须替换为真实的绝对路径或回执文件。本页维护构建与打包入口，验证范围选择、产品测试与失败处理见[定向验证](validation.md)。

## SDK 输入

Host 仓库的 `contracts/schemas`、公共 .NET/前端 SDK 与 UI 元数据是唯一权威；本仓通过 [import_sdk.py](../../tooling/import_sdk.py) 核验真实 SDK 包并写入 [sdk-source-lock.json](../../contracts/sdk-source-lock.json) 锁定版本、契约指纹、来源快照与包摘要（不在本仓镜像多余的契约文件）。重复导入同一回执时，工具仍完整校验源码清单、SDK 整包与包内指纹，若锁文件编码结果一致则保留原文件不动。

1. 在配套 Host 仓库根生成 SDK 回执（仅编译或打包时可加 `--compile-only`）：

```text
python -B tooling/nexus.py sdk-packages --build-root <Host仓外构建槽> --consumer-root <Plugins根/tests/consumers> --output <仓外SDK根> --cache <仓外共用缓存> --compile-only
```

2. 在 Plugins 仓库根导入本次成功的 SDK 消费者回执：

```text
python -B tooling/import_sdk.py --receipt <HostSDK消费者回执>
```

`--compile-only` 产出真实 SDK 与独立消费者编译结果，`runtimeConsumers` 与 `lifecycle` 如实记为 `NOT_RUN`；仅当本次任务选中了运行边界假设时才追加对应检查。无论哪种模式，锁文件、包内指纹、来源与摘要均由生成器与导入器完整核验。

对于 Maa 原生运行库，原生准备器会核对官方元数据、归档与成员，准备与打包均直接从本次已验证 SHA-256 的归档字节读取成员；已展开 DLL 长度与 SHA-256 一致时直接复用，缺失或损坏的受管成员逐文件替换。

## 插件切片

批量构建复用同一次 SDK 投影和源码冻结，输出按扩展 ID 排序的包回执。省略 `--extension` 会构建全部插件，也可重复传入该参数选择独立切片。默认 `--jobs 2`。

```text
python -B tooling/build_plugins_batch.py --sdk-receipt <同源SDK回执> --output <仓外构建槽> --jobs 2
```

`--maa-archive` 接受与仓内发行锁一致的现有归档。正式候选同时传入固定的 `--git-commit` 和 `--release`，核对官方资产元数据与归档摘要。

需要原生运行库依赖时，统一按 manifest 声明通过以下入口准备（CI、stable/preview 与 Host 打包消费同一回执，完整保留官方资产身份、摘要与成员复核）：

```text
python -B tooling/build_inputs.py --extension <插件ID> --output <仓外根>
```

按插件类型选择切片构建入口：

```text
python -B tooling/build_managed_slice.py --extension custom-wallpaper --sdk-receipt <同一回执> --output <仓外managed根>
python -B tooling/build_specialized_slice.py --extension baah --sdk-receipt <同一回执> --output <仓外specialized根>
```

切片回执分别记录 adapter 语法检查、managed/worker 编译与构建结果；后续步骤直接消费打印出的实际回执路径，编译与包完整性同产品行为测试分开记录。

## 浏览器模块

```text
node tooling/build_frontend.mjs --sdk-root <同源Host根> --work-root <仓外依赖根> --output <仓外bundle根> --extension custom-wallpaper
```

`--extension` 可重复传入；省略则构建所有声明 `frontend` 的托管插件。若共享代码发生变更，在存在旧回执时工具会自动扩大消费者范围，请核对并记录输出的 `selectedExtensions`。该入口一次串联语法检查、类型检查与打包，构建依赖准备在 `work-root` 中。

Fast 插件槽根据上次索引核对现有文件，按本轮声明增量更新，清理已退役插件的受管文件。遇到未知路径或受管文件内容变化时保留现有数据并中止。新索引记录本轮插件集合与 SDK 指纹。

## 插件包

```text
python -B tooling/package_extension.py --build-receipt <切片构建回执> --sdk-receipt <同一SDK回执> --frontend-receipt <bundle根/build-receipt.json> --output <仓外包根>
```

纯数据专项与无前端模块的 `emulator-support` 省略 `--frontend-receipt`；MaaFramework 直驱在需要交付原生包时另传入与 `runtime.release.json` 匹配的 `--runtime-receipt`。

打包器完整校验 manifest、实际成员、原始字节与各输入回执：任何回执失败、来源不一致或存在未声明文件均直接拒绝。各插件随包 `README.md` 与中英双语 `CHANGELOG` 均纳入正式发行输入。

## 本地化与来源资格

各插件通过 `locale.ts` 中的显式对象字面量 `locales` 维护插件、任务与诊断词条，由 `tooling/localization.py` 校验重复键、语言完整性与长度并在构建/打包阶段生成 manifest 声明的 JSON；前端界面词条归各前端 TS 模块维护，切勿手改生成物。

构建通过、插件包完整、Host 实装、上游实机运行与正式发行资格须分别独立记录。正式候选与 Publisher 流程见[发行流程](../operations/release.md)；本地未提交源码统一记 `local-uncommitted` 并保留实际产物身份。
