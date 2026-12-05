# 官方插件 Agent 指令

本仓实现 6 个 managed 插件、8 个数据专项插件与 5 个浏览器模块，全部基于 Host 公共 SDK 构建。接到任务后，先按[任务地图](docs/agents/README.md)阅读对应文档与直接源码；各主题的唯一维护位置见[文档导航](docs/README.md)。

## 开工与授权

- 开工前核对当前分支、HEAD、工作树、暂存区与远端状态，保护已有内容；遇到来源不明的改动时，只暂停依赖它的操作。本机开发遵守适用的 Workspace 规则。
- `next` 是长期开发分支，`main` 是受保护的正式发布分支。日常开发、提交与推送一律面向 `next`。提交、推送、PR、tag、合并与发布按当前对话授权执行。
- **禁止合并大提交。** 严禁将独立功能、重构、治理或构建提速任务合为一次提交。每次提交前先按功能边界列清单拆批，每批同时包含自洽的源码、测试与文档。逐批执行 `git add`，用 `git diff --cached --stat` 核对范围，用 `python -B tooling/version_guard.py --mode staged` 验证，然后单独 `git commit`。全部批次用 `git log` 核对后再统一 `git push`。
- 严禁执行 `reset`、`clean`、自动 `stash`、`force push`，不得覆盖未知修改或擅自更新依赖与版本号。涉及 GitHub 写入或真实账号副作用的操作，均须按当前对话授权执行。
- 仅在模块确有独立执行规则时才新增子目录 `AGENTS.md`。Codex 会沿工作路径合并指令，同目录优先加载 `AGENTS.override.md`，更深层规则会在其适用范围内覆盖冲突项；详见[官方说明](https://learn.chatgpt.com/docs/agent-configuration/agents-md)。

## 快速定位

| 范围 | 代码路径 | 首读文档 |
|---|---|---|
| 专项四阶段与来源发现 | `plugins/specialized/<id>/adapter`、`extension.json`、`upstream.json` | [专项指南](docs/authors/specialized-adapters.md)、对应 `docs/projects/<id>.md` |
| 共用纯协议与框架层 | `adapter-runtime/core`、`adapter-runtime/frameworks` | [架构](docs/architecture/overview.md) |
| managed 业务与 SDK 适配 | `plugins/managed/<id>/src` | [managed 指南](docs/authors/managed-extensions.md)与对应项目页 |
| 浏览器模块与公共 UI | 各 `frontend/src`、`plugins/managed/frontend-ui` | [前端开发](docs/development/frontend.md) |
| SDK 锁与构建脚本 | `contracts/sdk-source-lock.json`、`tooling` | [构建指南](docs/development/building.md) |
| 原包集成输出夹具 | `tests/host-fixtures` | [夹具说明](tests/host-fixtures/README.md) |

## 必须保持

- **性能优先与必要校验**：所有插件、专项适配器、Worker 与前端业务代码以性能为最优先，只在绝对必要的外部与安全边界加入校验，不重复 Host 已完成的防御，严禁银行级过度防御（Jint 逐字符重扫 JSON、只读资源树 IPC 搬运与双遍哈希、短周期忙等轮询、重复 SDK 交叉读盘与全量枚举）；完整规范与反模式见[编码规范](docs/development/coding-standards.md)。
- **只消费公开 SDK**：插件不得导入 Host 私有实现，也不得另建权限、恢复、配置或调度权威。Domain 与 Application 层维护业务规则，Host 层负责 SDK 适配。
- **上游规则以固定来源为准**：上游参数、任务 ID、配置与日志来源须依据各插件的固定上游锁与源码，禁止把同名参数跨游戏套用；锁文件只记录已声明的支持范围，最新上游发行须另行核对。
- **专项脚本受限协议**：专项脚本只返回受限协议结果；物理文件、writer、进程与事务统一由 Host 管理。保留未知任务与原字节；面对 Unknown 或 partial 副作用禁止自动重放。
- **状态与秘密隔离**：普通状态通过 revision/CAS 更新，`keep`、`set`、`clear` 必须明确区分。秘密不得进入普通 DTO、浏览器存储、日志、截图或 Git 仓库。
- **前端边界**：前端模块复用公开 SDK 与 `frontend-ui`；订阅、取消、幂等提交、单源发布与晚到结果均绑定所属 scope。
- **文本与代码组织**：手写文本统一使用 UTF-8 编码与 LF 换行。按功能、资源生命周期和契约组织文件，使用能表达职责的命名。单个生产源码文件最多 800 个物理行，控制流最多嵌套 4 层（线性 `else if` 链计 1 层）。优先保留高内聚，减少不足 40 个有效行且无独立边界的文件。仅在函数超过 200 行，或超过 100 行且嵌套超过 4 层时审查拆分。
- **生成物与路径隔离**：SDK 来源、身份、锁文件和本地化资源均由当前生成器更新，禁止手填身份或 PASS。依赖、夹具、插件包与回执均写入显式仓外根目录，本机临时材料放入 Temp。
- **删除前核对**：删除代码前必须核对符号引用与[加载约定](docs/architecture/overview.md#从加载约定定位)，覆盖 manifest、拼接脚本、常量生成、SDK 实现与原生回调，保留公开类型的外部调用边界。

## 实现、验证与交付

- 未发布迭代原地维护当前实现和测试，禁止递增内部版本或保留旧格式兼容与 fallback。运行版本守卫 `python -B tooling/version_guard.py`。守卫报错须暂停版本变更，向用户说明位点、理由和影响，取得明确授权后再决定后续操作。

- 整仓文本与硬错误检查使用 `python -B tooling/source_checks.py`。共享 Lint 报告使用 `python -B tooling/code_lint.py --repo plugins`。
- 按 [CONTRIBUTING](CONTRIBUTING.md) 集中完成本批选定代码、必要断言与文档修改，再合并执行定向验证计划；失败时只补修直接受影响项。
- 专项切片构建示例：`python -B tooling/build_specialized_slice.py --extension oknte --sdk-receipt <同源SDK回执> --output <仓外根>`；完整输入与打包命令见[构建指南](docs/development/building.md)。
- 纯 JS 产品向量：`node tests/specialized/component.mjs <Plugins绝对根> oknte <新仓外报告根>`。需要 Jint 验证时，直接调用[验证指南](docs/development/validation.md)中的父入口并复用其 Node 子套件。
- 仅需编译或打包时，可使用真实 `compile-only` SDK 及独立消费者编译回执，并将 `runtimeConsumers` 与 `lifecycle` 如实记为 `NOT_RUN`；运行边界仅在选中对应产品假设时追加。
- 禁止虚构 `--filter`、`--shared` 或 `case` 参数；`lint`、`typecheck`、`test`、`build` 可共享同一次实际执行，但须分项记录结果。
- 未提交输入记为 `local-uncommitted`、commit/tree 填 `null`，旧回执保留原身份。缺少环境条件时记为 `NOT_RUN` 或 `BLOCKED`；真实账号与厂商实机结果单独验收。
- 纯文档改动检查链接、锚点、源码路径、命令参数与 `git diff --check`；原生功能按适用规则交付实际软件。修复或重建不重复提升固定目标版本。

## 维护联动

修改公共接口时同步核对 Host 参考文档与本仓 SDK 锁；调整模块边界时更新架构文档；变更构建或验证命令时同步开发指南；涉及发行时更新运维文档；用户操作变化时更新对应用户指南。影响长期边界的选择记录有依据的决策；仓库文档只保留项目已实现的内容。新增文档的归属见[维护规则](docs/README.md#维护规则)。
