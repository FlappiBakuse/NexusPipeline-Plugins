# MaaStellaSora 专项

实例与启动参数由 [discovery.js](../../plugins/specialized/maas/adapter/discovery.js) 维护，锁定支持身份见 [upstream.json](../../plugins/specialized/maas/upstream.json)；纯数据包形态、冻结只读资料与 Host 配置恢复的共同规则见[Maa 数据专项共同边界](../authors/specialized-adapters.md#maa-数据专项共同边界)。

## 实例识别与配置继承

以 `config/instances` 中稳定的配置文件 ID 选定实例，启动参数使用 `--instance`。配置继承顺序固定为：`local 非 null → 当前实例 global → default global → global 普通字段`；若 `DefaultConfig` 缺失，则保留原有 `config/config.json` 来源选择。

MFAAvalonia 2.16.6 的队列按 `TaskItems` 所在配置层读取，并在同层保存已删除项与显式空队列。单文件快照通过已绑定的 `sourcePath` 识别稳定实例，配置写回则继续使用快照内的 `relativePath` 与原修订；配置提案仅覆盖授权选择，保留其他实例与未知字段。原生编辑对绑定 settings 的 `NoAutoStart` 使用有限 prepare/commit 补丁，取消编辑时完整还原原字节且不执行 commit。

## 日志绑定、有限重复与重试

- 任务日志严格绑定所选实例的上游 `Monitor` 来源与 `MonitorLog` 操作：具名失败须唯一匹配任务，队列失败汇总保留为队列终态。
- 有限重复任务另行核对 `debug/maafw.log` 中当前进程的原生任务身份、开始与终态；Host 根据累计成功次数临时写入授权的 `repeat_count`，执行结束后还原原次数。
- 当冻结的 `ContinueRunningWhenError` 为 `false`、Monitor 完整记录了有序前缀与具名失败且队列以失败结束时，已选但未开始的后续任务可作为未执行项进入重试。

验证归属见[Maa 覆盖归属](../reference/maa-coverage.md)，组件命令见[定向验证](../development/validation.md)。
