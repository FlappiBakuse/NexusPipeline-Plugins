# BetterGI 0.5.0

本插件对应锁定的官方稳定发行 `BetterGI 0.67.0`（非 draft、非 prerelease Release，commit `6c222e1f1d0b8a6c7a1321cebee6fc626920c932`，tree `b719d51705776af4e386122bcdc3eb57f2e98cd5`），详细来源与发行资产锁见 [upstream.json](../../plugins/specialized/bettergi/upstream.json)（源码归档核验不替代二进制运行资格）。

手写适配器入口为 `plugins/specialized/bettergi/adapter/main.js`，按 `adapter/sources.json` 顺序拼接 JSON 读取、配置任务与日志模块至仓外产物，不向仓库提交生成脚本或上游源码。

## 配置与任务身份

Host 从 `BetterGI.exe` 所属安装中选择明确的一条龙配置 `User/OneDragon/<配置>.json` 绑定为 `one-dragon`，附加 `User/config.json` 绑定为 `extra-user-config`（存在多套方案时不可默认取首项，切换方案须同时绑定对应快照、名称、摘要与修订）。上游启动命令为 `BetterGI.exe startOneDragon <配置名称>`，游戏由上游程序启动。

现代配置使用 `TaskDefinitions`（ID → 名称）、`TaskOrder`（顺序）、`TaskEnabledList`（开关）与 `NextTaskId`（本轮游标范围）；旧配置以键同时作名称与身份。同名任务保留各自的 `bettergi:<原键>`；未列入 `TaskOrder` 的键、仅定义条目与未知字段原样保留，不擅自加入执行范围。未知游标触发阻断诊断并禁止自动扩大选择，已知游标保留原位并阻断选择重试；重复 JSON 键、重复 `TaskOrder`、非有限数字或未知格式直接拒绝。

## 逐业务映射

下列路径相对锁定上游的 `BetterGenshinImpact/`，外层映射源自 `Model/OneDragonTaskItem.cs` 与 `ViewModel/Pages/OneDragonFlowViewModel.cs`：

| 业务范围 | 上游来源 | 适配语义与保留规则 | 现有测试覆盖 |
|---|---|---|---|
| 领取邮件 | `GameTask/Common/Job/ClaimMailRewardsTask.cs` | 无邮件可正常闭环；异常不被 `finally` 掩盖 | 发现、闭环、失败、缺终态、有限重试 |
| 合成树脂 | `GameTask/Common/Job/GoToCraftingBenchTask.cs` | 范围内 `ERR` 记失败；不重置树脂与保留额度 | 同上，含额度与未知字段保全 |
| 自动秘境 | `GameTask/AutoDomain/AutoDomainTask.cs` | 区分正常 `INFO` 返回与错误/中断；不推测内部副本节点 | 闭环、策略缺失、缺终态与中断反例 |
| 自动首领讨伐 | `GameTask/AutoBoss/AutoBossTask.cs` | 正常 `INFO` 树脂不足可闭环；保留累计次数与领奖上限 | 树脂提示、错误、拒绝改写计数 |
| 自动幽境危战 | `GameTask/AutoStygianOnslaught/AutoStygianOnslaughtTask.cs` | 仅证明外层流程，不扩张内部难度与节点 | 发现、闭环、失败与有限重试 |
| 自动地脉花 | `GameTask/AutoLeyLineOutcrop/AutoLeyLineOutcropTask.cs` | 非执行日期属正常返回；保留次数、日期与消耗参数 | 日期跳过、闭环、失败与未知字段保全 |
| 领取每日奖励 | `GameTask/Common/Job/GoToAdventurersGuildTask.cs`、`ClaimBattlePassRewardsTask.cs` | 仅按本轮范围判定失败，不借历史状态补终态 | 发现、闭环、失败与缺终态 |
| 领取尘歌壶奖励 | `GameTask/Common/Job/GoToSereniteaPotTask.cs` | 仅判断外层领取流程，无可领内容不凭文本猜失败 | 发现、闭环、失败与有限重试 |
| 配置组与自定义名 | `Service/ScriptService.cs` | 独立组序号、明确组名、加载与结束闭环；任意 JS 内部保持未知 | 内置/组交错、组失败、错名与 DBG 失败 |
| 配置组选取 | `Helpers/CommandLineOptions.cs`、`ViewModel/Pages/OneDragonFlowViewModel.cs` | 明确绑定配置，提议修改 `selectedOneDragonFlowConfigName` | 选取提案、未绑定名称拒绝与 CAS 冲突 |
| 配置任务编辑 | `Core/Config/OneDragonFlowConfig.cs` | 支持开关、已知名称映射与顺序；不隐式新建组文件 | 编辑意图、重复写入、未知字段与游标保护 |
| 完成动作 | `ViewModel/Pages/OneDragonFlowViewModel.cs` | 保留空/无/关闭游戏/关闭软件/关闭游戏和软件；关机或未知动作提议改无 | 合法动作保留与绑定修复提案 |

## 日志协议、有限重试与配置提案

- **日志解析**：`App.xaml.cs` 文件信封含时间、级别、`BgiInstance` 与 `SourceContext`，正文在下一物理行。仅接受主文件流 `file:0` 且属于本轮 `upstreamProcessId` 的记录（缺 PID 返回 `unknown`，其他实例与 `stdout` 均不计入）。`observationCheckpoint` 绑定 run、attempt、plan 与 PID，借助 `epoch`/`sequence` 跨批追踪活动范围（重复 sequence 与旧 epoch 忽略，缺口或轮换不拼接未闭合范围，已闭合范围可跨轮换保留）。一条龙分母为全部启用任务数，0.67 的 SoloTask 执行器对内置任务与配置组分别计数：内置任务须配对 `TaskRunner` 起止（嵌套 runner 不提前闭合），配置组须配对同名加载/结束；异常 continuation、裸任务名、脚本内打印与整轮横幅均不能补造成功，成功仅在 `logComplete=true` 时交付。
- **有限重试**：`retry` 仅返回冻结、启用、已选且明确失败的内置任务 ID（自定义配置组外部副作用未知，不自动重放）。现存布尔开关绑定 `TaskEnabledList` 投影，重试沿用原一条龙入口（循环前含游戏启动），观察序号与检查点绑定实际重试子集；不重置次数、日期、额度或游标。
- **配置提案**：`configurationIntents` 须逐项绑定 operation、resourceId、sourceSha256、expectedRevision、selector、expected 与 value，全部预检通过才输出原范围 CAS 提案。支持已有任务开关、同集合顺序（游标非空时禁改顺序）、已知名称映射、受支持完成动作、已绑定方案切换与显式意图的游戏路径修改；不提供计数、日期、预算、账号或未知字段的自动编辑。

## 验证入口

```text
node tests/specialized/bettergi/verify.mjs --output <显式仓外报告目录>
python -B tests/specialized/bettergi/native_verify.py --host-root <实际Host源码> --jint-assembly <已声明Jint.dll> --acornima-assembly <已声明Acornima.dll> --output <新的仓外报告目录>
```

运行 Jint 入口时会自动先跑 Node 向量（基于生产 `BoundedTaskScript.cs` 编译独立探针），报告分别写入 `node-report.json`、`native/report.json` 与 `native/receipt.json`，分列编译准备与两套解释器的行为结果。
