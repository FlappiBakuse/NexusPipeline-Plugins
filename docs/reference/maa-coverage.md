# Maa 覆盖归属

MaaEnd 与 MaaStellaSora 专项直接调用用户本机已安装的上游程序，两者的生产 `sources.json` 复用 `maa-data` 与各自的配置/日志适配器；通用 `MaaFramework` 直驱的 compiler 与 worker 保留独立职责。

| 待验证行为 | 运行期归属 | 定向测试范围 |
|---|---|---|
| 稳定实例、任务身份、重名与执行顺序 | 专项配置与 `interface` 资料解析 | T-PL-02：已保存 MXU/MFA 配置、当前资料与固定实例 ID |
| revision/hash/path、冻结输入与内容身份 | Host `SelectedProjectSource`、配置修订与执行计划 | T-PL-02：资源 CAS、只读资料身份与不可变内容 |
| 启动/完成/失败事件、迟到失败与缺失前导 | 专项 `stdout` / `MonitorLog` 观察器 | T-PL-02：source、epoch、sequence、重复、同名歧义与最终排空 |
| 实际选中结果集合 | 专项冻结任务集合与上游日志 | T-PL-02：未选中任务不得扩大结果集合 |
| 选项、重复任务、取消、技术前置与重试 | 专项受限 patch 与 Host 进程执行 | T-PL-02：已知任务身份、前置依赖、重试选择与未知任务保全 |
| 原生编辑 prepare/done/cancel/failure | Host 配置事务与 MaaS 有限字段 patch | T-PL-02：停止证明、首次候选修订、字段边界与原字节还原 |
| 原生/程序事实、编译与执行计划绑定 | 通用 `MaaFramework` producer | 通用框架独立测试（不替代专项或真实上游验收） |

Node 向量、真实 Jint、Windows 上游实机与完整成品验收须分别记录，所有正式结果均须绑定当前源码、真实消费方、精确场景与原始报告；语法与包合同检查仅覆盖对应静态边界。

通用 `MaaFramework` 直驱的 adapter 是原生/程序事实的独立消费者（源码与 `sources.json` 位于该 managed 插件的 `adapter` 目录），须独立验证首次无事实检查点、`source`/`epoch`/`sequence`、任务与重复次数绑定、未知输出与最终排空。两个纯数据专项的 `sources.json` 不消费该模块，两条链路的回归与实机结果各自独立报告。
