# Agent 任务地图

建议按以下顺序查阅资料：[AGENTS](../../AGENTS.md) → 下表对应主题 → 插件项目页与上游锁 → 生产代码 owner、直接消费方与测试。通用流程见 [CONTRIBUTING](../../CONTRIBUTING.md)，构建与验证命令见[构建指南](../development/building.md)和[验证指南](../development/validation.md)。

| 任务范围 | 首读文档 | 代码 owner | 最低验证方向 |
|---|---|---|---|
| 程序、配置与日志发现 | [专项指南](../authors/specialized-adapters.md)、[上游依据](../reference/upstream-oracles.md) | 对应 `adapter/discovery.js`、`sources.json` | 固定消费方、真实来源与发现向量 |
| 配置、任务、观察与重试 | 对应 `docs/projects/<id>.md` | 专项 adapter、`adapter-runtime` | 任务身份、CAS、失败子集与 Unknown 保留 |
| 普通重试与配置恢复 | [架构](../architecture/overview.md)及 Host 配置/重试参考 | Host 主责，插件提供受限声明 | 一条实际受影响的消费链 |
| 游戏活动并发、缓存与状态 | [活动项目](../projects/game-activities.md) | `game-activities` Domain/Application/Host | 并发上限、代次取消、逐源发布与离线缓存 |
| 游戏签到、凭据与计划 | [签到项目](../projects/game-checkin.md) | `game-checkin` Domain/Application/Host | 账号隔离、Unknown 只读核对、原操作与通知 |
| 登录窗口与白屏排查 | [前端诊断](../development/frontend.md#登录失败与白屏的最小诊断) | [CheckInBrowserLogins.cs](../../plugins/managed/game-checkin/src/Application/CheckInBrowserLogins.cs)、Host Desktop | 失败阶段、刷新重试、取消与迟到结果归属 |
| 壁纸与公共 UI | [前端开发](../development/frontend.md) | `custom-wallpaper`、`frontend-ui`、Host 公共控件 | 即时设置、分类展开、图片引用与实际调用方 |
| 当前运行画面预览 | [实时截图](../user/managed.md#livescreenshot) | `live-screenshot` frontend / current-task | run/attempt 绑定、可见性与晚到图片释放 |
| 模拟器选择与控制 | [模拟器项目](../projects/emulator-support.md) | `emulator-support` Domain/Host、Host emulation | 厂商实例与自有目标，真实程序资格另记 |
| Maa 编译与 worker | [Maa 项目](../projects/maa-framework.md)、[覆盖归属](../reference/maa-coverage.md) | [MaaProjectCompiler.cs](../../plugins/managed/maa-framework/src/Application/MaaProjectCompiler.cs)、[worker/Program.cs](../../plugins/managed/maa-framework/worker/Program.cs) | 冻结输入、目标能力、回调排空与进程族停止 |
| SDK 与插件产物 | [构建指南](../development/building.md)、Host SDK 参考 | Host producer → `import_sdk` → 实际消费者 | 来源核验、公开 API 编译与必要原包闭包 |
| 发布与 PR | [发行流程](../operations/release.md) | `tooling`、`.github/workflows` | 同源原候选、服务端身份核验与明确授权 |
| 文档维护 | [文档导航](../README.md) | 对应主题唯一维护页 | 路径、锚点、命令参数与当前状态 |

插件源码默认位于 `plugins/managed/<id>` 或 `plugins/specialized/<id>`。MaaEnd 与 MaaS 专项直接调用用户安装的上游程序，通用 MaaFramework 则使用独立的 compiler 与 worker，请按目标分别查阅资料。

仅在共享模块、公开契约或真实直接消费方受影响时，才扩大对应的最小验证范围；纯前端页面修改无需加载原生引擎，单个上游修复也不应扩展成全量八游戏矩阵。
