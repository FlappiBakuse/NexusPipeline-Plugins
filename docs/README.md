# 官方插件文档

本仓负责维护插件业务、上游规则映射与插件包构建；Host 的权限策略、配置恢复机制与公共 SDK 规范由 [Host 文档](https://github.com/FlappiBakuse/NexusPipeline/blob/next/docs/README.md)维护。

## 按任务进入

| 任务 | 文档入口 |
|---|---|
| 安装插件与第一次使用 | [用户指南](user/README.md) |
| 接入已安装的自动化软件 | [八个专项插件](user/specialized.md) |
| 使用壁纸、活动、模拟器或 Maa 直驱 | [通用插件](user/managed.md) |
| 配置游戏签到、凭据与计划 | [游戏签到指南](user/game-checkin.md) |
| 排查常见问题与异常 | [插件故障处理](user/troubleshooting.md) |
| 首次参与插件开发与构建 | [插件开发入门](getting-started/development.md) |
| 了解协作流程、编码规范与提交审查 | [贡献指南](../CONTRIBUTING.md)、[编码规范](development/coding-standards.md) |
| AI Agent 定位模块与检查项 | [AGENTS](../AGENTS.md) → [任务地图](agents/README.md) |

## 主题与权威来源

| 主题 | 主要维护位置 | 代码或机器权威 |
|---|---|---|
| 组件分工、SDK 与 Host 边界 | [系统架构](architecture/overview.md) | `plugins`、`adapter-runtime` 与公开 SDK |
| managed 插件生命周期、错误与副作用 | [managed 指南](authors/managed-extensions.md) | 插件 Domain / Application / Host 层 |
| 专项四阶段协议、发现与 CAS | [专项指南](authors/specialized-adapters.md) | `adapter`、`sources.json`、`extension.json` |
| 上游版本身份与测试预期依据 | [上游依据](reference/upstream-oracles.md) | 各插件 `upstream.json`（本页仅作索引） |
| 共享 UI 控件与前端状态 | [前端开发](development/frontend.md) | `frontend/src`、`frontend-ui`、公开 SDK |
| 性能优先与校验边界 | [编码规范](development/coding-standards.md) | 插件侧边界清单、四问自检与过度防御禁令 |
| SDK 导入、切片构建、本地化与打包 | [构建指南](development/building.md) | `tooling`、`contracts/sdk-source-lock.json` |
| 验证场景选择、命令与结果口径 | [验证指南](development/validation.md) | `tests` 与当前测试 runner |
| Maa 专项与框架直驱的覆盖归属 | [Maa 覆盖](reference/maa-coverage.md) | 各自 `sources.json` 与 compiler/worker |
| 脚本图标来源与校验摘要 | [脚本图标](reference/script-icons.md) | 各插件图标资源与 manifest |
| PR 检查、候选构建与 Publisher 发布 | [发行流程](operations/release.md) | `.github/workflows`、`tooling` |

## 项目参考

各项目页分别维护对应插件的输入来源、任务语义、日志规则、配置边界与支持限制，共用协议通过链接引用。精确版本号与上游来源以各插件的 `extension.json` 和 `upstream.json` 为准。

| 项目 | 代码目录 | 业务参考 |
|---|---|---|
| BAAH | `plugins/specialized/baah` | [BAAH](projects/baah.md) |
| BetterGI | `plugins/specialized/bettergi` | [BetterGI](projects/bettergi.md) |
| MaaEnd | `plugins/specialized/maaend` | [MaaEnd](projects/maaend.md) |
| MaaStellaSora | `plugins/specialized/maas` | [MaaS](projects/maas.md) |
| March7thAssistant | `plugins/specialized/march7th` | [March7th](projects/march7th.md) |
| OkNTE | `plugins/specialized/oknte` | [OkNTE](projects/oknte.md) |
| OkWW | `plugins/specialized/okww` | [OkWW](projects/okww.md) |
| ZzzOneDragon | `plugins/specialized/zzzonedragon` | [绝区零一条龙](projects/zzzonedragon.md) |
| EmulatorSupport | `plugins/managed/emulator-support` | [模拟器支持](projects/emulator-support.md) |
| GameActivities | `plugins/managed/game-activities` | [游戏活动](projects/game-activities.md) |
| GameCheckIn | `plugins/managed/game-checkin` | [游戏签到](projects/game-checkin.md) |
| MaaFrameworkDriver | `plugins/managed/maa-framework` | [Maa 框架直驱](projects/maa-framework.md) |
| CustomWallpaper / LiveScreenshot | `plugins/managed/<id>` | [通用插件指南](user/managed.md)与各自随包 README |

此外，`plugins/*/*/README.md` 服务源码目录与插件包内展示，中英双语 `CHANGELOG` 服务版本发行说明，均须保持独立可读的最小完整信息；`tests/host-fixtures/README.md` 说明 Host 原包集成所需的显式编译输入。

## 维护规则

- `README.md` 只保留插件用途、选择表与入口导航；开发协作归 `CONTRIBUTING.md`；`AGENTS.md` 只保留持续有效的执行约束与路由。
- 入门教学放 `getting-started`，插件作者任务放 `authors`，组件原理放 `architecture`，构建与验证放 `development`，跨项目公共事实放 `reference`，单插件业务语义放 `projects`，发行流程放 `operations`，用户操作指南放 `user`。
- 文档联动遵循按影响更新原则：改公共接口同步核对 Host 权威文档与本仓 SDK 锁；改模块边界更新架构页；改命令更新构建或验证指南；改发行流程更新 `operations`；改用户可见行为更新对应用户页及必要随包说明。
- 涉及依赖、信任、持久格式或恢复分工的长期决策，在 `docs/decisions/<主题>.md` 记录有依据的背景、选择、原因与后果；文档内容范围见[文档决策](decisions/documentation.md)。
- 模块具备独立任务、复杂协议或生命周期时新增项目/模块页并接入本导航；仅当存在独立执行规则时才增设子目录 `AGENTS.md`。
- SDK 锁、本地化 JSON、bundle、manifest 投影与 catalog 均由当前生成器产出，不手写 API 全集、摘要清单或测试方法计数。
- 新增页面前先核对现有唯一归属，其他页面通过相对链接引用，迁移时同步更新跨仓链接。上游锁更新时同步维护对应语义向量，不在多处重复复制版本或 SHA 表。
- 仓库文档仅保留项目已实现的内容：当前事实须有代码或配置依据，长期边界选择归入 `decisions`。

分类采用 [Diátaxis](https://diataxis.fr/) 的读者需求模型，入口与贡献分工参考 [GitHub Docs](https://github.com/github/docs)、[VS Code](https://github.com/microsoft/vscode) 与 [Kubernetes Community](https://github.com/kubernetes/community)。
