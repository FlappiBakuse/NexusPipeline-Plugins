# NexusPipeline 官方插件

本仓库为 NexusPipeline 提供脚本接入、游戏签到、活动日历、外观定制与运行辅助等官方插件。插件不包含游戏本体，八个专项插件也不包含对应的上游自动化软件。普通用户无需安装 Node、.NET SDK，也不需要自行编译。

本文档对应本地开发候选版本：Host 0.18.0、官方插件 0.5.0、SDK 0.1.0。源码版本号并不代表已正式发布，也不代表已通过真实平台验收。普通用户请先阅读[安装与第一次使用](docs/user/README.md)；开发者请查阅[完整文档导航](docs/README.md)。

## 选择插件

| 插件 | ID | 用途与前提 | 使用入口 |
|---|---|---|---|
| [自定义壁纸](docs/user/managed.md#customwallpaper) | `custom-wallpaper` | 管理背景图片、轮换策略与模糊/透明度效果 | 应用设置 |
| [模拟器支持扩展](docs/user/managed.md#emulatorsupport) | `emulator-support` | 控制雷电模拟器 14，或接入已启动的 BlueStacks Desktop 16 | 支持 Android 的脚本目标设置 |
| [游戏活动](docs/user/managed.md#gameactivities) | `game-activities` | 订阅支持的游戏与区服，查看活动详情与倒计时 | 「今日概览」活动卡片 |
| [游戏签到](docs/user/game-checkin.md) | `game-checkin` | 为自己的平台账号建立每日签到任务 | 「游戏签到」页面 |
| [实时截图窗口](docs/user/managed.md#livescreenshot) | `live-screenshot` | 预览当前运行任务所绑定的游戏或模拟器画面 | 正在运行的任务卡片 |
| [MaaFramework 框架直驱](docs/user/managed.md#maaframework) | `maa-framework` | 直接读取并运行受支持的 MaaFramework 项目与资源 | 脚本与账号绑定编辑区 |
| [蔚蓝档案爱丽丝助手](docs/user/specialized.md#baah) | `baah` | 已安装 BAAH 并保存好账号配置 | 专项脚本与账号绑定 |
| [更好的原神](docs/user/specialized.md#bettergi) | `bettergi` | 已安装 BetterGI 并保存好一条龙配置 | 专项脚本与账号绑定 |
| [终末地小助手](docs/user/specialized.md#maaend) | `maaend` | 已安装 MaaEnd 并选定自动启动实例 | 专项脚本与账号绑定 |
| [星塔助手](docs/user/specialized.md#maastellasora) | `maas` | 已安装 MaaStellaSora 并保存好实例配置 | 专项脚本与账号绑定 |
| [三月七小助手](docs/user/specialized.md#march7thassistant) | `march7th` | 已安装 March7thAssistant，且保留 Launcher 与 Assistant | 专项脚本与账号绑定 |
| [ok-nte 日常](docs/user/specialized.md#oknte) | `oknte` | 已安装 ok-nte 并配置好日常事项 | 专项脚本与账号绑定 |
| [ok-ww 日常](docs/user/specialized.md#okww) | `okww` | 已安装 ok-ww 并配置好日常事项 | 专项脚本与账号绑定 |
| [绝区零一条龙](docs/user/specialized.md#zzzonedragon) | `zzzonedragon` | 已安装绝区零一条龙并选定单一账号实例 | 专项脚本与账号绑定 |

## 开始使用

1. 在 Host 的「插件中心」挑选所需插件，确认版本、来源与前置条件后安装并启用。
2. 若界面提示需要重启，先完成重启，再前往上表对应的使用入口。
3. 专项插件请先核对已有上游配置、账号与任务列表；通用插件建议先完成一项最小设置。关于首次自动快照与手动读取配置的区别，见[用户入口](docs/user/README.md)。
4. 建议先手动执行一次并核对结果，确认符合预期后再开启定时计划。如果界面提示“结果待确认”，请先查看原操作结果，避免重复触发签到、领奖等外部动作。

BAAH 日志与配置修复、OkNTE 日常入口、签到网页登录、即时设置与编辑草稿均由各自插件独立维护。日常操作步骤见[当前操作与排障](docs/user/README.md#当前操作与排障)，技术实现范围见各插件的[项目参考](docs/README.md#项目参考)。

## 开发入口

- [开发入门](docs/getting-started/development.md)：准备开发环境并完成首次切片构建。
- [贡献指南](CONTRIBUTING.md)：开发流程、验证原则与文档同步规范。
- [AGENTS](AGENTS.md) → [任务地图](docs/agents/README.md)：AI Agent 按模块快速定位代码与检查项。
- [完整文档导航](docs/README.md)：面向用户、作者、开发者与发行的全量索引。

本仓库自有代码与文档的许可证见 [LICENSE](LICENSE)。插件所引用的上游项目与第三方运行时保留各自原有许可；Maa 原生运行时按包内声明交付。
