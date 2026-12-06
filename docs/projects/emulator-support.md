# EmulatorSupport 0.5.0

面向 Host `0.18.0` / SDK `0.1.0`。本插件负责模拟器厂商语义与实例选择策略；Host 负责安装目录/工具/文件快照、进程与资源授权、超时取消、ADB、Android 应用控制与媒体生命周期。插件源码不绕过 SDK 直接访问文件系统、注册表、网络或进程；PC 专用脚本无法获取 Android 目标能力。

## 厂商支持规则

| 厂商 | 发现与实例识别 | 固定控制参数 | ADB 与关闭规则 |
|---|---|---|---|
| 雷电模拟器 14 | 从独立发现的厂商安装目录核对签名及 `dnplayer.exe` 产品主版本，再以同目录 `ldconsole.exe` 枚举；解析 `list2` 的 10 列与 7 列输出，兼容含逗号标题与代码页 936 | `launch --index <index>`、`quit --index <index>` | 绑定任务端点 TCP 端口 `5555 + index × 2`，用随附 `adb.exe` 截图；关闭须确认选定设备离线 |
| MuMu 6.8.8.0 NX（Android 15） | 用 `nx_main/MuMuManager.exe info -v all` 按索引枚举，停止时读取虚拟机配置的 ADB 转发端口，运行时读取管理器报告的实时环回端口。 | `control -v <index> launch`、`control -v <index> shutdown` | 使用 `nx_main/adb.exe`。 |
| BlueStacks Desktop 16 | 核对 `BlueStacks_polar` 安装与 `HD-Player.exe` 产品身份；逐个识别当前 Windows 用户的已注册访客，使用各自 `.conf` 中的运行端口或配置端口 | 由用户在厂商软件中启停 | 开启厂商环回 ADB 后，经随包 `HD-Adb.exe` 的独立环回服务接入并截图 |

## 身份指纹、代次与接入安全

- **完整来源指纹**：每次安装绑定物理根目录、控制程序与随附 ADB 的路径、物理 ID、SHA 与修订；配置文件保留原字节 SHA、物理 ID、修订与相对路径（严格解码 UTF-8 或带 BOM 的 UTF-16）。目标指纹绑定完整来源证据、明确实例、端点与映射，不依赖显示名或进程名；更新、重装、换工具或端口变动须重新发现与冻结。
- **雷电 14 与 BlueStacks 16 运行细节**：雷电 14 的 10 列输出在状态 `2` 时保留实例与 TCP 端口，并从启动行省略 PID；单一厂商失败不掩盖另一厂商，空列表、未知输出、非零退出、超时、缺 ADB 与缺配置各有独立诊断。鉴于索引与实例 ID 可能在删除后复用，会话首次操作须获取 Host 签发且绑定真实实例代次的证据（后续变化立即拒绝）；取消仅撤销 Host 签发的动作 ID。BlueStacks 访客关机后状态端口可能残留，因此 Host 在执行时复核监听进程、映像与 Windows 用户，并在接入时经 ADB 核验在线状态（端口变化须重新发现），虚拟机启停始终交由用户管理。
- **SDK 契约与库存作用域**：SDK 提供 `IEmulatorRegistration`、`IEmulatorInventory`、`IEmulatorHost` 与 `IEmulatorSession`；manifest 须成对声明 `emulators` 与 `emulator.provide`，原包激活发布后才可调用，撤销时取消并排空在途调用。`EmulatorInventoryScope` 持有目录、控制程序、运行文件与配置原字节只读句柄，仅运行布局声明的枚举参数，待管道与整个 Job 停止后才返回结果。库存入口独立定位厂商安装，核对目录布局与程序签名后运行枚举。Android 脚本绑定 Host 已登记的实例，执行时复查实例代次，运行期沿用 Host 的 Android 命令、ADB 与截图 owner。

## 验证入口与厂商文档

`tests/emulator-support/verify.py` 实编生产源码并绑定准确 SDK 包，使用合成 Host 工具、ADB 与媒体记录验证三家厂商的格式与参数、多安装/同名歧义、来源字节变化、实例/PID 复用、错误码与超时、设备重连、截图失败与取消；真实 CLI 与实机资格另行验证。

参考资料：[雷电 CLI 开发者指南](https://help.ldmnq.com/docs/LDPlayer-ming-ling-hang-kai-fa-zhe-shi-yong-shuo-ming/n)、[雷电 ADB 使用说明](https://help.ldmnq.com/docs/lei-dian-mo-ni-qi-ADB-ming-ling-shi-yong-shuo-ming/n)、[BlueStacks Desktop 接入说明](https://support.bluestacks.com/hc/en-us/articles/50160237316237-How-to-Use-BlueStacks-Desktop-with-AI-Agents)、[BlueStacks Desktop ADB 参考](https://www.bluestacksdesktop.com/skill/bluestacks-desktop/SKILL.md)、[Android ADB screencap](https://developer.android.com/tools/adb#screencap)。
