# 专项适配器开发

数据专项适配器负责解释上游程序的入口、配置文件、任务定义与运行日志，所有物理文件读写、进程生命周期、事务与恢复均交由 Host 管理。各专项锁定的上游版本身份见[上游来源与测试预期](../reference/upstream-oracles.md)，单个插件的专属业务语义见对应[项目参考](../README.md#项目参考)。

## 目录与代码入口

| 位置 | 职责 |
|---|---|
| `plugins/specialized/<id>/extension.json` | 能力、权限、实例策略与本地化资源声明 |
| `adapter/discovery.js` | 通过 Host 提供的受限只读回调发现程序、启动参数、资源与候选配置 |
| `adapter/main.js`、`sources.json` | 按序组合四阶段适配器，处理发现、配置、观察与重试请求 |
| `adapter-runtime/core` | 多个实际消费者共有的纯协议辅助规则 |
| `adapter-runtime/frameworks` | 受支持框架（如 Maa、ok-script）共用的配置与日志语义 |

手写源码按 `sources.json` 顺序拼接到仓外产物 bundle，不向仓库提交生成后的合并脚本。适配器运行在受限 JS 环境中，绝不直接拉起进程、访问磁盘、发起网络请求或加载原生对象。

## 协议约束与配置修复

每次请求均携带 `format`/`version`/`direction`、插件 ID、`phase`、`operationId` 及对应的 `run`/`attempt`/`plan` 身份。配置修复提案必须精确绑定资源 ID、原始 SHA、revision、`expected` 值与 selector，交由 Host 完成权限校验、物理来源复核与 CAS 事务提交。

### BAAH 修复闭环

当 BAAH 的文件日志开关（`SAVE_LOG_TO_FILE`）关闭时，配置阶段同时返回运行阻断诊断与 `false → true` 的精确修复提案。Host 的预览与应用流程会重新核验候选摘要、配置修订、原操作身份、`expected` 值与受保护字段，陈旧候选一律拒绝。运行阻断与修复准入各自归属原 owner，具体配置键与来源见[BAAH 项目参考](../projects/baah.md)。

OkNTE 日常参数、BAAH 日志匹配规则与其他上游独立依据集中维护在[上游来源与测试预期](../reference/upstream-oracles.md)，本页不重复维护参数表。

## 进度接续与有限重试

同一次运行内普通失败的活动配置接续由 Host 统一负责。专项适配器仅在冻结范围内返回安全失败子集或原入口续跑（`nativeResumeScope`）建议，完整保留上游原生进度、日期、额度、计数、未知字段与其他账号实例。

失败重试子集严格限定为“已选中、已启用、明确失败且声明安全”的业务任务；`partial`、`unknown` 及存在未知外部副作用的任务保留原事实。新进程必需的技术前置依赖由插件声明，由 Host 统一冻结并核验 writer 停止、配置还原与时间预算。

## Maa 数据专项共同边界

MaaEnd 与 MaaStellaSora 专项直接调用用户本机已安装的上游程序，保持纯数据包形态（仅含 manifest、adapter、随包说明与本地化词典，无 DLL、worker、原生运行库或浏览器模块），也不依赖通用 MaaFramework 驱动插件。

- 账号配置通过 Host 保存的快照管理。`interface`、`import` 和 `locale` 等资料按 `extension.json` 声明冻结，适配器装配时由同一声明生成只读来源清单。
- 任务列表保留原始顺序、选项、自定义名称与未知原值：未知禁用项保留，未知启用项的诊断与重试限制遵循各插件自身实现。
- 日志观察严格核对 `source`、`epoch`、`sequence` 与最终排空，真实进程与恢复事实归 Host；原生配置编辑沿用 Host 配置事务的启停、采集与还原闭环。各插件细节见对应项目页，专项与通用直驱的验证归属见[Maa 覆盖归属](../reference/maa-coverage.md)。

## 构建与验证

按改动范围挑选对应产品假设——如固定入口消费方、真实日志来源、配置 CAS、任务结果判定与重试边界；若改动共享 `adapter-runtime`，须扩大至全部受影响消费者。Node 与 Host/Jint 验证命令见[定向验证](../development/validation.md)，切片构建与打包命令见[构建指南](../development/building.md)。

## 观察任务选择

MaaEnd、MaaS 和通用 MaaFramework 共用选择逻辑。每批以集合核对启用且已选的任务 ID，重复或越界选择仍拒绝。按原任务顺序生成观察视图，省略选择与显式空选择保持不同语义。

BetterGI、BAAH 和 MaaEnd 在每批内按任务 ID 查找第一条结果，更新直接作用于原记录。新增结果按到达顺序追加。检查点只保存原始数组，索引不参与序列化，重名任务的判定仍依赖各专项原有证据。
