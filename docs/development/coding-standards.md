# 性能优先编码与校验边界规范

本规范与 Host 仓 [性能优先编码与校验边界规范](https://github.com/FlappiBakuse/NexusPipeline/blob/next/docs/development/coding-standards.md) 一致，确立本仓全部 managed 插件、专项适配器、`adapter-runtime`、Worker 与浏览器模块的最高工程优先级：**业务代码以性能为最优先（低配机友好、零干扰游戏与脚本运行），仅在绝对必要的边界加入校验，严禁银行级过度防御**。

## 一、核心原则

1. **只守插件自身边界，不重复 Host 已完成的防御**：Host 已在控制面、配置入库、权限策略、原子存储、DPAPI 秘密与 Job 进程管理层完成边界保障；插件严禁在内部再叠加一层重复校验、全量哈希、自建物理 journal 或全量盘点。
2. **热路径零多余磁盘 I/O 与零忙等轮询**：执行期、观察流、实时预览与空闲后台禁止重复读盘、整树复制、全量内容哈希或短周期定时器轮询；统一采用事件驱动、精确到期休眠与按修订缓存。
3. **前端与 Worker 资源严格有界、不可见即停**：预览图片、订阅与在途请求绑定当前 scope 并立即取消/释放；页面不可见或收起时停止倒计时与轮播定时器。

## 二、插件侧必须保留的底线边界

以下校验与保护属于绝对必要，任何性能优化均不得削弱：

1. **只消费公开 SDK**：不导入 Host 私有实现，不绕过权限策略、Documents/CAS 或秘密专用端口。
2. **上游配置原字节与 CAS 并发保护**：专项发现与补丁保留未知任务与上游原字节；编辑/保存坚持 revision/CAS 冲突拦截，防止隐藏后或外部修改导致的静默覆盖。
3. **Unknown / Partial 副作用只读核对**：签到、上游执行或提交返回未知/部分完成状态时只做只读核对，禁止盲目自动重放。
4. **秘密与凭据隔离**：凭据仅经秘密专用端口和内存保护区处理，明确区分 `keep`/`set`/`clear`，绝不进入普通 DTO、普通托盘草稿、日志、截图或浏览器存储。
5. **可执行载荷与原生生命周期安全**：对真正执行的 `program-input`（pretask、agent、解释器、原生 DLL）在加载点核对所选版本；保持原生回调排空与 Worker Job 家族完整停止。
6. **前端 Scope 与晚到结果隔离**：订阅、取消、幂等提交、单源发布与晚到响应均绑定所属 scope，防止旧请求覆盖新状态或泄漏 Object URL。

## 三、本次全面治理暴露的插件侧过度防御反模式与禁令

以下 6 类问题均来自双仓全面治理中实际定位并清理的插件侧过度防御，后续开发与维护严禁重演：

### 1. Jint 专项脚本内手工逐字符重扫 JSON
- **历史问题**：`adapter-runtime/core/strict-json.js` 在 Jint 内用 JS `while` 循环逐字符扫描完整配置文本后再调用 `JSON.parse`，在大型上游配置发现与计划编译时带来显著 CPU 与 GC 放大。
- **编码规范**：外部配置文件的重复键、深度与格式边界检查由 Host 在首次接收外部字节时一次完成；专项适配器内 `strict-json.js` 只做轻量尺寸保护后直接调用原生 `JSON.parse`（JSONC 保留安全的注释与尾逗号剥离，避免误伤字符串字面量内的 `//` 或 `/*`）。

### 2. 只读资源树经 IPC 分块搬运、双遍 SHA-256 与千级句柄锁定
- **历史问题**：`maa-framework` 将数百 MB~1 GB、数千文件的只读 `resource/` 资源树按 128 KiB 分块经 IPC 复制到临时目录并算第一遍 SHA-256，随后 `MaaInputLease` 再次全量重读算第二遍 SHA-256 并长持全部文件与目录句柄。
- **编码规范**：
  - 普通只读资源树直接由 Worker 原地只读加载（Host 仅传递已校验的源根目录与相对路径集合），仅将运行输出与可写配置写入轻量临时工作目录。
  - 仅对实际执行的 `program-input` 可执行程序与原生 DLL 在加载点做版本校验；严禁为防运行期外部改文件而复制整棵只读资源树或长持全量文件/目录句柄。

### 3. 高频忙等轮询与常驻定时刷新
- **历史问题**：`maa-framework` 的 `MaaProgramProcess` 以 10ms 循环轮询 pretask 进程状态；`game-activities` 后台按 30s 固定间隔常驻轮询；活动前端卡片在可见时挂 250ms 定时器轮询轮播进度。
- **编码规范**：
  - 子进程退出、取消与超时统一使用内核/异步事件等待，禁止 `Task.Delay` 短周期轮询。
  - 后台调度与活动抓取改按最早 `NextCheckAt` 与实际业务边界（如活动起止窗口）精确休眠，由事件或配置变更唤醒。
  - 前端轮播与倒计时改为单次剩余时间 `setTimeout`，页面不可见或收起时立即清除定时器。

### 4. 围绕 SDK 叠加重复交叉校验与每次读状态全量枚举
- **历史问题**：`game-checkin` 读取凭据前后执行两次 `GetStateAsync` 交叉比对修订；`custom-wallpaper` 每次读取设置状态都调用 `Images.ListAsync` 全量枚举全部壁纸文件并逐项核对字节数。
- **编码规范**：
  - 直接消费 Host 提供的单次原子读取接口（如一次返回内容、凭据标识与修订），取消前后二次交叉查询。
  - 托管插件在内存中缓存当前已加载设置，并在写入或外部变更事件时刷新；遵循“先写文件、后原子发布引用”即可，禁止在只读状态查询中全量遍历文件清单。

### 5. 观察流与实时画面的重复读盘或冗余重编码
- **历史问题**：运行期观察或实时预览若绕过增量流重复全量重读日志文件，或在客户端/插件重复解码重编码高分辨率帧，会直接冲击游戏帧率与内存。
- **编码规范**：8 个专项适配器只消费 Host 推送的增量观察帧，不重复读取历史整文件；图片预览限制在途请求数量，隐藏、切换或卸载时立即中止请求并释放 Object URL。

### 6. 在插件内自建冗余持久状态机或内部 Schema 求值
- **历史问题**：在插件自身缓存或私有文档读写路径上叠加物理 journal、多遍文件哈希或运行时 Schema 求值。
- **编码规范**：插件配置与运行摘要通过公开 SDK 读写可读 JSON，只在外部网络响应、外部导入或用户输入边界做一次强类型解析与必要字段检查；内部已解析对象与本地缓存读写不做二次 Schema 求值与往返比对。

## 四、新增校验前的四问自检清单

1. **这是外部不可信输入（上游配置、远程 API 响应、用户表单、可执行载荷），还是已受控的内部/SDK 数据？** 已由 Host 或前序边界验证的数据禁止重复校验。
2. **它防的是真实上游异常、CAS 冲突或不可逆副作用，还是极低概率的理论极端？** 非底线边界不得引入常态化开销。
3. **能否用 SDK 原子接口、内存修订缓存、事件唤醒或原生解析替代？** 禁止手写字符循环、多次交叉查询、全量文件枚举与短周期轮询。
4. **它是否会在游戏运行、后台空闲或界面浏览时造成持续 CPU / 磁盘 I/O / 内存 / 句柄占用？** 若会，必须改为按需或事件驱动，或直接移除。

## 五、插件校验边界速查表

| 场景 | 准许做法（性能优先） | 明确禁止（过度防御） |
|---|---|---|
| 上游脚本配置解析（专项） | Host 边界一次校验；适配器内轻量尺寸检查 + 原生 `JSON.parse`（JSONC 安全去注释） | Jint 内手写 `while` 逐字符重扫完整 JSON |
| Maa 只读资源与可执行输入 | `resource/` 原地只读直连；`program-input` 加载点核对版本 | IPC 分块复制只读资源树、双遍 SHA-256、千级句柄锁 |
| 凭据与插件设置读取 | 消费 SDK 单次原子读接口；内存缓存当前设置并在变更时失效 | 前后两次 `GetStateAsync` 比对、每次读状态全量 `Images.ListAsync` |
| 子进程等待与定时刷新 | 异步事件等待；按最早 `NextCheckAt` 精确休眠 | 10ms 进程轮询、30s 无差别常驻轮询 |
| 前端预览、倒计时与轮播 | 绑定 scope、`AbortController`、单次剩余时间 `setTimeout`、隐藏即停 | 250ms/1s 常驻轮询、隐藏后继续请求、泄漏 Object URL |
| 托盘草稿与并发编辑 | 普通草稿保留修订号，保存前做一次 CAS 冲突提示；凭据仅驻内存不落盘 | 把凭据写入普通草稿/本地存储，或每次击键全量序列化写盘 |

## 六、自动化 Lint 规则映射与 LLM 时代工程原则

运行 `python -B tooling/source_checks.py` 检查版本和源码。运行 `python -B tooling/source_lint.py` 可单独复验 Lint。TypeScript 语法在前端构建阶段另行检查。

本仓启用 `enforcePluginsSdkOnly: true`。插件 C# 代码使用公开的 `NexusPipeline.Extensibility`，前端使用 `@nexuspipeline/extension-sdk` 或本仓 `frontend-ui`，专项适配器复用本仓 `adapter-runtime`。禁止通过项目引用、私有命名空间或相对导入访问 Host 内部实现。

| 规则 ID | 命中条件 | 整改方案 |
| --- | --- | --- |
| `DEF_NO_BANNED_ARCHETYPES` | 文件名命中已禁用的防御性结构或生成物。 | 删除冗余结构，复用 ConfigurationDocument 或 DatabaseConnections。 |
| `DEF_NO_VERIFY_TREE_RESCAN` | 写入路径调用 VerifyTree 重新扫描资源树。 | 复用事务开始时捕获的配置快照及文件元数据。 |
| `DEF_FILE_LINE_BUDGET` | 手写文件超过 800 个物理行。 | 沿现有业务职责拆分源码，保持入口和资源生命周期清晰。 |
| `DEF_NO_RUNTIME_JSON_SCHEMA` | 命中运行期 JSON Schema 校验或依赖声明错误。 | 使用 BoundedJson、StrictJson 或 DTO 的显式字段校验。 |
| `DEF_NO_ROUNDTRIP_DEEP_EQUALS` | 将 JsonSerializer.Serialize 用于往返判等。 | 直接比较类型化字段，或对已有 JsonNode 使用 JsonNode.DeepEquals。 |
| `DEF_SQLITE_TABLE_LOCK` | CREATE TABLE 超出已登记的 SQLite 表归属或额度。 | 复用 NexusStateSchema.sql 中现有表及 DatabaseConnections 事务。 |
| `DEF_NO_SQLITE_HOT_CHECK` | 在数据库检查入口以外运行全库 PRAGMA 检查。 | 通过 DatabaseInspection 执行维护检查，业务路径查询所需记录。 |
| `DEF_NO_OS_HANDLE_SPREAD` | 原生句柄 API 或物理身份逸出底层资源所有者。 | 通过现有文件、流或 Storage/Files 的所有者接口访问资源。 |
| `LLM_NO_SILENT_CATCH` | 空 catch 吞掉未限定的异常。 | 捕获具体可恢复异常，或将错误交给现有失败处理（如控制面 ControlErrors）。 |
| `PERF_SHA256_HOT_PATH_GUARD` | 变更检测热路径调用 SHA256。 | 使用 ConfigFingerprint 或 XxHash64 进行非安全用途的变更检测。 |
| `PERF_NO_BUSY_POLLING` | Thread.Sleep 阻塞线程等待。 | 等待现有完成信号，或使用可取消的 Task.Delay。 |
| `PERF_NO_WRITETHROUGH_OR_FSYNC` | WriteThrough、Flush(true) 或 FlushFileBuffers 强制落盘。 | 使用普通缓冲写入，或复用 DatabaseConnections 的现有持久化事务。 |
| `PERF_NO_FRONTEND_POLLING` | setInterval 引入固定间隔前端轮询。 | 通过公开 SDK 订阅事件，按修订刷新视图并在卸载时取消。 |
| `PERF_NO_NAMED_MUTEX` | 创建 Mutex 超出安装器的进程互斥边界。 | 复用进程内同步原语，安装器复用 InstallerRuntimeGate。 |
| `PERF_NO_SQLITE_UNSAFE_PRAGMA` | PRAGMA 关闭同步保障或使用易失日志模式。 | 复用 DatabaseConnections 配置的连接和事务。 |
| `DEF_LINT_ALLOW_LOCK` | lint-allow 规则、路径、事由、绑定或额度超出授权。 | 按触发规则的替代方案改写，并移除对应无效标记。 |
| `TEXT_FORMAT` | 源码文本格式无效。 | 使用无 BOM 的 UTF-8 和 LF 保存文件，移除 NUL 并补齐文件末尾 LF。 |
| `PYTHON_SYNTAX` | Python 源码语法无效。 | 按仓库支持的 Python 语法修复报错语句及其上下文。 |
| `PERF_NO_GC_COLLECT` | 显式触发 GC 或阻塞等待终结器。 | 使用 using 或 await using 确定性释放资源，热路径复用 ArrayPool<byte>。 |
| `LLM_NO_UNFINISHED_STUB` | 生产路径主动抛出 NotImplementedException。 | 完成领域用例，按现有结果契约返回明确的失败状态。 |
| `SEC_NO_BROWSER_SECRET_STORAGE` | 浏览器存储访问了明确的敏感字面键。 | 通过公开 SDK 提交凭据，前端保留状态字段。 |
| `ARCH_PLUGINS_SDK_ONLY` | 插件依赖了公开 SDK 及仓内共享模块以外的源码。 | C# 使用 NexusPipeline.Extensibility，前端使用 @nexuspipeline/extension-sdk 或仓内 frontend-ui。 |
| `PERF_NO_SYNC_OVER_ASYNC` | 同步阻塞等待异步任务完成。 | 沿调用链传递 async/await 与 CancellationToken，或向现有异步队列派发。 |
| `PERF_NO_NONSECRET_ZEROMEMORY` | 在已登记的安全或凭据清理边界以外调用 CryptographicOperations.ZeroMemory。 | 普通缓冲区复用 ArrayPool<byte> 或正常回收，凭据交由其 SDK 或进程边界的资源所有者处理。 |

Jint 解析边界、重复 I/O、控制流嵌套、源码内聚和公开导出仍需人工审查。

### 被拦截后标准处理三步法

1. 阅读首行的文件位置和规则 ID，再核对诊断中的原因及命中值。
2. 按替代方案修改责任源码。禁止新增 `lint-allow`、放宽策略或手改 Host 工具镜像来绕过拦截。确需新例外时，先说明具体边界并取得用户授权。
3. 执行诊断中的复验命令。暂存后运行 `python -B tooling/source_lint.py --index`，确认本次提交的内容通过。
