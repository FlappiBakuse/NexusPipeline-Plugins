# MaaFrameworkDriver 0.5.0

面向 Host `0.18.0` / SDK `0.1.0`。本插件负责 Project Interface（PI）编译、多客户端配置来源映射、浏览器编辑投影与独立 worker 任务执行；物理来源准入、冻结发布、进程/窗口身份与执行预算统一归 Host 维护。编译器不访问任意路径、不拉起项目程序，也不自动安装运行库或 Python 依赖。

## PI 读取与四类客户端来源

`MaaSourceSet` 接收冻结内存文件、相对路径、SHA-256 与来源身份（先复制字节再核验摘要），单文件上限 8 MiB，闭包总计上限 32 MiB / 128 文件；JSONC 支持 BOM、注释与尾逗号，拒绝重复键、非法空容器逗号、路径逃逸、大小写别名、缺失 import 与循环引用。每次编译或导入使用独立读集，发现其他实例不污染当前来源摘要。完整 PI 保留任务、选项、全部 `case`/`pipeline_override`、分组、设置、预设、`pretask` 与 Agent 声明；多个 interface 或同名来源实例均须明确选择，不以显示名作身份。

| 客户端来源 | 配置文件与身份 | 语义规则 |
|---|---|---|
| MXU 2.8.0 | `config/mxu-*.json`（具名项目）或 `config/mxu.json`，schema 1.0，所选 `instance.id` / `task.id` | 校验控制器启用缓存一致；`pretask` 与正式任务分离，保留顺序与独立选项；后导入选项替换 |
| MFAAvalonia 2.16.4 | `config/instances/<id>.json` 或明确旧共享实例 | 按「局部非 null → 实例前缀 → default 前缀 → 无前缀全局」继承，不回写全局；字段补丁合并；删除历史阻止默认任务复活 |
| MFW-PyQt6 / CFA 4.10.3 | 显式 `config_list`、`bundle` 与 `item_id` | 仅取已保存可见设置，深层合并，保留分支/子选项、数值转换与关闭的 speedrun 元数据 |
| MaaPiCli 5.14.3 | `config/maa_pi_config.json` 来源序号 | 同名/同参任务保持独立 occurrence，保留各级保存选项，既有键优先 |

上述为锁定框架源码的配置规则，不代表具体项目发行包内置各组件最新版。`CountdownAction` 与 `TimedWaitAction` 仅接受精确 Custom action 形态与有界参数作为技术步骤保留；已启用的未知动作、shell、等待型外部启动、嵌入 Agent 与未映射 ADB 方法明确拒绝；未启用的 `SoftwarePath` 与前置动作不触发启动。

## 语义编译与受控选项展开

`MaaSemanticCompiler` 在内存中生成完整语义计划（不执行原生库或 Agent）：

- **选项展开与安全限制**：普通 PI 按 `global → resource → controller → task` 层级覆盖，checkbox case 按声明顺序合并（未激活选项不生成参数）；MFA 仅展开当前控制器、资源与选中 case 的子选项，同层按名处理一次（多分支同名取首次有效保存值）。输入占位符按声明字段字面替换，不二次扫描结果，也不触碰 Agent 识别引用或正则量词花括号；快捷键仅限固定 Win32/ADB 码表；拒绝执行 PI 内任意正则、脚本或表达式；密码输入交由 Host 受保护输入 owner 按 `keep`/`set`/`clear` 管理，普通预览绝不返回明文。选项循环、深度、展开次数与总重复次数均有界。
- **运行库与外部文件映射**：若项目声明了 Agent 或程序前置步骤但尚未选择原生运行库，配置仍可保存和预览，编译结果携带运行库诊断并置 `CanExecute=false`。绑定编辑器保存 `Runtime.NativeDirectory`、`Runtime.Executables` 与 `Runtime.Directories`（程序名须精确匹配 `child_exec`/`exec`，路径相对脚本根，最多 32 个程序与 32 个附加目录），与配置导入独立，由 Host 冻结时校验。
- **冻结输入与消费**：`MaaProjectInputs` 经 SDK 项目端口以 ≤ 128 KiB 分块读取并校验资产（完整 PI 不进普通 Jint 帧）；`MaaRuntimePlan` 基于绑定的完整 PI/profile 重建 semantic 并校验一致，任务选择只认启用的独立 occurrence ID。

## 编译资产图、挂载核验与公开编辑投影

扩展激活仅注册 `IProjectCompiler`（`compilerId="project"`，任务会话归独立 worker）。`MaaProjectCompiler` 通过 `ISelectedSource` 有界读取（128 文件 / 8 MiB / 32 MiB / 128 目录 / 4,096 成员），支持 `MaaProfileDraft` 应用明确编辑与预设并保留未编辑进度与继承关系。

- **私有编译闭包（`MaaCompilationBundle`）**：将完整 PI 页图、导入 profile（含 `SourceSnapshot`、每行 `Origin`/`Inheritance` 与 `configurationBindings`）、来源读集与语义计划绑定为闭合无孤儿资产图（总计 ≤ 32 MiB，超限拒绝，不截断也不抬高 Jint 限额）；执行 JSON 上限 262,144 字节，以精确 JSON pointer/SHA 引用大 artifact（例如 2,360,901 字节的单文件 `DeliveryJobs` 不直接进入 raw Jint）。`ResourceTrees` 按语义顺序去重声明最多 8 个相对只读资源目录（编译仅观察资源根和 pipeline 的直接成员）。`Compile` 启动前严格核对 `ISelectedSource.Configurations` 实际保存 mount（包括 MFA `appsettings`/全局配置与 CFA `multi_config`），不回退未保存磁盘文件，元数据变化或同字节不同修订均拒绝。业务设置阻断执行时返回 `CanExecute=false` 与 `blockingDiagnostics` 同时保留完整只读资产（源码/身份/预算错误则直接拒绝）。MFA 原生无 ID 的局部 `TaskItems` 使用内部冻结 index 映射（继承/缺失/默认任务须先 materialize 再重发现）。
- **公开浏览器投影（`PreviewIndex="editor-index"`）**：512 KiB 以内的编辑 JSON 直接由索引承载。更大的 JSON 经索引声明的有序资产传输，每项为 ≤ 64 KiB 的 JSON 字符串，包含按 Base64 封装的 UTF-8 片段。投影保留编辑 schema、受支持选项、翻译文本、occurrence 身份与脱敏诊断，隔离 `SourceSnapshot`、原始 pipeline、Agent/exec 参数、密码默认值与未知敏感扩展。绑定和脚本共用 `MaaEditor`，脚本采用自己的授权。草稿和秘密由 SDK 草稿作用域管理，保存通过项目端口以修订号提交。

- **首次读取绑定项目**：选择发现的来源后，「读取项目」与「只读执行预览」可在保存用户配置前显示任务与编译诊断。此时 Host 只收到可公开的编辑资产，保存与执行继续核对已保存的配置挂载。

## 独立 Worker、目标控制与受控原生截图

manifest 声明 `worker/NexusPipeline.MaaWorker.exe`、`gracefulStop` 与 `targetControl`。worker 从认证通道取得 Host 核验的资源源根与相对路径，Maa 原生库直接从这些目录加载资源。程序输入仍在加载时校验冻结摘要，源程序变更后需要重新选择并保存项目。可写配置和运行输出位于 Host 私有 workspace。默认运行库来自包内 `runtime/win-x64`（含 `AgentClient` 等 11 个 DLL 与 `runtime-lock` 精确闭合，也可使用 Host 冻结的项目显式运行库）。

- **设备控制与任务执行**：PC 支持 `PrintWindow`/`GDI`/`ScreenDC`/`FramePool` 截图与 `SendMessage`/`PostMessage`/`SendMessageWithCursorPos`/`Seize` 输入（首次操作锁定选择，Win32 保留分离按压回调）；Android 默认 `Adb` 支持冻结目标的原始 PNG、点击、滑动、按键、ASCII 文本、有限时 shell 与冻结包启停（未支持方法直接拒绝）。独立初始化目标仅运行冻结 `pretask`（默认 15 分钟、最大 20 分钟，不计业务成功、每日次数或通知，不同步配置）；普通执行按序先跑选中 `pretask` 再交原生任务，普通启动保留游戏子进程至会话结束，初始化要求整个程序族结束。排空后输出 `nexus.maa.native-fact` v1 与 `nexus.maa.program-fact` 供观察器校验（通过 `executionTaskId` 精确映射，58 项观察测试覆盖边界）。
- **原生任务会话（`MaaTaskSession`）**：仅运行于独立 worker 内，依赖 `IMaaSessionInputs` 与 `IMaaController`（无直接进程/ADB 旁路），按冻结顺序与 `RepeatCount` 逐次 `PostTask`（首错即停不预排队），支持 `CountdownAction`/`TimedWaitAction` 原生 Custom 回调。取消先关输入再 `PostStop` 并等待原生任务与全部托管回调排空，再逆序销毁资源；排空失败保留强引用与句柄不强释，交由 Host 终止完整进程族收敛。加载前拒绝同目录 `plugins` 自动旁加载，设置空 `LogDir`、`StdoutLevel=Off`、关闭 `DebugMode`/`SaveDraw`/`SaveOnError`，并在原生加载前解析全部 JSON/JSONC 与 override 拦截 `Command`。
- **受控原生截图（`IMaaOutputScope`）**：仅由可信 worker producer 借用，核对私有输出根与进程 CWD 分离且不切换 CWD；加载后经 `GetNodeList`/`GetNodeData`（单节点 ≤ 256 KiB、≤ 65,536 节点、总计 ≤ 64 MiB）核验规范化 `Screencap` 参数仅允许空 `filename`、`format=png`、`quality=100`（拒绝非空路径、危险节点名与未知 Agent 动态调用）。原生排空销毁后调用 `FreezeAsync` 返回私有输出清单（明确区分 `NativeWritersDrained=true` 与 `ProcessFamilyStopped=false`，允许 `MayOverwrite=true`），交由外层 Host 在确认完整进程族退出后收集归档。

## 验证入口

- **编译与语料**：`tests/maa-framework/verify.py --sdk-receipt <回执> --output <仓外目录> --cache <共用缓存>`（可选 `--corpus <清单>` 核对锁定 MaaEnd/MaaS 完整 PI 闭包）。
- **打包闭包**：`tests/packaging/verify.py --output <仓外目录>`（核对声明 DLL、原始字节与错配拒绝）。
- **原生会话**通过 `tests/maa-framework/native-session/verify.py --runtime-receipt <回执>` 使用官方 5.14.3 原生闭包和合成资源运行任务、Agent 和输出用例。

## 截图导入与任务完成

设备客户端交付的完整独占 PNG 数组在同步原生导入期间直接使用。内存切片只复制可见字节。任务成功、失败事件及控制器回调异常通知等待者，任务结果仍由对应原生任务 ID 的状态确定。等待中最多间隔 250 毫秒复核，保留原操作期限、取消、资源加载、连接和停止排空约束。
