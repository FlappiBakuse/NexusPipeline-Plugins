# GameCheckIn 0.5.0

面向 Host `0.18.0` / SDK `0.1.0`。插件负责平台任务、协议请求、角色与响应策略及内存凭据编辑；Host 负责调度 occurrence/run/attempt、持久副作用去重、秘密原子发布与原生客户端身份。

## 支持平台与任务模型

| 平台 | 游戏代码 | 覆盖游戏 |
|---|---|---|
| 米游社（`cn`） | `gi` / `hsr` / `zzz` / `bh3` | 原神、崩坏：星穹铁道、绝区零、崩坏 3（国服） |
| HoYoLAB（`os`） | `gi` / `hsr` / `zzz` / `bh3` | 上述四款国际服 |
| 森空岛（`skland`） | `ak` / `endfield` | 明日方舟、明日方舟：终末地 |
| SKPORT（`skport`） | `endfield` | 明日方舟：终末地（国际服） |
| 库街区（`kuro`） | `ww` / `pgr` | 鸣潮、战双帕弥什 |
| 塔吉多（`tajiduo`） | `nte` | 异环 |

纯业务组件支持全部 14 个区域游戏组合、多任务、每任务最多 30 条星期/本地时间计划、排序与删除投影（总派生日程上限 4,096）。任务名去首尾空白后不区分大小写唯一；每条计划以 `taskId` 与 `scheduleId` 派生确定性 UUID 并保留私有任务修订（无计划任务不伪造启用计划）。Host 即时运行使用原 `taskId`；运行结果与任务配置分离存储，避免结果刷新变动冻结配置修订。

## 凭据安全、网页登录与原子保存

- **内存草稿与明文披露**：手填凭据草稿仅驻留内存，凭据编辑会话绑定宿主签发的 `ClientId`、`ClientLifetime` 与当前激活（客户端退役或插件停止即清理）。登录候选严格匹配 editor、平台、nonce 与 `fieldGeneration`，仅回填仍打开的任务编辑器，未保存关闭则释放候选；恢复普通字段与手填凭据沿用原任务与凭据修订。已保存凭据默认 `keep` 与空输入：支持临时查看的本机客户端在显式确认后 24 小时内免重复弹窗（重复确认不延长有效期，不跨重启或客户端共享），单次 UI 明文显示最长 60 秒，切离、关闭或隐藏编辑器即清空；手改值会清除网页辅助认证上下文。森空岛会话设备 ID、库街区 `distinct_id` 随秘密编码入加密存储，不进入普通状态 DTO；所有敏感结构禁止普通 JSON 序列化并在释放时清零缓冲。
- **六平台登录与账号核验**：`LoginPolicies.cs` 声明五平台官方网页登录的起始页、13 个 `loginOrigins`、`interactive-login` 权限、弹窗、Cookie、Storage 与只读 JSON 规则（其中米游社、库街区、森空岛、SKPORT 由 `SdkCheckInPageActions.cs` 声明打开登录框动作，HoYoLAB 由官网直显）。米游社与 HoYoLAB 统一要求平台 v2 Cookie 认证对（可选保留 `account_mid_v2`/`ltmid_v2`），HoYoLAB 账号验证走无 `uid` 参数的当前用户接口并比对 Cookie UID（空角色列表不影响有效身份，不以公共资料接口代替）。塔吉多走原生 `loginV2` 短信/密码流程，登录会话最长 15 分钟、同客户端跨窗口共享 60 秒验证码冷却；手填原生 JSON 须含 `sdkToken`、`sdkUid`、`accessToken`、`refreshToken`、`uid`、`deviceId`（可选 `roleId`，缺 SDK 字段拒绝）。森空岛手填 APP token 采用官方 Shumei 协议兼容画像生成会话 `dId`（网页捕获真实 `dId` 优先）。
- **原子提交与设备标识**：任务编辑经 SDK `SecretDocuments` 将普通任务 JSON 与六平台秘密变更原子发布（删除仅清该任务 6 字段，排序不触秘密）；丢失响应仅凭原 `operationId` 只读核对，不重发新写；未知格式保留原字节。CN/Kuro 请求设备标识在新建编辑器生成并在保存后保持稳定，不暴露给前端 DTO。打开编辑器先查凭据状态再复核任务文档修订，运行历史由任务列表读取。

## 签到执行、副作用去重与通知

- **签到与角色去重**：各平台按官方接口状态执行常规每日签到——状态查询型接口仅在宿主授予新效果且确认未签时提交；`Unknown` 仅只读核对，`Busy` 拦截平台请求；多角色全部确认才算整游戏成功（塔吉多用社区访问令牌查角色与状态，多角色需明确选择并在提交后正向复核）。`WorkEffects` 转发 Host 签发的 activity/role 租约：同一凭据 family 与游戏跨任务排他，但按真实角色/服务器各自去重（角色 A 完成不替角色 B 报已签）；Cookie 认证对按固定顺序编码、token 保留大小写，塔吉多仅投影 SDK token/UID，自动凭据轮换须保证 `format`/`source`/`mask`/`web`/`uid`/`device`/`role`/SDK 认证对不变，仅允许 `access`/`refresh` 更新。
- **调度、停止证明与通知**：SDK handler 同时实现手动与派生日程接口（自动计划验全局配置、`OwnerTaskId` 与私有修订，手动运行允许自动计划已禁用任务）。替换最近结果前必须由 `HasStopped` 证明旧 run/attempt 写者已停；运行按钮读 Host `task.IsRunning`，未终结历史保留 `unknown`，仅按同 run/attempt/私有修订合并逐游戏缓存。通知目标取冻结目标与当前有效已选项交集，沿原 invocation 提交，通知失败保留签到结果并标通知未知。

## 前端边界与验证入口

任务页以双列卡片展示任务和计划，窄窗口改用单列。未运行的卡片显示待签到游戏，最近结果按游戏数量显示全名胶囊或紧凑方块，并附成功数、结果比例和时间。备注显示在卡片底部，超出可用宽度时滚动，悬停或聚焦可暂停。「运行记录」打开窄弹窗，最多显示最近三次运行，默认展开最新一次，可查看逐游戏结果和脱敏诊断。拖动手柄可调整顺序，也可聚焦手柄后按上下方向键调整。

登录可用性与登录授权分离：`read-state` 调用 `IExtensionDesktop.ReadClientAsync` 查询 `IsBound`/`CanCapture`（headless 缺 Desktop 端口仅显手填、不影响后台任务）；塔吉多要求原生绑定，五平台网页登录另要求捕获能力可用，实际登录动作在 Host Desktop 门禁复核。正式前端声明 19 个操作（`Read` 不带 `operationId`，`Write`/`RevealSecret`/`Desktop` 必带），在 `WaitReady` 后初始化并抑制调用方 `AsyncLocal` 流。编辑器显式代理 `ExtensionSurface` 各属性与方法，任务草稿归任务作用域，塔吉多表单与冷却归当次登录窗口；同一弹窗内支持主表单与「游戏自动签到」下钻（离开详情清空明文并取消进行中登录，返回恢复焦点与滚动位置，原生登录窗口遮盖主窗口不中断登录）；保存按钮分阶段展示保存、确认与列表刷新，丢回执自动校对。

验证入口 `tests/game-checkin/verify.py` 覆盖平台签到、浏览器登录和按任务隔离的凭据。`tests/frontend/fixture.mjs --extension game-checkin` 覆盖编辑器、徽章、窄屏卡片和最近三次运行记录。
