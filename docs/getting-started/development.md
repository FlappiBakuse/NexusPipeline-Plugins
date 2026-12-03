# 插件开发入门

本指南的目标是选定一个插件，并基于真实 Host SDK 完成最小切片构建。普通用户的安装与使用步骤见[用户指南](../user/README.md)，完整协作流程见 [CONTRIBUTING](../../CONTRIBUTING.md)。

## 开发环境与路径约束

准备配套的 Host 与 Plugins 源码根目录、独立的仓外工作目录以及目标插件。CI 环境采用 Windows、Python 3.13、Node 24 与 .NET 10 稳定版 SDK；两仓各自的 `global.json` 均从 `10.0.100` 起选用稳定功能带，其余依赖版本以工程文件与原生锁为准。

只需准备本次任务涉及的工具链。依赖、构建产物、测试实例与报告均写入显式仓外目录（下文以 `C:\NexusWork` 为例），切勿在源码树内运行 `npm install`，也不要把用户的真实运行目录当作测试夹具。

## 按任务定位源码

| 修改目标 | 源码起点 | 延伸文档 |
|---|---|---|
| 上游程序参数或配置发现 | 专项 `adapter/discovery.js` | [专项作者指南](../authors/specialized-adapters.md) |
| 任务解析、日志与重试逻辑 | 专项 adapter 与 `sources.json` | 对应[项目参考](../README.md#项目参考)与 `upstream.json` |
| managed 插件业务 | 目标插件内的 Domain、Application、Host 层 | [managed 作者指南](../authors/managed-extensions.md) |
| 插件浏览器模块 | 目标插件 `frontend/src` 与共享 `frontend-ui` | [前端开发](../development/frontend.md) |
| 构建与插件包缺项 | `extension.json` 与当前构建/打包脚本 | [构建指南](../development/building.md) |

## 完成第一次切片构建

1. 集中完成选定的代码改动与必要断言（初次上手可直接基于当前源码）。
2. 按[SDK 输入](../development/building.md#sdk-输入)从配套 Host 生成真实 SDK 与独立消费者回执并更新 SDK 锁（已有有效同源回执可直接复用）。
3. 在 Plugins 仓库根目录选择一个插件切片执行构建，例如：

```text
python -B tooling/build_specialized_slice.py --extension oknte --sdk-receipt <真实SDK消费者回执绝对路径> --output <本轮仓外specialized根>
```

构建成功后会打印 `PASS` 与实际的 `build-receipt.json` 路径，并在仓外生成 manifest 与拼接后的 adapter。此命令验证 SDK/源码绑定与 JS 语法，产品行为向量与 Host/Jint 验证须按[验证指南](../development/validation.md)另行选用。

4. 如需产出可安装插件包，按[插件包](../development/building.md#插件包)消费实际构建回执。普通目录或单个 DLL 均不具备安装资格，正式安装必须通过 Host 原包入口完成。

## 常见排查与后续

遇到 SDK 不匹配时，先依次核对 Host 生成器、`contracts/sdk-source-lock.json`、原包摘要与导入回执，切勿手改指纹。构建失败请查阅本次原生日志；Maa 直驱缺少原生运行库时按其 `runtime.release.json` 准备，纯数据专项无需 worker 或原生 DLL。

前端、managed 与 Jint 验证分别选用各自的[最低验证层](../development/validation.md)。若缺少 Windows、浏览器或真实厂商环境，须如实记录 `NOT_RUN` 并注明已有结果的实际覆盖范围。
