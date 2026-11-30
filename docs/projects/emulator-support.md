# EmulatorSupport 0.5.0

目标 Host 0.18.0 / SDK 0.1.0。插件拥有厂商语义和选择策略，Host 拥有安装/文件/工具快照、进程与资源授权、超时取消、ADB、Android 应用和媒体生命周期。源码不使用文件系统、注册表、网络或进程旁路。PC 专用脚本不能获得 Android 目标。

| 厂商 | 发现与实例 | 固定控制 argv | ADB 与关闭 |
| --- | --- | --- | --- |
| 雷电 14 | Host 从厂商登记的目录或明确选择的安装根验证 `dnplayer.exe` 的产品主版本，再用同目录的 `ldconsole.exe` 枚举。解析 `list2` 十列及七列，支持逗号标题及代码页 936 | `launch --index <index>`、`quit --index <index>` | 按 `5555 + index × 2` 绑定任务填写的 TCP 端口，通过随附 `adb.exe` 截图。关闭需确认所选设备离线 |
| BlueStacks Desktop 16 | Host 核对 `BlueStacks_polar` 安装和 `HD-Player.exe` 的产品身份。当前 Windows 用户只接入一个已注册访客，端口取其 `.conf` 的 `status.adb_port`，范围为 6610–6619 | 在厂商软件中启动和关闭桌面 | 开启厂商的环回 ADB 开关后，通过随包 `HD-Adb.exe` 的独立环回服务接入并截图 |

每个安装携带物理 root、控制程序及 bundled ADB 的路径/物理 ID/SHA/revision。配置保留原始字节 SHA、物理 ID、revision 与相对路径，严格解码 UTF-8 或带 BOM 的 UTF-16。目标指纹绑定完整来源证明、明确实例、端点与候选映射，不依赖显示名或进程名。更新、重装、替换工具、配置或端点变化必须重新发现与冻结。

雷电 14 逐个识别厂商报告的合法实例。十列输出在状态 `2` 时保留实例及 TCP 端口，从启动行中省略进程 ID。ADB 就绪由 Host 核对。单一厂商失败不隐藏其他厂商，空列表、未知输出、非零退出、超时、ADB 缺失和配置映射缺失有各自的诊断。

数字索引和实例 ID 可能在删除后复用。会话首次操作须取得 Host 签发且绑定实际实例 generation 的证据，后续变化立即拒绝。ADB 会话须匹配该证据、目标、端点与设备身份。Host 使用 `adb -s <endpoint> exec-out screencap -p` 捕获并核对 PNG 媒体。雷电关闭使用选定索引的官方命令，并确认任务绑定的设备离线。取消仅撤销 Host 签发的动作 ID。

BlueStacks 的状态端口在访客关机后可能保留。Host 在发现和执行时核对监听进程、映像和 Windows 用户，在接入时用 ADB 验证设备状态。端口变更后需重新发现。应用的启动和退出按任务设置执行，BlueStacks 窗口和虚拟机由用户管理。

`tests/emulator-support/verify.py` 实际编译生产解析、发现、选择和会话源码并绑定准确的 SDK 包，使用合成 Host 工具、ADB 与媒体记录。覆盖两家厂商的格式与命令参数，以及多安装、同名与歧义、来源字节变化、实例与 PID 复用、错误码与超时、设备重连、截图失败和取消。实际 CLI 和设备资格单独验证。

固定 SDK 提供 `IEmulatorRegistration`、`IEmulatorInventory`、`IEmulatorHost` 和 `IEmulatorSession`。
managed manifest 的 `emulators` 与 `emulator.provide` 必须成对声明；原包生产入口实际注册 `vendors`。
Host 只有在安装激活发布后才能调用，撤销取消并排空进行中的调用，旧对象失去使用权。

`EmulatorInventoryScope` 从 Host 明确给出的根捕获目录、控制程序及其运行文件、配置原字节，
保持原物理身份和只读句柄，只准许执行布局声明的枚举参数。程序返回、管道完成及整个
实际 Job 停止后才返回结果；超时同样先停止。
库存入口已接入注册表和显式便携根、正式 Android 脚本选择及计划冻结。运行期采用 Host 的 Android 命令、ADB、截图与收集 owner。


厂商资料见 [雷电 CLI 开发者指南](https://help.ldmnq.com/docs/LDPlayer-ming-ling-hang-kai-fa-zhe-shi-yong-shuo-ming/n)、[雷电 ADB 使用说明](https://help.ldmnq.com/docs/lei-dian-mo-ni-qi-ADB-ming-ling-shi-yong-shuo-ming/n)、[BlueStacks Desktop 接入说明](https://support.bluestacks.com/hc/en-us/articles/50160237316237-How-to-Use-BlueStacks-Desktop-with-AI-Agents)和 [BlueStacks Desktop 官方 ADB 操作参考](https://www.bluestacksdesktop.com/skill/bluestacks-desktop/SKILL.md)。截图命令见 [Android ADB](https://developer.android.com/tools/adb#screencap)。
