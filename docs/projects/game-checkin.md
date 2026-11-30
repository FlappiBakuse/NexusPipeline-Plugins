# GameCheckIn 0.5.0

目标 Host 0.18.0 / SDK 0.1.0。插件维护平台任务、请求协议、角色与响应策略、内存凭据编辑；Host 维护调度 occurrence/run/attempt、持久副作用去重、秘密原子发布和原生客户端身份。

| 平台 | 游戏代码 | 范围 |
| --- | --- | --- |
| 米游社 cn | gi / hsr / zzz / bh3 | 原神、星铁、绝区零、崩坏3 国服 |
| HoYoLAB os | gi / hsr / zzz / bh3 | 对应四款国际服 |
| 森空岛 skland | ak / endfield | 明日方舟、终末地 |
| SKPORT skport | endfield | 终末地国际服 |
| 库街区 kuro | ww / pgr | 鸣潮、战双 |
| 塔吉多 tajiduo | nte | 异环 |

纯业务组件已实现 14 组合校验、多任务、每任务 30 个星期/本地时间计划、顺序编辑与删除投影，最终配置派生日程总数不得超过 4096。任务名称去除首尾空白后按不区分大小写保持唯一。每个计划使用业务 taskId 与 scheduleId 派生的确定性 UUID，保留私有任务 revision 并可反查原任务；无计划任务不伪造启用的计划。Host 即时执行使用原业务 taskId。运行结果独立于任务配置，避免结果刷新改变已冻结的私有配置修订。

手填凭据草稿仅驻留内存，凭据编辑会话使用宿主签发的 ClientId、ClientLifetime 与本次 activation 绑定。客户端退役或插件停止会清除相关资源。登录候选匹配 editor、平台、nonce 与 fieldGeneration，只交给仍打开的任务编辑器。未保存就关闭任务编辑器时释放登录候选。恢复普通字段和手填凭据时仍沿用原任务和凭据 revision。编辑器及候选有容量上限。保存预留明确 keep/set/clear，检查秘密基线 revision；预留失败释放新值，提交成功关闭对应草稿。显示凭据须当前客户端确认，手改值清除网页辅助认证上下文；显示确认最长 24 小时，重复确认不延长有效期，不跨 Host 重启或客户端共享。

森空岛会话设备 ID、库街区 distinct_id 与秘密值一起编码给加密 owner；普通状态不返回这些字段。敏感材料、捕获与秘密变更禁止普通 JSON 序列化，释放时清除自有字符缓冲。候选还须经过固定官方当前账号响应核验，不能仅靠捕获到 Cookie 保存。

`LoginPolicies.cs` 提供固定起始页、允许 origin、popup、cookie domain/path/name、localStorage 与只读 JSON 捕获规则。五个平台沿原生 WebView 桥；塔吉多使用短信/密码与原生 JSON。浏览器/远程仅手填。米游社、库街区、森空岛和 SKPORT 通过 `SdkCheckInPageActions.cs` 声明打开登录界面的入口，SKPORT 依次打开头像菜单和唯一登录项。HoYoLAB 由官网展示登录界面。HoYoLAB 当前账号验证使用无 uid 参数的固定当前用户接口，要求响应 UID 与 Cookie UID 一致；空角色列表不影响已认证身份。公共用户资料查询不能作为登录有效证明。

各平台按官方接口的状态和回执处理签到。状态查询型接口在宿主授予新效果且状态明确未签时请求提交许可。未知效果只读核对，Busy 状态拦截平台 HTTP 请求。多角色均确认后才算整游戏成功。塔吉多使用登录时保存的社区访问令牌查角色与今日状态。未知活动继续只读核对。角色或签到状态接口拒绝认证时提示重新登录。多角色需要明确选择，提交后须经正向复核才确认成功。签到范围限于常规每日签到。

正式 WorkEffects 适配只转发 Host 签发的 activity/role lease，核对当前真实 business task owner，拒绝外来 ID、状态篡改或将活动当角色提交。Host 从实际秘密版本调用纯身份投影：Cookie 的固定完整认证对按固定次序编码，token 保持原始大小写；辅助网页设备与来源不参与 family。塔吉多只投影 SDK token/UID，轮换必须保持 format、source、mask、web 及 uid/device/role/SDK 认证对不变，仅允许合法 access/refresh 变化。

米游社和 HoYoLAB 的网页登录、手填和运行身份统一要求该平台的 v2 Cookie 认证对。网页登录要求同一域同时有 token 和账号字段，并核对官方当前账户。已保存 Cookie 可整段粘贴到同一平台。可选的 `account_mid_v2` 和 `ltmid_v2` 随捕获值保留。

任务编辑调用正式 SDK SecretDocuments，将普通任务 JSON 和六平台秘密变更发布为一个事实。删除仅清除该业务任务的六个字段，排序没有秘密变更。丢失响应仅查询原 operationId，核对原文档摘要与提交 revision；无法确认时保留草稿并返回未知，不生成新写入重试。未知文档或秘密格式保留原字节，不能把读取失败当成空值。CN/Kuro 请求设备标识由新任务编辑器生成，成功保存后保持稳定，不进入前端任务 DTO。

塔吉多社区登录使用 loginV2 和 SDK token/UID，原生角色查询使用 AuthorizationV2，游戏签到使用 Authorization。社区 refreshToken 可以为空。手填原生 JSON 必须包含 sdkToken、sdkUid、accessToken、refreshToken、uid、deviceId，可附 roleId。缺少 SDK 字段时拒绝保存和运行，可重新登录并主动替换原凭据。原生认证密码及验证码仅在本次请求中使用。登录会话最多 15 分钟，同客户端跨窗口共享 60 秒验证码冷却。森空岛手填 APP token 使用官方 Shumei 协议兼容画像生成会话设备 ID；网页捕获的真实会话 dId 优先并随秘密保存，不把兼容画像当成本机硬件检测。

`tests/game-checkin/verify.py` 分别记录纯源码/模拟网络策略、正式 SDK 适配及原包入口的验证回执。范围包括任务/计划、风险门禁、角色、捕获候选身份、编辑取消/代次/客户端隔离、输入保留与披露期限、未知提交、HTTP 边界、凭据轮换及设备编码。生产前端的 Edge 夹具覆盖普通/秘密草稿、计划、关闭重开、显式取消和原操作核对。正式前端适配声明 19 个操作，Read 不携带操作 ID，Write/RevealSecret/Desktop 必须携带；状态读取等待同一初始化任务，读取失败保留错误。scope 组合在 WaitReady 后初始化，抑制原调用的 AsyncLocal 流，停止时清除草稿并排空初始化。

登录可用性与动作授权分开：read-state 通过正式 IExtensionDesktop.ReadClientAsync 读取当前客户端的 IsBound/CanCapture，不调用需要 Desktop 执行权的 RequireClientAsync。headless 的 Desktop 端口缺失时仅显示手填，登录动作明确拒绝，不影响手填凭据与后台任务。塔吉多要求实际 native 绑定；五个平台的网页登录还要求捕获 owner 可用。真正登录动作仍在 Host Desktop 门禁下重新核对，不能用 IsLocal 或全局桌面进程在线状态代替。

正式 SDK handler 同时实现即时任务元数据与派生日程接口。自动计划检查全局配置、OwnerTaskId 和私有任务修订；手动运行检查私有修订，允许自动计划已禁用的任务。无修订入口明确拒绝，执行身份和冻结日期必须来自真实 Host 背景上下文。替换最近结果前，必须由 HasStopped 证明旧 run/attempt 写者已经停止，缓存成功不构成证明。运行按钮取 Host 的 task.IsRunning，每个未终结历史 run 独立保留 unknown；只按相同 run/attempt/私有修订合并逐游戏缓存。通知列表读取现役 owner 的启用和配置齐备状态，保留不可用身份供编辑，执行目标只取冻结目标与当前有效已选项的交集；配置齐备不代表外部可达或送达。手动与计划结果均使用原 invocation 提交通知，受理失败保留签到结果并标记通知未知，不重复签到。

副作用按真实角色/服务器各自去重：同一凭据 family 和游戏保持排他协调，一个任务完成角色 A 不能把另一个任务明确选择的角色 B 当成已签。已确认角色保留 confirmed，未知角色只能只读对账。Taji 的 roleId 不属于 family，但自动凭据轮换也不得改变 roleId。

正式入口已注册 checkin 业务 provider，并接入同一 scope 服务与独立页面。五平台官方隔离捕获已接正式 Desktop SDK，独立声明 13 个 loginOrigins 与 interactive-login 权限；完整同域条件组、精确字符/相等约束、当前账号验证后才接受候选。SDK 草稿转换后销毁，未知选择器拒绝；取消、客户端退休和 scope 停止等待真实捕获任务的 cleanup 返回。无实际捕获能力时保持手填。分钟调度使用派生计划的 OwnerTaskId 关联业务任务，通知经过现役队列，只投递明确选择的有效目标。



已保存凭据默认 keep 和空草稿。用户点击眼睛时，本地客户端查询当前编辑会话的确认状态，有效时直接请求显示。确认到期后重新弹窗，取消时不授予权限或读取凭据。远程编辑可明确清除或输入新值。确认绑定当前客户端及插件激活，24 小时内有效。单次 UI 明文最长 60 秒，关闭或隐藏编辑器时清除。

编辑器显式代理 ExtensionSurface 的 element/context/scope/drafts/signal/visible/onVisibilityChanged/setAppearance，保留实时 getter 与原接收者。任务字段、手填凭据和待确认发布归任务草稿作用域。塔吉多的手机号、密码、验证码、登录方式和冷却提示归当次登录窗口，关闭或取消会同步清空并使迟到结果失效。Edge 夹具覆盖关闭重开、秘密默认遮罩、登录取消与迟到结果、未知保存沿原操作核对及订阅释放。

任务编辑器在同一个弹窗内提供基本字段、定时列表和“游戏自动签到”详情。游戏、凭据与通知共用任务草稿和凭据编辑会话。历史记录仅追加当前弹窗的导航身份，浏览器后退和前进限定在仍存活的编辑器内。离开详情时清除可见明文并取消进行中的登录，回到主表单时恢复入口焦点和滚动位置。原生网页登录窗口遮盖主窗口时继续运行。
