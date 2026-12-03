# Host 集成协议夹具

本目录存放供 Host 集成测试使用的插件协议模拟夹具，涵盖受控输出、日志、配置与模拟器厂商命令；Host 侧则保持通用的进程、权限与持久化测试场景，不在宿主产品代码中硬编码插件业务。

集成编译时，需显式将 `NexusPluginFixturesRoot` 指向本轮 Plugins 源码导出的 `tests/host-fixtures` 绝对路径（不从本机 Reference 目录读取；Host 产品构建不需要该输入）。Host 的 `OwnedWriter` 与 `AndroidTool` 通过通用 partial dispatch 消费这些源文件，编译回执会将逐文件身份计入构建复用判定。

真实插件包、SDK 回执与夹具输入须同属本轮源码，原生运行报告同步记录真实进程与包身份。未提供夹具输入时，通用 Host 夹具仍可独立编译；插件专属集成场景则在提供输入后执行。其中 `storage/emulator-inventory.json` 提供模拟器厂商工具名、枚举输出、目录与配置样例供 Host 通用装配，受控虚拟机通过允许原子替换的只读句柄轮询设备状态。
