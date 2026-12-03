# ZenlessZoneZeroOneDragon

插件 `zzzonedragon` 0.5.0 对应官方稳定发行 `v2.6.1`（完整源码 `3cbeda9e20a0bf1ab84ab56861bb01b7ee668aa8`），详细 release/tag/tree 与官方资产摘要见 [upstream.json](../../plugins/specialized/zzzonedragon/upstream.json)（源码完整性不代表发行二进制业务通过）。

## 实例结构、配置映射与启动约束

手写模块按 `adapter/sources.json` 顺序拼接，四阶段仅消费冻结资源，来源发现经 Host 受限只读回调列出明确的两位实例。绑定根为 `config/<两位实例>/`：

- 现代配置 `group:01` 对应 `one_dragon/_group.yml`；缺少现代文件时回落只读 `legacy:01`（`one_dragon_app.yml`，按原生迁移规则投影 `app_order`/`app_run_list`）。
- `account:01` 对应 `game_account.yml`，`charge:01` 对应 `one_dragon/charge_plan.yml`，`global` 对应根目录 `one_dragon.yml`（现代优先，不以全局文件充当任务列表，也不以当前 GUI 页签猜账号）。所有 YAML 由 Host `ConfigurationDocument` 提供绑定原 SHA/revision 的语义值，缺失则拒绝。
- 保存的应用身份与顺序固定，重复 `app_id` 拒绝歧义并保留原字节；未知项只读可见，未知启用项阻断。19 个默认注册项缺失时原生运行态按 `priority` 前置为 `disabled`（不虚构保存任务）；现代已注册非默认且 `disabled` 的项会被原生 manager 移出运行池，但发现阶段保留原行，启用的已知非默认项按原序运行。
- Host 启动参数必须传单一两位实例 `-i`（拒绝逗号多实例），编辑工作副本限制为仅运行当前实例。配置 CAS 可设置缺失的 `instance_run` 或修复 `after_done`，不删其他账号实例或改写认证会话；配置隔离不替代游戏内账号登录核验。

## 全部已知应用

| `app_id` | 名称 | 默认组 | 角色 |
|---|---|---|---|
| `redemption_code` | 兑换码 | 是 | `business` |
| `email` | 邮件 | 是 | `business` |
| `daily_signin` | 每日签到 | 是 | `business` |
| `random_play` | 录像店营业 | 是 | `business` |
| `coffee` | 咖啡店 | 是 | `business` |
| `charge_plan` | 体力刷本 | 是 | `business` |
| `engagement_reward` | 活跃度奖励 | 是 | `business` |
| `city_fund` | 丽都城募 | 是 | `business` |
| `ridu_weekly` | 丽都周纪（领奖励） | 是 | `business` |
| `notorious_hunt` | 恶名狩猎 | 是 | `business` |
| `lost_void` | 迷失之地 | 是 | `business` |
| `withered_domain` | 枯萎之都 | 是 | `business` |
| `shiyu_defense` | 式舆防卫战 | 是 | `business` |
| `intel_board` | 情报板 | 是 | `business` |
| `suibian_temple` | 随便观 | 是 | `business` |
| `world_patrol` | 锄大地 | 是 | `business` |
| `life_on_line` | 真·拿命验收 | 是 | `business` |
| `drive_disc_dismantle` | 驱动盘拆解 | 是 | `business` |
| `notify` | 通知 | 是 | `technical` |
| `scratch_card` | 刮刮卡 | 否（须现代组显式启用） | `business` |
| `trigrams_collection` | 卦象集录 | 否（须现代组显式启用） | `business` |
| `hou_hou_bakery` | 吼吼饼铺 | 否（须现代组显式启用） | `business` |
| `auto_battle` | 自动战斗 | 否（须现代组显式启用） | `technical` |
| `commission_assistant` | 委托助手 | 否（须现代组显式启用） | `business` |
| `dodge_assistant` | 闪避助手 | 否（须现代组显式启用） | `technical` |
| `mouse_sensitivity_checker` | 鼠标灵敏度检测 | 否（须现代组显式启用） | `technical` |
| `one_dragon` | 一条龙 | 否（须现代组显式启用） | `technical` |
| `operation_debug` | 指令调试 | 否（须现代组显式启用） | `technical` |
| `predefined_team_checker` | 预备编队角色识别 | 否（须现代组显式启用） | `technical` |
| `screenshot_helper` | 闪避截图 | 否（须现代组显式启用） | `technical` |

`charge_plan` 派生一个“副本挑战与电池合成”业务子项（继承父选择，不虚构独立开关）。组内显式启用 `one_dragon` 自身会递归运行且终态名与根冲突，因此保留识别但阻断自动运行与重试。

## 外层日志与体力计划判定

- **外层日志协议**：仅接收 `file:0` 主日志，严格匹配当前 `log_utils` 的 ASCII 时间、`operation.py` 文件名、原始 `INFO`/`ERROR` 级别与中文指令语法（裸消息、全角标点、引用与未核实译名均不接受）。“获取应用组配置”打开游标，先消费真实新增 disabled 项再依冻结保存顺序匹配应用：首个“检测游戏窗口”建外层候选，终态暂存直至组“执行应用 → 下一个”确认 `app.execute` 返回才提交（嵌套同名指令不提前闭合）；组“应用已完成”记 `satisfied`。最终须见根“一条龙”终态与最终排空才具成功资格，根失败、缺口、轮转或跨 source/epoch 保持 `unknown`（已明确失败或 `partial` 保留）。
- **五类体力计划**：支持区域巡防、实战模拟室、专业挑战室、恶名狩猎（按「识别副本分类 → 子调用检测窗口 → 子终态 → 父分类节点回执 → 挑战完成」配对）以及合成电池（按「传送返回合成电池 → 兑换以太电池子调用 → 合成电池父回执 → 挑战完成」配对）。`Operation.execute` 内原生重试在 attempt checkpoint 记录有界事件（不提供独立事件时间线）：仅同一调用成功、相同返回态父回执与计划推进可 `recovered`；经“挑战完成”标 `skipped` 的明确子失败仍记 `failed`，缺关键配对节点亦记失败，父成功子失败为 `partial` 且整父子禁重试。电量不足、周期挑战有余跳过深度追猎、特训目标达成经配对回执记 `satisfied`；未进入任何副本或合成调用记 `inapplicable`。

## CAS、有限重试与验证范围

现代 `app_list` 支持按 `app_id` 修改 `enabled` 与原字节重排（保留未知行与字段）；仅当前 account 的 `game_path` 可改；`after_done` 仅允许无/关闭游戏（其余提议改无）；`instance_run` 仅可改仅运行当前；其余账号、run record、`plan_id`、`run_times`、日期、额度、循环与体力参数均原样保留。

重试返回严格限于现代、启用、选中、已知且明确 `failed` 的安全业务 ID（保持组顺序，不含 `charge_plan` 派生子项，不重放 `partial` 家族；旧格式只读发现，须上游迁移后重验）。`nativeResumeScope` 绑定整个原启用范围（含通知与体力子项），由上游 `run record` 跳过已完成项并重建游戏会话；出现 `partial`、未知启用项或未确认安全的交互技术步骤时禁止整入口重放。

组件用例覆盖全部 30 项应用身份、默认/非默认运行池、五类体力调用、同名嵌套、正常跳过、恢复/放弃/缺回执、`partial` 禁重试、CAS 与原始 YAML 语义入口。
