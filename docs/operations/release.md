# 插件 PR 检查与发行来源

## PR 打包检查

`Plugins / 打包检查` 是 `main` 分支 PR 的固定单 job 检查（10 分钟超时、`contents:read` 权限，不跑项目测试）。工作流固定 base、head 与 checkout，按完整 PR 差异计算生产打包范围：

- 纯仓库文档与纯本机测试改动不触发产品打包；单插件改动只打包该插件（含随包 `README.md` 变更）；共享 `frontend-ui` 改动覆盖全部五个前端消费者，`adapter-runtime` 改动覆盖八专项与 MaaFramework；未知共享生产输入扩大至全部 14 个现役插件。
- 需要产品构建时，先一次解析官方 Host `next` 完整 SHA，仅构建 Extensibility、Boundaries 与传递闭包（`sdk-packages --compile-only`，回执中 `runtimeConsumers` 与 `lifecycle` 标 `NOT_RUN`），随后在仓外隔离插件 checkout 中导入 SDK 并调用现役构建与打包入口，保持两仓原始 checkout 干净。
- MaaFramework 仅消费仓内锁定的官方原生运行库，打包前逐文件核对原包、清单与字节（二进制准备不代表实机 Maa 运行通过，也不改变纯数据专项的包边界）。
- `metadata/catalog/stable.json`、根 `catalog.json`、`metadata/releases/stable-state.json` 与 `packages/` 归 Publisher 独占写入，PR 手工修改这些路径时直接拒绝运行。

工作流命令：

```text
python -B tooling/ci_check.py plan --base <完整baseSHA> --head <完整headSHA> --checkout <实际checkoutSHA> --report <仓外plan.json>
python -B tooling/ci_check.py run --plan <plan.json> --partner-root <固定Host checkout> --output <新仓外目录>
```

本地未提交源码仅支持生成离线计划与源码导出（`local-plan-only` 不可传给受保护 PR `run`，PR 报告始终 `publishable=false`）：

```text
python -B tooling/ci_check.py plan --local --partner-root <Host源码根> --report <新仓外plan.json>
python -B tooling/source_snapshot.py --output <仓外源码导出根>
```

固定干净 Git 源码导出使用 `python -B tooling/source_snapshot.py --git-commit <完整HEAD SHA> --output <仓外源码导出根>`，严格核对 HEAD、干净工作树、完整 Git tree 与逐 blob 字节，拒绝链接、子模块与换行转换，通过后才记录 `git-commit` 与真实 commit/tree（Windows 导出清单常规文件模式记 `100644`，Git tree 身份保留原模式）。

## 发行范围规划与候选装配

### 1. 累计发行规划

`stable` 与 `preview` 的累计变更范围基于已发布 `metadata/releases/stable-state.json` 中的 `sourceCommit` 推导，未变更包直接复用已发布事实与 Git 路径（不重算未变更包摘要）：

```text
python -B tooling/plugin_release_plan.py --source-root <插件源码根> --source-commit <干净完整SHA> --distribution-root <分发Git根> --distribution-commit <完整分发SHA> --channel stable --output <新仓外目录>
```

- 省略 `--source-commit` 时记录 `local-uncommitted` 且 commit/tree 为 `null`；输出须位于两份输入之外的新建空目录。
- 首次发行以 `schemaVersion: 1` 的空目录与空状态为基线。此时 `sourceCommit` 和 `generatedAt` 均为 `null`，规划将全部现役插件标记为 `new-plugin`。首次 stable 发布同步写入目录生成时间与源码游标，后续发行从该游标累计变更。
- 发生变更的 `stable` 包必须提升版本且禁止降级；同一 artifact 最多保留最新 3 个 stable/beta/rc SemVer 包。
- 工具、仓库文档与纯测试变化返回 `NO_CHANGES`；随包 `README.md` 仍触发对应插件打包。计划输出始终 `publishable=false`，不推进发行游标。

### 2. Stable 候选装配

消费既有 SDK、切片、前端、原生输入与插件包回执（`--package-receipt` 按计划内插件重复传入），复验成员而不重新编译或打 ZIP：

```text
python -B tooling/plugin_release_assemble.py --source-root <固定Plugins源码> --source-commit <完整SHA> --partner-root <固定Host源码> --partner-commit <完整SHA> --distribution-root <分发Git根> --distribution-commit <完整分发SHA> --sdk-receipt <SDK回执> --host-build-receipt <同源Host构建回执> --package-receipt <实际包回执> --profile production --output <新仓外目录>
```

`NO_CHANGES` 不创建候选目录，删除项无需构建包或 SDK；装配输出始终为 `CANDIDATE_CREATED_NOT_QUALIFIED`。本机未提交候选使用 `--profile test` 并省略 commit 参数（须同源 Test Host/SDK 回执，不可替代生产候选）。当前版本发行说明采用 `## <version> - <YYYY-MM-DD>`（本地未发布版本允许无日期，日期字段留空，不以构建时间或文件时间冒充发行日期）。所有产物仅写仓外，不改动当前仓库的 `catalog`/`state`/`packages`。

### 3. Preview（Develop）候选装配

`preview` 候选维持全插件计划，须传入全部现役插件的原生产包回执（包名采用 `<ArtifactName>-<version>-<完整SHA256>.zip`，发布于 `plugins-develop` Release，仅输出 `catalog.json`、包与 `candidate.json`，不写 stable 目录）：

```text
python -B tooling/plugin_preview_assemble.py --source-root <固定Plugins next源码> --source-commit <完整SHA> --partner-root <固定Host main源码> --partner-commit <完整SHA> --distribution-root <分发Git根> --distribution-commit <完整分发SHA> --sdk-receipt <SDK回执> --host-build-receipt <同源Host构建回执> --package-receipt <实际包回执> --profile production --output <新仓外目录>
```

## 初始化稳定分发基线

先将新发布工具与工作流纳入 `main`，保留旧分发树。在 `publish-stable.yml` 的手动运行中选择 `bootstrap`，将 `distribution_commit` 设为派发时的完整 `main` SHA，并留空其余提交与候选参数。默认干跑，核对 `VERIFIED_NOT_PUBLISHED` 回执及 45 个路径后，由 `plugin-stable-publish` 环境批准并启用 `publish`。

Publisher 校验固定的旧 schema 2 catalog、状态和 42 个 ZIP 的 Git 树。它在一次快进引用更新中写入空 v1 catalog 与发行状态、删除旧包，并回读结果。以回执中的 `publishedCommit` 为分发快照构建首次冷启动候选。首次发布写入发行游标，后续发布从该游标计算增量。普通 PR 继续由 `ci_plan.py` 保护生成路径。

## 服务端核验与 Publisher 发布

- **工作流编排**：`publish-stable.yml` 与 `publish-develop.yml` 均从 `main` 手动触发，接收两仓完整 SHA 与固定发行状态 SHA。`plugin_release_build.py` 在单个生产构建 job 内顺序构建并上传候选（stable 仅构变更项，preview 构全量，无变化不上传）；发布 job 仅检出 `main` 控制工具下载核验原候选，不安装构建工具链。
- **Stable 核验与发布**：
  ```text
  python -B tooling/plugin_release_check.py --run-id <原候选run> --writer-id <本次run> --artifact-id <原artifact> --output <新仓外目录>
  ```
  默认只读校验原 run/attempt/job/artifact 与两仓来源、数据专项纯数据白名单与 managed 声明完整性。显式 `--publish` 要求当前 writer 与干净 `main` 控制源码一致，通过 GitHub Git 数据 API 创建白名单单提交并快进更新 `main`（拒绝新源码、基线前进、同版异字节、截断目录树或额外写入，重复应用不建空提交），公开后逐项回读 Git 身份、大小与摘要才记 `PUBLISHED`。
- **Preview 核验与发布**：由 `plugin_preview_check.py` 执行（显式 publish 才写入），先上传并回读包与 publisher 记录，最后切换 `catalog.json`（切换失败回滚本次拥有的原 catalog，保留其他不可变资产）。

生产信任尚未就绪时保持 `PENDING`；正式 writer 全程不重编译，一切远端写入操作均须按维护者授权分别执行。
