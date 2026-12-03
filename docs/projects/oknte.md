# OkNTE

插件 `oknte` 0.5.0 对应官方 `v1.5.12`（源码 `adf9f82f5c55c83eea706af73cf6b01efe0ea9a5`），完整 release/tag/tree 与资产摘要见 [upstream.json](../../plugins/specialized/oknte/upstream.json)；`requirements` 锁定 `ok-script 3.0.13`（此记录不替代发行安装包的实机运行验证）。

## 资源映射与日常规范化

手写模块按 `adapter/sources.json` 顺序拼接。四阶段仅消费 Host 冻结资源，独立来源发现经 Host 受限只读回调列出工作配置：`main` 对应 `DailyRoutineTask.json`，`routine-configs` 对应 `DailyRoutineTaskConfigs.json`，`devices` 对应 `devices.json`（独立任务页配置不供给日常子项，也不解释或改写）。资源优先使用 Host 绑定的 JSON 语义值，CAS 仍绑定原 resource ID、revision、SHA 与 operation。

日常列表按上游 `normalize_items` 规范化：保存顺序优先、已知 ID 首次出现有效、遵循 Python `bool` 真值规则、补齐缺省项、互斥组按出现顺序选首项。未知项及其开关原样保留（未知启用项返回警告并限制安全重试范围，不阻断配置读取）；仅完整且唯一的显式布尔列表允许逐项选择重试。

## 全部日常任务

| ID | 名称 | 默认启用 | 互斥组 |
|---|---|---|---|
| `anomaly_pilgrimage` | 异象巡礼 | 关 | — |
| `daily_anomaly` | 异象界域 | 开 | `anomaly` |
| `daily_anomaly_hunter` | 异象追猎 | 关 | `anomaly` |
| `coffee` | 一咖舍 | 关 | — |
| `daily_claim` | 日常领取 | 开 | — |
| `cinema_date` | 影院约会 | 关 | — |
| `fountain` | 喷泉签到 | 关 | — |
| `furniture` | 异象家具 | 关 | — |
| `gift` | 羁遇赠礼 | 关 | — |
| `store_purchase` | 商店购买 | 关 | — |

独立战斗、钓鱼、小游戏、触发器与 `LauncherTask` 不计入日常分母，不因框架任务列表自动扩大业务范围。

## 日志观察与跳过判定

仅接收声明的主文件流 `file:0`，严格按锁定 wheel 的时间/级别/线程/`Owner:message` 格式解析，且线程必须为 `TaskExecutor`：

- `DailyRoutineTask` 的“开始执行日常任务”打开外层范围，逐项名称须匹配冻结日常顺序；成对开始与完成/失败构成权威结果，语言不支持按 ID 记为 `succeeded + inapplicable`。
- v1.5.12 的 `_run_routine_task` 将 `do_run` 返回 `None` 显式映射为 `SKIPPED` 且不打印完成/失败行：仅当日志连续、处于已知日常范围内、且下一项开始或日常结束前无终态时，按控制流确认返回 `None` 记 `inapplicable`（不宣称实际操作完成）；异常、错序、日志缺口或轮转均不能借此推断跳过。
- “任务运行失败”与正式失败保持 `failed`（迟到失败不被成功覆盖）；日常异常或 `TaskExecutor` 的“日常任务 exception stopped”仅令当前已开始项失败，后续确认未执行项记 `unknown + notExecuted`，已完成项保留。报告摘要、子任务/启动器/框架完成、其他线程、`stdout` 与其他文件均不构成日常结果；成功须待日常范围结束或异常退出后的最终排空。checkpoint 仅限当前 run/attempt/plan。

## CAS 配置、有限重试与启动核验

- **配置编辑**：CAS 支持在完整唯一列表中按 `id` 修改 `enabled`、原任务字节重排与 BOT 通知开关（切换互斥项须显式同时关闭另一项，不暗扩意图）；`devices` 仅允许 `pc_full_path`（不动独立 Launcher 路径）。日常专属参数支持异象类型/材料序号/奖励/循环模式与唯一循环序列、每日体力目标、追猎目标、一咖舍领取/补货/商品位/价格策略与 2/4/8/24 小时时长、邮件/活跃度/环期奖励开关、约会目标、喷泉签到/捞币及家具挑战玛门；未知字段、礼物捕获档案、进度、计数、日期与独立页面参数原样保留。
- **有限重试**：失败重试仅返回已选、启用、安全且明确 `failed` 的日常 ID（保持规范顺序）；缺少完整显式列表时安全性为 `unknown`，不扩大失败集合重放已成功项。
- **启动核验**：PC 游戏由 OkNTE 自身启动链负责。当前 Windows 入口按工作目录与唯一 pyappify（China/Global）发行渠道核对安装画像、可用版本、完整 HEAD、精确 origin、运行代码及 worker/updater 空闲（不以持久 running 标志代进程事实，也不把根 launcher PID 当 worker），启动时按类名定位日常任务并指定手动更新模式。
