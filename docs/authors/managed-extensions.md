# managed 扩展开发

managed 插件只消费 Host 公开 SDK，代码统一按 `Domain`、`Application`、`Host` 三层职责组织。修改前先定位对应的产品任务与直接代码 owner，再动相应层。

## 六个插件的职责分布

| 插件 | Domain 业务规则 | Application / Host 组合与适配 | 前端模块 |
|---|---|---|---|
| `custom-wallpaper` | 图片选择、轮换与显示效果 | 服务编排及 Host Documents / Images | `frontend/src` |
| `emulator-support` | 厂商实例识别与固定命令策略 | `context.Emulators` provider 与 Host 类型化端口 | 无独立前端 |
| `game-activities` | 订阅、时间解析、缓存与刷新策略 | `ActivityCoordinator`、`SdkActivityPorts` | 概览卡片与设置 |
| `game-checkin` | 平台、游戏、角色、任务、计划与提交状态 | Host effect、SecretDocuments、Desktop、通知 | 签到页面与凭据编辑 |
| `live-screenshot` | 当前任务实时预览呈现范围 | `current-task` provider 与 Host 采集 owner | 运行预览区 |
| `maa-framework` | 项目编译、选项合并与执行语义 | compiler、独立 worker 与 Host 目标端口 | 脚本与绑定编辑器 |

具体目录结构以各插件实际源码和 `extension.json` 为准，不要为了迎合表格形式而硬造空抽象层。

## SDK 使用与生命周期

扩展激活入口仅注册实际提供的能力，所有注册均绑定当前 `activation scope`。任何后台任务都必须具备明确的取消信号与异常接收方；停用、卸载、客户端退役、表面隐藏及晚到结果均须严格服从既有 owner 边界。异步回调不得解析 Host DI 容器，也不得继续使用已撤销权限。

现有 SDK 端口足以表达需求时不新增接口；确有能力缺口时，须先在任务中明确真实生产消费者、缺失能力与最低验证证明，再同步更新 Host 权威 schema/SDK，严禁在插件侧手写假 Host DTO 凑编译通过。前端草稿、敏感输入与即时设置规范见[状态与拥有期](../development/frontend.md#状态与拥有期)。

## 状态持久化、外部副作用与错误边界

- **普通状态与秘密**：普通状态通过 revision/CAS 更新，秘密通过 `keep` / `set` / `clear` 与任务配置原子提交。读取失败绝不降级为空状态，用户显式清除与留空保留必须严格区分。
- **签到幂等与错误分类**：签到提交后结果未知时只做可验证的只读核对，`Busy` 态拦截重复提交。不要为了保留未知副作用而将空引用、持久化失败或解析不变量一概标成 `transport_error`：网络错误归网络类，内部故障保留安全 `phase`/`errorId` 与可追踪原因（严禁打印凭据或响应秘密）。通知发送失败保留签到结果，不重签补偿；活动刷新失败可保留旧缓存，但须清晰呈现最近成功时间与当前失败状态。
- **活动并发刷新**：`SdkActivityPorts` 与 `ActivityCoordinator` 对文字活动源实施最多 4 路并发与单请求超时预算，保持同源去重、订阅代次、晚到丢弃、手动冷却、失败退避与逐源提交。无需另建通用任务调度库，只需用“慢源与快源并行互不阻塞”以及“订阅变化后旧响应不覆盖新设置”等受控场景验证产品承诺即可。
- **精准处理异常边界**：仅调整确有吞失信息问题的捕获点，确保网络失败、协议不支持、持久化失败与内部错误各自进入对应诊断路径；不新增无消费方的错误码，也不要全仓盲删 `catch`（原生回调、插件隔离、取消收口与定时末端均需合理兜底）。

## Maa 原生边界与模拟器 Provider

- **MaaFramework**：独立 worker 负责任务资源、原生回调排空、Agent 进程族、目标身份与输出归档的单一归属。未经对应任务授权，不扩设备方法、不增 DLL 搜索路径、不把项目 JSON 中的 PID/路径当作权限。仅改 UI 按钮或普通任务参数时无需加载 Maa 原生库，只有改动 worker、原生生命周期或原包闭包时才把对应原生验证纳入计划。
- **EmulatorSupport**：provider 的 `Layouts` 声明安装发现与枚举参数，`Describe` 提供所选目标的实例目录候选（仅限相对已核验安装根或实例引用配置文件，由 Host 解析物理路径并冻结）与启停命令（仅限已绑定控制工具）。配置记录 extension/provider 身份，执行期继续绑定同一注册。雷电 14 与 BlueStacks Desktop 16 规则归 `emulator-support`，MuMu 归 Host。

## 面向产品假设的测试原则

测试应验证最终持久结果、外部发送范围、未知结果不重放、账号隔离、停用后零活动及并发上限等产品承诺；避免把内部精确写入次数、特定私有类名或对象引用身份写成脆弱断言。验证优先选取受改插件的最小现役入口，仅在公开契约或宿主副作用受影响时升级单条集成链，不以全平台真机签到、全模拟器安装或全量 Maa 项目作为日常默认门槛。执行顺序见[定向验证](../development/validation.md)。

代码参考：[ActivityCoordinator.cs](../../plugins/managed/game-activities/src/Application/ActivityCoordinator.cs)、[GameActivitiesExtension.cs](../../plugins/managed/game-activities/src/Host/GameActivitiesExtension.cs)、[PlatformCheckIns.cs](../../plugins/managed/game-checkin/src/Application/PlatformCheckIns.cs)。
