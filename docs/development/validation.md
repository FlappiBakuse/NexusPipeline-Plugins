# 定向验证

本页维护产品假设选择、最低验证层与当前验证命令；通用协作顺序见 [CONTRIBUTING](../../CONTRIBUTING.md)，SDK 与插件构建命令见[构建指南](building.md)。先集中完成本批选定的代码、必要断言与文档修改，再合并执行最低有效验证。

## 四类职责（允许复用同一次执行）

| 职责 | 回答的问题 | 覆盖范围 |
|---|---|---|
| `lint` | 文本格式、语法、命名、依赖边界与生成一致性是否达标 | 改动文件及直接依赖（规则检查不计入产品测试数） |
| `typecheck` | .NET / TS 声明与真实公共消费方是否一致 | 受影响工程与模块（C# 可与 `build` 共用编译） |
| `test` | 选定的产品假设是否成立 | 具备明确输入、操作与可观察结果的最小场景 |
| `build` | 是否产出本次交付所需的完整切片或插件包 | 仅受影响切片或插件包，不默认重建全部 14 个插件 |

现行构建脚本常合并执行多种职责（例如 `build_frontend.mjs` 一次串联语法检查、`tsc` 与打包；managed 构建同时产出类型诊断与程序集），统一计划调用一次并按职责分项记录即可，切勿重复编译。参数以当前 CLI 解析器为准，构建与产品行为测试分开记录。

## 执行前合并验证范围

执行前先列一张简短清单：待验证假设、受影响 owner、选定入口或场景、必要输入、输出路径及本次不能证明的范围。相同构建、SDK 回执与场景只跑一次：

| 本轮改动 | 最低验证 | 何时才扩大范围 |
|---|---|---|
| 纯文档调整 | 核对链接、路径、锚点与真实命令 | 仅当排查文档时发现代码契约确实不一致 |
| OkNTE 启动参数 | 固定任务消费者 + 对应发现向量 | 仅当改动了共享发现逻辑或公共协议 |
| BAAH 日志规则或修复 | 发现 → 文件流 → 观察器；Host 修复正例与陈旧候选负例 | 仅当修改影响其他适配器的修复规则 |
| 游戏活动并发刷新 | 慢/快源可重叠、旧代次不发布、并发不超上限 | 仅当修改共享网络或调度 owner |
| 游戏签到前端或登录 | 对应编辑场景 + 实际失败阶段；取消与迟到不污染草稿 | 仅当共用捕获规则影响其他平台 |
| 壁纸集合与设置分类 | 展开/重选/切类交互、即时保存与未知结果核对 | 仅当公共控件改动波及其他消费者 |
| 公开 SDK 契约 | 最小消费方编译、受影响插件类型检查与必要原包闭包 | 仅当破坏了多个明确公共消费者 |

若当前 runner 不支持方法级筛选，切勿虚构 `--method`、`--filter` 或 `--shared` 参数；除非测试精简本身属于本批任务，否则选用当前最小插件切片运行一次并如实记录范围。

## 当前验证命令与边界

以下命令中的绝对路径须替换为本机仓外工作区，报告目录使用本次新建空目录并保留原始失败记录。

### 整仓文本检查

```text
python -B tooling/source_checks.py
```

校验全仓 UTF-8 编码与 LF 换行（PR 检查会调用一次）。专项装配另核对来源路径、文本格式、已登记输入与解释器字节上限；正式 catalog 与投影由发行工具生成校验。

### 前端单模块

```text
node tooling/build_frontend.mjs --sdk-root <Host根> --work-root <依赖根> --output <bundle根> --extension custom-wallpaper
node tests/frontend/fixture.mjs --host-root <同源Host根> --work-root <含playwright-core的依赖根> --bundles <bundle根> --report <报告根> --browser <浏览器exe绝对路径> --extension custom-wallpaper --scenario "wallpaper settings and appearance"
```

`--extension` 可重复传入（省略会扩大至全部五个前端模块，不接受 `--shared true`）；存在旧回执且共享代码变化时，工具可能自动扩大消费者范围，请核对 `selectedExtensions`。`--scenario` 须填完整场景名（仅当全部场景均受影响时才用 `all`）。受控端口不代表真实 Host 安装或官方网页登录通过。

### 专项组件与 Jint 验证

- **观察子集共享向量**（覆盖 MaaEnd、MaaS 与 MaaFramework 直驱共用的 `adapter-runtime/core/observation-selection.js`）：
  `node tests/specialized/observation-selection.mjs <Plugins根> <新仓外报告根>`
- **单插件纯 JS 业务向量**（按插件运行，不支持 case 参数；准备失败时 Node 测试记 `NOT_RUN`）：
  `node tests/specialized/component.mjs <Plugins绝对根> oknte <新的仓外报告根>`
- **Host / Jint 生产探针**（已选 Jint 时直接运行本入口，内部会自动执行 Node 向量，勿重复跑 `component.mjs`）：
  `python -B tests/specialized/verify.py --extension oknte --host-root <Host根> --jint-assembly <实际Jint.dll> --acornima-assembly <实际Acornima.dll> --output <报告根> --work-root <仓外编译根>`
- **BetterGI 专属 Jint 入口**（通用 `verify.py` 不含 BetterGI，该入口内部调用 `verify.mjs`）：
  `python -B tests/specialized/bettergi/native_verify.py --host-root <Host根> --jint-assembly <实际Jint.dll> --acornima-assembly <实际Acornima.dll> --output <新的仓外报告根>`
- **八专项共享来源发现**：`node tests/specialized/source-discovery.mjs <新的仓外报告根>`
- **八专项诊断双语校验**（验证配置与发现返回的诊断码均有中英文文案，结束后复核输入未变）：`node tests/specialized/diagnostic-locales.mjs <Plugins绝对根> <新的仓外报告根>`

### managed 业务与 SDK 边界

- **游戏活动最小组件入口**：
  `python -B tests/game-activities/verify.py --sdk-receipt <同源SDK消费者回执> --cache <仓外缓存根> --output <报告根>`
- **游戏签到分级入口**：纯策略跑 `tests/game-checkin/verify.py --output <报告根> --cache <缓存根>`；追加 `--sdk-receipt <回执>` 选 SDK 适配用例；同时传 `--package-receipt <回执>` 仅跑原包入口用例（SDK 与原包模式执行前核对 SDK 程序集字节）。
- **SDK 输入口径**：Host 的 `--compile-only` 回执包含真实独立消费者编译结果，可直接供本仓导入（`runtimeConsumers` 与 `lifecycle` 保持 `NOT_RUN`），仅在选中运行边界假设时追加运行时验证，详见[SDK 输入](building.md#sdk-输入)。

## 断言取舍、失败处理与共享工具校验

- **只测产品假设**：保留能证明最终结果、数据完整、权限边界、外部发送约束、恢复安全或承诺容量的断言；剔除对内部写入精确次数、连接/DOM 引用身份、索引名、私有 CSS 结构、固定 Job 名、方法数量对账或自序列化往返的脆弱断言。外部请求不重发、并发不超上限、停止后零新副作用属于产品承诺，可以计数。
- **失败收口与记录**：失败时先区分产品缺陷、环境问题与过时预期，只修根因并复跑失败项与直接依赖。交付如实记录源码身份（未提交记 `local-uncommitted`、commit/tree 为 `null`）、选中场景、命令、退出码、关键结果与未运行项（缺环境记 `NOT_RUN`，不冒充通过）。验证后若有纯文档修订，单列 `docs-only delta` 而不无故重跑业务构建。
- **CI 范围与共享工具**：本仓 `tooling/ci_plan.py` 维护 `plugin_scope`（Host 维护 `host_scope`），Publisher 生成物仍受保护。五个共享发行/路径工具由 Host 的 `tooling/sync_shared_tooling.py --plugins-root <本仓根>` 同步并在 `tooling/shared-tooling.json` 记录来源与摘要，本仓可通过 `python -B tooling/check_shared_tooling.py` 独立核对（CI 与发行装配入口自动先检）。SDK 独立消费者仅作 `typecheck`，命名与文件组织按[本仓 AGENTS](../../AGENTS.md) 审查。
