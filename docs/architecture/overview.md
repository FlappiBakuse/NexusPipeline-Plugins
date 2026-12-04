# 架构与职责边界

本仓库基于 Host 公开 SDK 提供 managed 服务、纯数据专项与浏览器扩展模块。核心分工清晰：插件负责维护上游软件与第三方平台的业务语义，Host 负责维护实例租约、权限策略、配置恢复与所有受控副作用。

## 从用户操作到真实效果

| 职责层 | 入口位置 | 核心边界 |
|---|---|---|
| 用户交互与草稿 | 插件 `frontend/src`、Host 公开 surface | 发出类型化意图；隐藏、取消与晚到结果严格归属当前表面 |
| 插件业务逻辑 | `Domain`、`Application` 或受限专项 adapter | 解释本插件规则，返回明确的配置提案或任务结果 |
| SDK 适配层 | managed `Host` 层、前端 `createFrontend` | 只调用公开契约，完成插件领域模型与 SDK DTO 转换 |
| Host 用例与所有权 | 配套 Host 的配置、执行、调度、秘密、媒体等 owner | 实例、writer、事务、权限与恢复事实保持唯一权威 |
| 上游与外部平台 | manifest 显式声明的程序、资源与域名 | 精确选择程序、账号、资源与有限副作用 |

managed 插件注册的能力并非无限授权，每次调用仍受当前 Host activation scope 约束；数据专项插件不含 .NET、浏览器模块或原生运行时，也不能直接启动进程或读写磁盘。

## 从加载约定定位

| 入口或生成物 | 代码位置 | 检索与验证要点 |
|---|---|---|
| managed 插件入口 | 各插件 `extension.json` 的 `managed.entryType` → `src/*Extension.cs` 或 `src/Host/*Extension.cs` | Host 反射构造；沿公开 SDK 接口追踪能力消费方 |
| 浏览器模块入口 | 各 `frontend/src/index.ts` 导出的 `createFrontend` | Host 动态导入；`activate`、`mount`、`dispose` 由外部生命周期调度 |
| MaaFramework worker | `extension.json` 的 `execution.workerEntry` → [worker/Program.cs](../../plugins/managed/maa-framework/worker/Program.cs) | 由 Host 拉起独立进程；任务执行与停止进入 [MaaTaskSession.cs](../../plugins/managed/maa-framework/src/Application/MaaTaskSession.cs) |
| 专项 adapter 拼接 | `adapter/sources.json` → [generate_adapter.py](../../tooling/generate_adapter.py) | 按序拼接共享 JS 与插件 JS；跨文件函数须在最终脚本中核对可达性 |
| 本地化资源生成 | 各插件 `locale.ts` → [localization.py](../../tooling/localization.py) | AST 提取常量生成 manifest 声明的 JSON，无需 TS import |
| 构建与发行策略 | [build_inputs.py](../../tooling/build_inputs.py)、[build-policy.json](../../tooling/build-policy.json) | 统一声明插件类型、前端模块、原生输入与默认预装选择 |
| 测试消费者与夹具 | `tests/consumers`、`tests/host-fixtures`、各 `tests/<id>` | SDK 编译、Host 显式集成输入、Node/Jint 与原生行为分别定位 |

修改 `adapter-runtime` 中的共享声明时，必须放回每个引用它的 `sources.json` 闭包中核查；C# 扩展方法按符号绑定追踪调用。公共程序集类型、SDK 接口实现与原生回调均须保留外部调用边界。

## 共享代码的提取原则

仅当存在两个及以上实际消费者且共享同一业务不变量时，才将逻辑下沉至共享层：纯协议规则归 `adapter-runtime/core`，外部框架真实共性语义归 `adapter-runtime/frameworks`，插件前端公共交互归 `plugins/managed/frontend-ui`。

共享层绝不反向导入具体插件。不同上游的任务编号、日志闭环与重试边界各自独立（例如 OkNTE 与 OkWW 的 `-t` 参数截然不同，绝不可盲目复用）。

## 数据、秘密与配置恢复边界

Host 将插件文档与图片写入 `runtime/data/plugins/<extensionId>/`，由公开 Documents 与 Images 能力管理版本、引用和发布。插件运行包与安装回执由 Host 持有，第三方凭据由专用 Secrets 能力保存。

- **普通状态与秘密**：普通数据以 Host Documents/CAS 为权威，敏感凭据以 Secrets / SecretDocuments 为权威，运行结果与任务配置分开存储。读取或解析失败绝不生成空白可写状态；遇到未知格式保留原字节并明确报错，不自动降级旧协议。前端草稿与即时设置生命周期见[状态与拥有期](../development/frontend.md#状态与拥有期)。注：上游软件自身受支持的旧版配置格式属于外部兼容范围，是否保留由支持矩阵与真实消费方决定，不凭命名含 `legacy`/`fallback` 机械判定。
- **配置同步与重试**：插件只提议配置补丁，由 Host 核对资源、修订、SHA、expected 值与操作身份并统一执行工作副本准备、停止 writer、进度采集与原现场还原。普通失败重试的活动配置由 Host 接续；专项重试只输出冻结范围内的安全子集。未知、partial 或无法证明幂等的外部提交绝不因恢复界面而自动重放；所有故障诊断码必须具备真实消费方。
- **公共 SDK 锁定**：Host 的 schema、真实 .NET/前端公共 API 与 UI 元数据为唯一权威；本仓通过 `import_sdk.py` 维护 `contracts/sdk-source-lock.json` 锁定 SDK 版本、契约指纹、原包摘要与 Host 源码快照，不在本仓重复镜像契约文件。产品版本、SDK 版本、格式版本与契约指纹各自独立管理，详见[SDK 输入](../development/building.md#sdk-输入)。构建与验证输入输出均放仓外，未提交候选记 `local-uncommitted`。

## 领域归属与首屏准备约定

- **签到结果与 Maa 冻结导入**：`GameCheckIn` 将结果文案与聚合规则下沉至 Domain 层，与运行结果模型共存，供运行回读、通知摘要与 Application 效果门禁共用（受理、提交与确认留在 Application 与 Host 适配层）。`MaaFramework` 的 `MaaProjectImport` 及 MFA/CFA 解析器归属 Domain 的冻结输入编译层，通过 `MaaSourceSet` 解析已捕获字节与明确实例（Application 负责发现、资源捕获与运行编排，编译探针只依赖 Domain 源码范围）。
- **插件资源与事件驱动同步**：Host 安装证明随激活拥有期复用；壁纸、活动与签到前端由事件订阅与可见性驱动刷新，首次显示与重连同步状态，无变化时不重复发布或轮询，隐藏或卸载立即取消请求与订阅。活动初始化仅加载已订阅源（未选源在勾选时加载）。前端 `activate` 预读默认只读数据与本地缓存，`mount` 等待首轮渲染（采用与页面可见性无关的独立 Blob 解码，不等待外部网络图片或触发业务动作），总预算 30 秒。
- **元数据、图标与模拟器声明**：概览卡片贡献（标题、说明、布局键、默认显隐与顺序）与插件图标（manifest `icon`）均由各插件自行声明，Host 不硬编码插件名单或优先级。模拟器插件通过 provider 声明厂商发现、枚举、实例目录与启停命令（`EmulatorSupport` 维护自有厂商标识与证据编码，MuMu 归 Host，Host 集成夹具位于 `tests/host-fixtures/storage/emulator-inventory.json`），默认预装选择与 Maa 原生输入由 `tooling/build-policy.json` 与 `tooling/build_inputs.py` 维护。
