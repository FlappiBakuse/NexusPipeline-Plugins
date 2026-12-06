# MaaStellaSora 专项

专项锁定 MaaStellaSora `v1.10.2` 与 MFAAvalonia `v2.16.6`。版本身份见 [upstream.json](../../plugins/specialized/maas/upstream.json)。纯数据包形态、冻结只读资料与 Host 配置恢复见[Maa 数据专项共同边界](../authors/specialized-adapters.md#maa-数据专项共同边界)。

## 实例识别与配置继承

任务运行与原生编辑都使用安装根目录的 `MaaStellaSora.exe`。[发现入口](../../plugins/specialized/maas/adapter/discovery.js)从 `config/instances/<id>.json` 读取稳定实例 ID，运行候选使用 `--instance <id>`。只读接口须唯一。全局配置按 `appsettings.json` 的 `DefaultConfig` 选取，默认使用 `config/config.json`。普通配置字段按本地非空值、当前实例全局值、默认实例全局值、全局普通字段的顺序继承。

队列按 `TaskItems` 选定继承来源。已有空队列在缺省 `KeepEmptyTaskQueue` 时保持为空。配置写回保留 `DeletedTaskNames`、`MissingTaskSessions`、`KeepEmptyTaskQueue`、`OptionStorageVersion` 与未知字段。v2 选项可以仅保存 `name`，由上游应用当前默认值。显式选择使用上游接口定义，包括安卓官服资源下的登录选项「官服／B服」和领取任务奖励的「与旅人互动」开关。

「自动爬塔」和「自动爬塔（维塔）」共享 `星塔_入口_agent`，专项以任务名与入口组成的身份分别匹配。单文件快照使用已绑定的 `sourcePath` 识别实例，配置写回沿用快照内的 `relativePath` 与原修订。原生编辑使用 `NoAutoStart` 的有限 prepare/commit 补丁，取消时完整还原原字节。

## 日志绑定、有限重复与重试

- 任务日志严格绑定所选实例的上游 `Monitor` 来源与 `MonitorLog` 操作：具名失败须唯一匹配任务，队列失败汇总保留为队列终态。
- 有限重复任务另行核对 `debug/maafw.log` 中当前进程的原生任务身份、开始与终态；Host 根据累计成功次数临时写入授权的 `repeat_count`，执行结束后还原原次数。
- 当冻结的 `ContinueRunningWhenError` 为 `false`、Monitor 完整记录了有序前缀与具名失败且队列以失败结束时，已选但未开始的后续任务可作为未执行项进入重试。

验证归属见[Maa 覆盖归属](../reference/maa-coverage.md)，组件命令见[定向验证](../development/validation.md)。
