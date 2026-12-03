# MaaEnd 专项

实例与启动参数由 [discovery.js](../../plugins/specialized/maaend/adapter/discovery.js) 维护，锁定支持身份见 [upstream.json](../../plugins/specialized/maaend/upstream.json)；纯数据包形态、冻结只读资料与 Host 配置恢复的共同规则见[Maa 数据专项共同边界](../authors/specialized-adapters.md#maa-数据专项共同边界)。

## 实例发现、编辑与前置任务

- **自动启动实例**：MaaEnd 以 `settings.autoStartInstanceId` 唯一匹配目标实例，启动参数为 `--autostart --quit-after-run`。若未设置、目标缺失或存在歧义，返回阻断诊断，须通过配置编辑选定有效自动实例。
- **首次配置编辑**：枚举 `config/mxu-*.json` 下的独立实例（官方包首次保存创建 `config/mxu-MaaEnd.json`）。打开上游程序时仅带入当前选择；保存时只能保留一套实例，其 ID 将作为账号配置的自动启动实例。编辑结束后，安装目录中原有的全部实例与自动启动设置完整还原。
- **前置任务（`pretask`）**：按顺序从主 interface 及声明的导入闭包收集前置任务，保留身份、选择、依赖与配置校验（`tests/specialized/maaend/cases.mjs` 中的 `tasks/pretasks/LaunchGamePC.json` 对齐 3.2.0 的 PC 前置夹具）。PlayCover 前置与关闭任务保留定义，但在 Windows 上不纳入执行计划。

## 日志观察与未执行判定

- 原版英文输出 `Running pre-task` 与 `Pre-task completed` 仅归属同名的已选前置任务；普通业务任务沿用各自的开始与终态配对。
- 业务任务结果依据五语种成对外层事件判定，严格核对来源、顺序、缺终态与失败保留；未知任务与原配置原样保留，重试只投影已知且获准选择的任务。
- 判定未启动任务时，标准输出须覆盖按顺序到达的任务，同时 MaaFramework 文件日志须给出同一进程和任务队列的原生终态与停止事件；标准输出若出现解码断点，立即撤销该来源的任务归属。

验证归属见[Maa 覆盖归属](../reference/maa-coverage.md)，组件命令见[定向验证](../development/validation.md)。
