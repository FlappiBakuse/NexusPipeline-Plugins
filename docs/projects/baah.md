# BAAH 0.5.0

本插件对应锁定的官方稳定发行 `BAAH2.5.15`，完整来源与 SHA/tree 见 [upstream.json](../../plugins/specialized/baah/upstream.json)（上游源码仅作语义依据，不参与构建或测试）。四阶段适配器入口、按序手写源清单与权限声明位于 `plugins/specialized/baah`。

## 身份、配置与日志观察

- **资源与任务身份**：Host 明确绑定选中用户的 `BAAH_CONFIGS/<用户>.json` 为 `main`、附加软件设置为 `software-config`；不同用户快照不可合并，复制配置也不代表游戏内账号已切换。`TASK_ORDER_GROUP.ACTIVATE_IND` 选定活动 pipeline，任务身份记为 `baah:<pipeline>/<序位>/<名称>`，`TASK_ONOFF` 完整并行数组随 `TASK_PIPELINE` 一并冻结；自动登录（`automatic-login`）与收尾（`automatic-cleanup`）独立于业务数组，不计入业务分母。目录发现以明确配置文件名作为启动参数（单候选自动选中，多候选由用户选择）。已存在的 `DATA/USER_STORAGE/STORAGE<文件名 UTF-8 SHA1 前八位>.json` 作为 `progress` 资源独立保存与还原，不混入其他用户历史，也不对其提议配置修复。
- **日志栈与终态归属**：按 `Task.run` 的「前置 → 执行 → 后置 → 结束」栈结构匹配任务，即便类名相同也须严格按已确认活动 pipeline 序位定位（缺少激活身份、日志缺口或序位冲突时不凭唯一 class 猜测成功）。登录内嵌套 `CloseInform` 无弹窗属正常跳过，其余前后置失败如实保留。仅认锁定 `MyLogger` 写入的主文件流 `file:0`，`stdout`、其他文件、未核对版本信封与引用文本均不替代。
- **检查点与结果分类**：checkpoint 仅沿本轮 run/attempt/plan 传递（上限 64 KiB）。`ERROR`、价格不可读、无购买按钮、入口失败与前后置失败均记失败，“返回主页”或“所有任务结束”不能补齐缺失终态；仅明确的 pipeline 重启与新完整执行可恢复此前失败（保留历史 incident）。原生 `CURRENT_PERIOD_TASK_INDEX` 属 sessiondict 进度，只从日志读取，不改持久文件清零。正常无红点记 `succeeded + satisfied`；价格超限或日期/活动条件不满足跳过记 `succeeded + inapplicable`（不宣称完成购买或领奖）；明确错误自动关闭后的未执行范围记 `unknown + notExecuted`；其余缺终态保持 `unknown`。

## 逐业务映射

下列路径相对锁定上游源码，任务名称与类名映射来自 `modules/AllTask/myAllTask.py`，通用闭环来自 `modules/AllTask/Task.py`：

| 原任务范围 | 上游 class | 专项语义说明 |
|---|---|---|
| 登录游戏 | `EnterGame` | 技术启动；登录内 `CloseInform` 无弹窗不算业务失败 |
| 清 momotalk | `InMomotalk` | 无红点记 `satisfied`；无法进入弹窗记失败 |
| 活动一览 | `InEventRecap` | 入口或剧情子流程失败不被外层结束覆盖 |
| 长期签到 | `Attendance` | 出席簿入口失败保留 |
| 战斗通行证 | `InBattlePass` | 领取确认须配对外层终态，已领取后失败保留 `partial` |
| 咖啡馆 | `InCafe` | 独立序位；保留邀请、摸头、收取开关 |
| 咖啡馆只摸头 | `InCafe` | 独立身份，不与咖啡馆按 class 合并 |
| 课程表 | `InTimeTable` | 校验前后置完整闭环，保留课程参数 |
| 社团 | `InClub` | 外层闭环 |
| 制造 | `InCraft` | 保留制造次数与快速制造选项 |
| 商店 | `InShop` | 保留采购选择、金额与刷新次数 |
| 每日免费奖励 | `InFreeAward` | 明确领取失败保留 |
| 购买 AP | `BuyAP` | 无按钮/价格不可读记失败，超上限记 `inapplicable`，不提高限价 |
| 悬赏通缉 | `InWanted` | 页面打不开记失败，空轮次记 `inapplicable` |
| 特殊任务 | `InSpecial` | 入口失败、空轮次与活动条件分别解释 |
| 学园交流会 | `InExchange` | 入口失败、空轮次与活动条件分别解释 |
| 战术大赛 | `InContest` | 保留上游“最后一个大赛范围才领奖”语义 |
| 战术测试 | `InExam` | 外层闭环 |
| 总力战 | `AutoAssault` | 外层闭环 |
| 大决战 | `AutoGrandAssault` | 外层闭环 |
| 活动关卡 | `InEvent` | 保留上游“最后一个活动范围才抽奖”参数 |
| 推活动关卡剧情和推图 | `InEvent` | 独立序位，保留强制推图/剧情、不扫荡等原参数 |
| 每日任务 | `CollectDailyRewards` | 外层领取流程，不以历史记录补本轮成功 |
| 邮件 | `CollectMails` | 外层领取流程 |
| 一键扫荡 | `InQuest` | 保留原 `one-click` 参数 |
| 普通关卡 | `InQuest` | 保留原 `normal` 参数 |
| 普通推图 | `InQuest` | 保留原 `push-normal` 参数 |
| 困难关卡 | `InQuest` | 保留原 `hard` 参数 |
| 困难推图 | `InQuest` | 保留原 `push-hard` 参数 |
| 主线剧情 | `AutoStory` | 原 `main-first` 范围，不猜测内部节点 |
| 主线剧情第二部 | `AutoStory` | 原 `main-second` 范围，独立身份 |
| 短篇剧情 | `AutoStory` | 原 `short` 范围 |
| 支线剧情 | `AutoStory` | 原 `side` 范围 |
| 挑战任务 | `SolveChallenge` | 仅核验注册外层流程，不替代人工内部核验 |
| 自定义任务 | `UserTask` | 仅核验外层闭环，未知外部副作用不自动重放 |

## CAS 配置修复与有限重试

- **配置校验与修复**：`SAVE_LOG_TO_FILE` 必须为布尔 `true`（为 `false` 时返回绑定修订与摘要的 `true` 修复提案，类型错误不自动强转，缺失软件资源直接阻断）。主用户配置提供 `TARGET_EMULATOR_PATH`/`IP`/`PORT`（`software-config` 不替代用户网络配置；缺省端点为上游默认 `127.0.0.1:5555`，显式坏类型报诊断，直接 ADB 序列号不等同绑定网络端点）。非空 `POST_COMMAND` 仅提议清空，原关闭游戏/模拟器/BAAH 标志保留。配置意图严格核对 `expected`、资源摘要、修订、operation 与 selector，拒绝重叠写入、未知字段或任意 sessiondict 写入；选择数组只操作明确活动 pipeline，不改未知名称开关，也不清零价格、次数、额度、日期或其他用户配置。
- **有限重试**：`retry` 仅输出已选、启用且明确失败的业务任务 ID（自定义任务不自动重放）。Host 按冻结依赖补入自动登录及此前启用的显式登录（不因上一轮登录成功而跳过新进程所需登录）：业务与显式登录投影至 `TASK_ONOFF`，自动登录单独映射 `OPEN_GAME_APP_TASK`，未启用的登录保持关闭。`DO_POST_ALL_TASK` 保持原值（`PostAllTask` 具备上游按日持久去重，不进入业务失败集合）。writer 停止、恢复、预算与授权均由 Host 执行。

## 验证入口

源码派生用例位于 `tests/specialized/baah/cases.mjs`，由公共专项组件 runner 装配，并与生产 Host `BoundedTaskScript` / Jint 探针共用同一组输入与预期。用例覆盖全部 34 项任务的发现、中英文闭环、前后置失败、缺终态与失败子集，以及同 class 独立身份、条件跳过、资源绑定、日志轮换/重复与原生重启反例。
