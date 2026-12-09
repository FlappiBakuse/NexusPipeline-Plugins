# 贡献指南

首次参与开发请从[插件开发入门](docs/getting-started/development.md)开始，并按[文档导航](docs/README.md)定位目标插件与主题；使用 AI Agent 时须同步遵守 [AGENTS](AGENTS.md)。

## 工作流程

1. **核对仓库状态**：检查当前分支、HEAD、工作树、暂存区与最新远端引用，保护已有改动。本机开发统一使用 `next` 分支，保全现场后再正常快进或按需合并；遇到来源不明的改动时，只暂停依赖它的任务。
2. **明确依据与边界**：开工前确认目标插件、上游或平台依据、待验证的产品假设、允许修改的范围与交付清单。只读取相关代码 owner、Host 直接消费方及必要的固定输入。
3. **集中完成改动**：一次性完成本批手写代码、必要的产品假设断言与对应文档。涉及公共 API 变更时，先在 Host 侧完成权威定义，再于本仓运行 SDK 导入流程更新 `contracts/sdk-source-lock.json`。
4. **合并执行验证**：选定改动全部就绪后，按[验证规范](docs/development/validation.md)去重准备一次 SDK、消费方与受影响插件，执行最低有效层检查。
5. **定点修复与交付**：失败时保留原始输出，只修直接原因并复验受影响范围。最终交付时如实列出执行的命令、退出码、源码与产物身份以及未运行项。

准备与实现阶段以阅读、编辑、静态差异审查和必要的生成步骤为主，不在统一验证前逐文件反复跑全套检查。诊断类任务应先补齐最小观测点，再依据实际结果做局部修改。

## 工程与安全

未发布迭代原地更新当前实现和测试，保持首版标识，禁止兼容分支或 fallback。`python -B tooling/source_checks.py` 会先执行版本守卫，部分暂存时使用 `python -B tooling/version_guard.py --mode staged` 核对索引。守卫报错后暂停版本变更，向用户说明位点、变更原因和影响范围，取得明确授权后再决定后续操作。

本地仅调整版本声明清单时，可将精确批准记录放在仓外，通过 `--approval` 或进程变量 `NEXUS_VERSION_GUARD_APPROVAL` 传入。记录使用 `repository`、`baseCommit` 和 `files`，按当前 HEAD 与 `tooling/version-policy.json` 的 SHA-256 核对；提交钩子读取暂存版本。

`main` 和 `next` 的 PR 使用目标分支已纳入的守卫与策略。基线纳入后，以目标分支运行的 `pull_request_target` 版本守卫检查工作流自身的改动，普通 PR 事件继续运行构建检查。首次纳管可由维护者直合可信基线，或在仓库变量 `VERSION_GUARD_APPROVAL` 提供一次性批准。首次批准在下述字段外增加 `bootstrap: true`，精确绑定 `base`、`head`、`target` 与所有变更的受保护路径。守卫完整检查 PR 与合并树，合入后移除该变量。后续策略、共享守卫或 `.github/workflows/ci.yml` 变更须由维护者在 GitHub 仓库变量 `VERSION_GUARD_APPROVAL` 中提供 JSON 授权记录，本地复验可通过 `--approval` 指向仓外同格式文件。记录包含 `repository`、`base`、`head`、`target`、`paths`、`approver` 和 `reason`，绑定当前 PR 的基线、提交、目标树和全部变更的受保护路径。

所有业务代码必须遵守[性能优先编码与校验边界规范](docs/development/coding-standards.md)，以性能为最优先并仅在绝对必要的外部与安全边界加入校验，避免银行级过度防御。插件只通过公开 SDK 与宿主交互：普通状态通过 Documents/CAS 保存，秘密通过专用端口读写。遇到未知提交结果时仅做只读核对；取消、scope 撤销、晚到结果与 writer 停止均须维持原有归属。详细约束分别由[系统架构](docs/architecture/overview.md)、[managed 指南](docs/authors/managed-extensions.md)与[专项指南](docs/authors/specialized-adapters.md)维护。

手写文本统一使用 UTF-8 编码与 LF 换行。代码审查须核对命名、功能内聚与跨文件调用成本，保留公开契约、固定外部签名与动态加载入口；注释重点解释非显而易见的设计原因。生成的 bundle、本地化 JSON 与 SDK 锁统一通过当前生成器更新。

构建、依赖、插件包、测试实例与报告均写入显式仓外根目录（本机默认使用 Temp），将用户配置与测试夹具隔离。上游源码仅供行为研究参考，仓库构建与测试不得依赖本机 Reference 目录。

## GitHub 协作

`next` 是长期开发分支，`main` 是受保护的正式发布分支。日常开发、提交与推送一律面向 `next`。提交、推送、PR、tag、合并与发布按当前对话授权执行。

**禁止合并大提交。** 严禁将独立功能、重构、治理或构建提速任务合为一次提交。每次提交前先按功能边界列清单拆批，每批同时包含自洽的源码、测试与文档。逐批执行 `git add`，用 `git diff --cached --stat` 核对范围，用 `python -B tooling/version_guard.py --mode staged` 验证，然后单独 `git commit`。全部批次用 `git log` 核对后再统一 `git push`。

`main` 分支 PR 由 [ci.yml](.github/workflows/ci.yml) 按完整差异选择需要构建的生产插件包，项目测试单独执行。

PR 说明只写最终问题、实际行为与验证结果。正式 catalog、发行游标与 `packages` 目录由 Publisher 统一维护，候选构建与正式发布流程见[发行流程](docs/operations/release.md)。提交、推送、PR、tag、合并与发布均须按当前对话授权分别执行。

## 文档同步与验证

新增或调整功能前，先查阅[主题与权威来源](docs/README.md#主题与权威来源)定位唯一维护页：修改上游映射同步更新对应项目页与上游锁；修改 SDK 核对 Host 参考文档与本仓 SDK 锁；变更构建或验证方式同步开发指南；涉及安装或发布同步运维文档；用户可见操作只更新对应用户页。长期架构决策的记录条件见[维护规则](docs/README.md#维护规则)。

纯文档修改须核对相对链接、标题锚点、源码路径与真实命令参数，并运行 `python -B tooling/source_checks.py` 与 `git diff --check`。本仓未配置独立的 Markdown lint 或链接检查 CLI，也无需为文字修改安装依赖或重建插件。各插件随包 `README.md` 与双语 `CHANGELOG` 面向发行与插件中心展示，须保持独立可读。
