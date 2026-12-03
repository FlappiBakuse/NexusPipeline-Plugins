# March7thAssistant

插件 `march7th` 0.5.0 对应官方稳定发行 `v2026.11.24`（完整源码 `07496b452e73fd9d47c3be3de706c787645231db`），详细来源、tag、tree 与发行资产摘要见 [upstream.json](../../plugins/specialized/march7th/upstream.json)（归档核验不代表二进制业务实测）。

手写模块按 `adapter/sources.json` 顺序合并。四阶段适配仅消费 Host 冻结资源；独立来源发现入口经 Host 受限只读回调列出启动器、worker 与配置，无写入、网络或进程权限。默认日常由 `March7th Assistant.exe main --non-interactive --after-finish Exit` 执行，配置继续通过 Launcher 编辑，独立工作流由上游编辑器管理并在发现时给出提示。

## 配置与启动范围

`main` 资源对应 `config.yaml`，由 Host 的 `ConfigurationDocument` 原生 YAML 语法 owner 提供 `resource.value` JSON 语义值（修订与 SHA 仍绑定原 YAML 字节，补丁由 YAML span owner 原位应用；缺失语义值的真实 YAML 直接拒绝，纯 JSON 夹具只验证算法而不替代 YAML 集成）。

仅支持固定的默认 `main` 流程：`game.start → Daily.start → reward.start → game.stop`（`routine` 只执行 `prepare_daily(ignore_refresh=True)` 与 `reward`，与 `main` 不等价，不把自定义工作流、循环或中途接管伪装为同等范围）。

按上游默认值共识别 13 个一级开关与 19 个子开关：父开关禁用只抑制子任务选择而不清子项原值；游戏优化与按键检测归为辅助配置，已知辅助与历史开关原样保留；未知启用项只读保留并阻断配置检查。仅对主文件中实际存在的已知布尔开关生成任务投影（缺省推导值不伪造写入目标），观察与重试核对该冻结映射。

## 全部任务清单

| 配置键 | 任务 | 父门禁 | 角色 |
|---|---|---|---|
| `daily_enable` | 每日实训 | — | `business` |
| `power_enable` | 清体力 | — | `business` |
| `universe_enable` | 模拟宇宙/差分宇宙 | — | `business` |
| `weekly_divergent_enable` | 差分宇宙积分奖励 | — | `business` |
| `currencywars_enable` | 货币战争积分奖励 | — | `business` |
| `fight_enable` | 锄大地 | — | `business` |
| `forgottenhall_enable` | 忘却之庭 | — | `business` |
| `purefiction_enable` | 虚构叙事 | — | `business` |
| `apocalyptic_enable` | 末日幻影 | — | `business` |
| `asset_manager_enable` | 资产管理 | — | `business` |
| `reward_enable` | 领取奖励 | — | `business` |
| `activity_enable` | 活动 | — | `business` |
| `build_target_enable` | 培养目标 | — | `technical` |
| `echo_of_war_enable` | 历战余响 | `power_enable` | `business` |
| `reward_assist_enable` | 支援奖励 | `reward_enable` | `business` |
| `reward_mail_enable` | 邮件奖励 | `reward_enable` | `business` |
| `reward_dispatch_enable` | 委托奖励 | `reward_enable` | `business` |
| `reward_quest_enable` | 实训奖励 | `reward_enable` | `business` |
| `reward_srpass_enable` | 无名勋礼 | `reward_enable` | `business` |
| `reward_achievement_enable` | 成就奖励 | `reward_enable` | `business` |
| `reward_message_enable` | 短信奖励 | `reward_enable` | `business` |
| `reward_redemption_code_enable` | 兑换码 | `reward_enable` | `business` |
| `asset_self_molding_resin_enable` | 自塑尘脂合成 | `asset_manager_enable` | `business` |
| `asset_lc3_star_superimpose_enable` | 3 星光锥叠加 | `asset_manager_enable` | `business` |
| `asset_ember_special_pass_enable` | 星轨专票兑换 | `asset_manager_enable` | `business` |
| `asset_ember_regular_pass_enable` | 星轨通票兑换 | `asset_manager_enable` | `business` |
| `asset_ember_tracks_of_destiny_enable` | 命运的足迹兑换 | `asset_manager_enable` | `business` |
| `activity_dailycheckin_enable` | 活动签到 | `activity_enable` | `business` |
| `activity_gardenofplenty_enable` | 花藏繁生 | `activity_enable` | `business` |
| `activity_realmofthestrange_enable` | 异器盈界 | `activity_enable` | `business` |
| `activity_planarfissure_enable` | 位面分裂 | `activity_enable` | `business` |
| `activity_journey_highlights_notification_enable` | 旅途拾忆通知 | `activity_enable` | `technical` |

## 日志证据与业务判定

仅接收声明的主文件流 `file:0`（普通消息须带官方时间/级别前缀，hr 标题须为无时间戳原生 title logger 行，`INFO` 文本不可冒充标题，`stdout`、其他文件与诊断日志均不计入）。范围栈区分日常查询、模块、奖励与嵌套调用，通用“完成”只闭合当前配对范围；“停止运行”一级标题位于退出/暂停/循环之前，是默认 `main` 边界，最终排空前成功保持 `unknown`，错误保持 `failed` 不被横幅覆盖。

- **各模块细则**：每日实训需本轮范围返回（历史分数/时间戳不补闭环）；模拟宇宙按通知模板字面消息判定，差分宇宙结合本轮固定次数、零次/已满足与未完成分支判定（周常积分缺独立边界保持 `unknown`）；未刷新或未到执行日标 `satisfied`。奖励父项要求外层返回且全部启用必需子项具名完成或明确无奖励（未检出奖励、委托派遣中、无新兑换码均为 `satisfied`，包装器不遮盖子缺口）。资产父项汇总自塑尘脂、3 星光锥（单次“继续查找”非终态，待 `Daily.start` 返回奖励/停止边界才闭合）与三类余烬（售罄视作已处理）。活动外层正常返回关闭条件检查（无活动为 `inapplicable`，异常保留失败）。通知与培养目标归 `technical`。
- **`InstanceNotCompleted` 重试跟踪**：四种模板按配置逐字格式化 `{error}`（支持转义花括号，最多 4 行，绝不执行用户正则），在当前 attempt checkpoint 中记录有界事件（不暴露独立事件时间线）：首次失败保持 `open`，连续 `1/3`、`2/3`、`3/3` 耗尽并退出记失败；仅同一目标的显式重试、完整轮次与请求单位满足才可 `recovered`。历战余响与活动异常按各自真实范围归属，不混归清体力。

## CAS 配置与有限重试

- **配置编辑**：仅允许显式 CAS 修改已有任务开关、非云模式游戏路径、有限 `universe_count`、已知频率/类别与受限 `after_finish`（`Loop`/`RunScript`/关机等阻断并仅提议改 `None`，云模式不碰本地路径）；原日期、完成次数、体力计划、已用兑换码与未知字段绝不重置。
- **有限重试**：仅返回选中、启用、可投影且明确 `failed` 的业务叶任务（顺序固定；有选中子项的父项即使失败也不进失败叶集，技术角色不入安全重试）。奖励子项显式声明 `reward_enable` 为重试前提，由 Host 按冻结依赖规则仅投影该父开关与失败子项并关闭其余任务；清体力等含独立业务的父项不声明为自动重放前提；原生默认但无持久开关的任务维持 `unknown` 安全性。

## 验证入口

运行 `tests/specialized/verify.py --extension march7th`（传入 Host 源码、Jint/Acornima 程序集及仓外输出/工作根），核对 Node 与 Jint 执行完全一致的非空用例集（覆盖全部任务、正反日志、CAS、父禁用、次数、通知模板、同目标恢复/耗尽、轮转、失败叶集与冻结投影）。
