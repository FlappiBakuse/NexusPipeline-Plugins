# GameActivities 0.5.0

面向 Host `0.18.0` / SDK `0.1.0`。业务代码集中在 `plugins/managed/game-activities`，不含独立脚本或游戏执行入口。

## 核心规则一览

| 维度 | 当前实现 |
|---|---|
| 活动来源 | SRA `api/v1/activity/` 下的 `ba-cn`、`ba-jp`、`ba-global`、`ys`、`end`、`xtlr`、`sr`、`ww`、`zzz`、`nte`、`nte-en-US`，共 8 款游戏、11 个活动源 |
| 解析字段 | 根级：`version`、`versionName`、`startTime`、`endTime`、`cover`、`activities`；活动项：`name`、`description`、`startTime`、`endTime`、`cover`、`kind`（不发布公告外链与抽卡记录） |
| 配置模型 | 默认无订阅；维护完整 8 游戏 `gameOrder`；BA 选 `cn`/`jp`/`global`，NTE 选 `cn`/`global`；轮播间隔 `-1`（关闭）或 `10–120` 秒，交互时自动暂停；未订阅游戏的进度选项随配置保留 |
| 并发与保存 | 设置走 Documents CAS 与 `operationId`（丢响应按原操作只读核对并同步最新文档）；单源缓存独立 CAS，不重试覆写并发胜出结果 |
| 刷新预算 | 最多 4 个 feed worker，单源结束即补位，手动刷新合并新增待刷源并唤醒空闲槽，同源保持单飞去重。SDK HTTP 总并发上限 4（feed 与封面共用），单请求含等槽 15 秒预算；封面另设最多 4 项独立门禁。worker 独立持有请求、解析与逐源提交，不以单次 HTTP 预算卡整轮刷新 |
| 调度与退避 | 按订阅源最早的检查时间和已核实活动边界唤醒，配置或刷新变化后重算期限。成功结果每 6 小时重检，活动时间边界前后 15 分钟各检查一次；手动刷新 60 秒持久冷却；失败按 `1 / 5 / 30 / 120` 分钟退避并尊重有界 `Retry-After` |
| 缓存与详情 | 远端正常返回空列表替换旧数据，失败保留旧缓存与 `lastGoodAt`；单源独立文档，未知格式不覆盖。总览元数据与活动详情分次传输（详情校验 feed 身份与最低修订），轮播切换取消旧读，已开详情随订阅同步 |
| 生命周期 | 订阅代次取消与迟到丢弃；唯一 scope 初始化任务等待宿主发布信号并隔离调用 `ExecutionContext`；停止时取消在途请求并清空内存图片缓存，不删设置或持久缓存 |
| 时间解析 | 显式 `Z`/偏移优先；11 个已知源的无偏移时间按 `UTC+8` 解释；未知来源或非法日期保留原值与 `unknown`；按浏览器本机时区展示并覆盖夏令时重复小时 |
| 图片安全与缓存 | JSON 引用绑定 SHA ID，仅允许 8 个精确 HTTPS origin（不接受客户端 URL，manifest 不用通配符）；校验 PNG/JPEG/WebP MIME 与文件签名，单张 ≤ 8 MiB，内存上限 32 MiB / 128 项（TTL 淘汰），SDK 持久图片库最多 32 项 / 32 MiB 并随文档原子 CAS 与有界淘汰 |
| 前端交互 | 生产 `createFrontend` + SDK `invoke`/`image`/`subscribe`；轮播无边框箭头支持悬停与键盘，可见卡片预读详情与首图缓存，悬停/聚焦详情入口提前预取首图并优先加载前两条活动图片，其余按可见性队列加载，已结束活动默认折叠；设置保存生效、取消或关闭丢弃；手动刷新直接采用 `refresh-all` 返回总览并合并本地通知 |

## 来源依据与界面布局

来源字段夹具位于 `tests/game-activities/fixtures`，`provenance.json` 固定原始 JSON SHA 与官方 URL。经 11 份官方 JSON 核实的 8 个封面 origin 为：`resource.starrailassistant.top`、`web.hycdn.cn`、`i0.hdslb.com`、`prod-alicdn-community.kurobbs.com`、`webusstatic.yo-star.com`、`fastcdn.mihoyo.com`、`sdk.hoyoverse.com`、`yh.wanmei.com`。

活动详情页用公共徽章紧邻游戏名展示区服，时区说明与数据来源同行排列（窄宽自动换行）；可用封面与完整介绍分列排布，窄窗下封面移至介绍下方；封面未就绪或不可用时，活动文字占满卡片宽度。

## 验证入口

- **后端组件**：`tests/game-activities/verify.py`（接收 SDK 回执、共享缓存与仓外输出，可选 `--source-fields` 校验仓外官方 JSON），实编产品源码与真实 SDK 包，以受控 Host ports 覆盖源字段、时间、配置、缓存、并发、图片、DTO 派发与 scope 清理。
- **前端浏览器**使用 `tests/frontend/fixture.mjs --extension game-activities` 验证轮播、详情、订阅设置和封面布局。

## 封面请求的作用域

来源内容更新时建立地址和封面 ID 的双向索引。命中内存前和发布读取结果前均核对当前选中来源。同一次选择中相同封面的在线请求共享一次下载，单个调用取消仅退出自己的等待。离线读取独立合并，不等待或发起网络请求。持久图片访问单独串行，保存时按全部来源保留引用，切换选择或卸载会取消旧请求。
