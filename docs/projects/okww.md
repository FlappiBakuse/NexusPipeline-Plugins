# OkWutheringWaves

插件 `okww` 0.5.0 对应官方 `v3.8.14`（完整源码 `0224d2ff2c632e85322ae23e0930fac2f95a6139`），release/tag/tree 与官方资产摘要见 [upstream.json](../../plugins/specialized/okww/upstream.json)；`requirements` 锁定 `ok-script 3.0.13`（已核验 PyPI wheel SHA-256 `49720827f267297620208bc5fe6981203eb6472868fe2de59d12329ed7494e44` 及 Logger/TaskExecutor 源码；归档与 wheel 源码核验不替代发行二进制实测）。

## 资源输入与日常范围

`adapter/sources.json` 固定模块顺序；四阶段只消费请求资源，独立来源发现通过 Host 受限只读回调列出配置：`main` 对应 `DailyTask.json`，`farm-4c` 对应 `FarmEchoTask.json`，`nightmare` 对应 `NightmareNestTask.json`，`devices` 对应 `devices.json`（优先使用 Host 绑定语义值，CAS 仍绑定原字节 SHA/revision/operation；其他独立任务页不影响日常范围）。

「脚本库」的专项来源区提供独立的多账号只读预览：按 `MultiAccountConfig.json` 的 `accounts` 顺序展示匿名序号、启用状态、任务（`task: null` 表示仅登录）与覆盖项数，并结合 `MultiAccountDailyTask.json` 显示按账号配置的开关；来源发现与运行入口仍保持单账号 `DailyTask`，多账号预览不提供运行入口。

| ID | 选择条件与职责 |
|---|---|
| `daily` | 唯一权威 `DailyTask` 父项（无独立开关） |
| `nightmare` | `all Nightmare` 附加项，或 `echo` 开启且体力分支非 `Tacet`（两种条件共用一项） |
| `stamina` | `Tacet Suppression`、`Forgery Challenge`、`Simulation Challenge` 三分支之一 |
| `daily_reward` | 内置日常奖励范围 |
| `mail` | 内置邮件流程 |
| `battle_pass` | 内置通行证流程 |
| `garden` | `Check Weekly Garden` |
| `merge` | `Merge Echo If discarded > 1000` |
| `farm_4c` | `Teleport and Farm 4C Echo` |
| `extra:<index>:<value>` | 未知附加项（原样保留、阻断执行、不隐藏） |

实际执行顺序中梦魇先于体力；无独立开关的隐含步骤不虚构开关，也不将手动入口 `FarmEchoTask` 计为额外日常分母。4C 模式须为正有限次数且仅支持 `Weekly Challenge`（9 个目标索引）与 `Boss Challenge`（20 个目标索引）；`Special Nightmare` 等未支持模式保留原配置并在启用 4C 时阻断执行；`all Nightmare` 要求非空且已知的 `Which to Farm`。

## 业务观察

仅接收 `file:0`、锁定 wheel 信封格式及 `TaskExecutor` 线程。`DailyTask` 的 `open_daily` 与 `Daily Task Completed` 配对确立权威父范围（`LauncherTask`、其他任务、摘要、退出码、`stdout` 与其他文件流均不可替代）：

- 权威正常返回证明各隐含调用范围返回（不单独证明每次点击已获道具）：条件梦魇未调用记 `inapplicable`，体力正常检查无独立执行痕迹记 `satisfied`，每周花园已完成或达上限记 `satisfied`；最终日志排空前成功维持 `unknown`。
- `Nightmare`、`Garden`、`Merge` 的捕获异常及通行证未找到独立保留 `failed`；梦魇不可达或三次死亡跳过、Tacet/Domain 与 4C 恢复耗尽返回、Merge 打不开背包不抛异常同样保留子项失败。迟到错误与总完成均不抹去失败。
- 权威父成功但子项失败时父项记 `partial` 且整个父子范围禁重试；异常终止仅把确切的 `📅 Daily Task exception stopped` 归为日常父失败（不从其他 worker 名称猜测）。日志缺口、轮转或未配对范围保持 `unknown`，checkpoint 仅绑定当前 run/attempt/plan。

## CAS、有限重试与启动核验

- **配置编辑**：主配置支持三种体力类型、关卡索引/材料、`echo` 条件与已知附加项组合（不可借数组替换移除未知附加项）；4C 支持传送/目标/等级/拾取/技能与有限次数、等待设置；Nightmare 支持两种已知资源类型；`devices` 仅允许 `pc_full_path`。字段须已存在且 `expected`/SHA/revision 匹配，未知键、计数、日期、体力预算与退出参数保留。
- **原入口续跑（`nativeResumeScope`）**：仅当权威 `daily` 明确 `failed`、配置可确认、未启用 4C 且无 `partial` 时返回 `okww:daily`，以 `nativeResumeScope` 冻结完整已启用范围交 Host 沿原入口与有限预算续跑（4C 次数为局部计数无法证明余量，子项无独立开关，因此 4C、父成功子失败、单独子失败或 `unknown` 均不自动重放）。
- **启动核验**：Host 按工作目录与唯一 pyappify 渠道核对安装画像、版本、完整 HEAD、精确 origin（China 源 `cnb.cool/ok-oldking/ok-ww-update2.git`，Global 源 GitHub `ok-oldking/ok-ww-update.git`，不做域名通配）、worker/updater 空闲及冻结后的 update 仓任务代码，以类名定位日常任务并指定手动更新模式。
