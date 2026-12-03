# 上游来源与测试预期

测试预期必须源自明确需求与固定上游消费者的真实实现，并由独立预期核对适配器输出。各专项声明支持的精确上游身份由各自的 `upstream.json` 维护；本仓构建与测试不依赖本机上游源码目录。

## 上游锁索引

| 插件 | 上游锁文件 | 业务参考 |
|---|---|---|
| BAAH | [upstream.json](../../plugins/specialized/baah/upstream.json) | [任务、日志与修复](../projects/baah.md) |
| BetterGI | [upstream.json](../../plugins/specialized/bettergi/upstream.json) | [配置组与日志](../projects/bettergi.md) |
| MaaEnd | [upstream.json](../../plugins/specialized/maaend/upstream.json) | [实例与只读资料](../projects/maaend.md) |
| MaaStellaSora | [upstream.json](../../plugins/specialized/maas/upstream.json) | [保存格式与实例](../projects/maas.md) |
| March7th | [upstream.json](../../plugins/specialized/march7th/upstream.json) | [父子任务与次数](../projects/march7th.md) |
| OkNTE | [upstream.json](../../plugins/specialized/oknte/upstream.json) | [日常任务](../projects/oknte.md) |
| OkWW | [upstream.json](../../plugins/specialized/okww/upstream.json) | [日常父项与原入口续跑](../projects/okww.md) |
| ZzzOneDragon | [upstream.json](../../plugins/specialized/zzzonedragon/upstream.json) | [实例、应用组与体力](../projects/zzzonedragon.md) |

锁文件记录 release、tag、commit、tree 与发行资产摘要，代表已声明的支持范围。核查上游最新稳定版时，须经官方 Release API 排除 `draft` 与 `prerelease` 后再解析完整源码 SHA，切勿仅凭 tag 名推断发行状态。

## 关键上游入口依据

- **OkNTE 与 OkWW 日常入口**：固定 v1.5.12 的 [ok-nte config.py](https://github.com/BnanZ0/ok-nte/blob/adf9f82f5c55c83eea706af73cf6b01efe0ea9a5/src/config.py) 注册了 `DailyRoutineTask`（当前依赖 `ok-script 3.0.13`，按类名解析 `-t`）；OkWW 则使用自身的 `DailyTask` 类。两个发现入口（[OkNTE discovery.js](../../plugins/specialized/oknte/adapter/discovery.js)、[OkWW discovery.js](../../plugins/specialized/okww/adapter/discovery.js)）均核对安装版本、唯一发行渠道与工作目录源码；组件测试固定类名、手动更新参数、缺配置与源码不一致时的拒绝行为。
- **BAAH 日志文件与修复**：固定 BAAH2.5.15 的 [log_utils.py](https://github.com/BlueArchiveArisHelper/BAAH/blob/90bc43f7586c55f2dff3988fc1b05cad84f46567/modules/utils/log_utils.py) 写入 `log_<timestamp>.txt`。插件 [discovery.js](../../plugins/specialized/baah/adapter/discovery.js) 声明匹配 `DATA/LOGS/log_*.txt`，[observation.js](../../plugins/specialized/baah/adapter/observation.js) 仅认主文件流 `file:0`（来自 `stdout` 或其他文件的相同文本保持未核实）。`SAVE_LOG_TO_FILE=false` 的精确修复见[BAAH 修复闭环](../authors/specialized-adapters.md#baah-修复闭环)。

## 更新与证据分级

每次调整上游映射时，须记录对应固定文件、版本号、业务事实与限制，并同步更新对应项目页与语义测试向量。上游源码核验、Node 向量、生产 Jint 探针、真实 ZIP 安装与真实上游程序运行五类证据须分别保留结果与源码身份。例如 MaaEnd 额外的 `pretask` 形态夹具与当前锁定发行须单独标识，框架解析能力不自动升级为对上游新版本的整体支持。
