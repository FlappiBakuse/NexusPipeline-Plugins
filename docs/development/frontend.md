# 前端：公共控件、集合与任务状态

各插件前端统一以 `createFrontend(transport)` 为生产入口，业务页面与受控测试共用同一套实现（测试夹具只替换底层 I/O）。所有模块均以 Host 公开 SDK 为边界，复用公共 Custom Elements 与主题样式变量。

## 四个浏览器模块

| 插件 | 挂载表面 | 核心用户任务 |
|---|---|---|
| `custom-wallpaper` | `settings.panels` | 上传、选用、排序、轮换与显示效果 |
| `game-activities` | `overview.cards` | 游戏订阅、内容进度、轮播、详情与刷新 |
| `game-checkin` | `application.navigation`（`/plugin/game-checkin/tasks`） | 签到任务、计划、凭据、登录与结果 |
| `maa-framework` | `automation.script.editor`、`automation.binding.editor` | 来源、任务、选项、预览与保存 |

`emulator-support` 与八个数据专项没有独立浏览器模块。

## 公共控件与样式统一

`plugins/managed/frontend-ui` 已封装控件、模态弹窗、多语言订阅与可见图片等公共辅助，优先复用 SDK 的 `nexus-` 元素与 `frontend-ui`，避免在单个插件内重复实现 `busy`/`disabled`、确认归属、语言监听或资源释放。

修改前先查 [公共封装](../../plugins/managed/frontend-ui/src)、[Host 元素清单](https://github.com/FlappiBakuse/NexusPipeline/blob/next/contracts/ui-elements.json) 和一个已有插件调用方。能组合现有控件时直接组合。确需自绘时，记录缺少的能力、归属和回归场景。轮播图、签到结果图形等专用内容可由插件绘制，输入、菜单、确认、排序与键盘行为仍交给公共控件。

- 数值字段共用 `nexus-number-input`，只约束外层宽度。避免插件覆盖它的 display 或另做加减按钮。触屏上左右各留 48 px 给步进，中间保留直接编辑区。壁纸设置复用折叠卡正文内距，活动订阅在行内分配控件宽度。
- 同级动作与相邻操作组使用 `--nx-action-gap`，桌面 12 px，窄屏或粗指针 10 px。Maa 脚本与项目操作间距相同，首组距来源字段 16 px。窄屏保存独占一行，编辑器内宽不超过 358 px 时其余动作也切为单列。长译文允许换行。
- 签到任务卡与宿主管理卡同轴，桌面内距 16 px、手机 14 px。通过 `--size` 给图标按钮设定 34 或 44 px 的实际尺寸，避免用缩放改变命中区域。

集合与排版约定：

- 成组开关使用 `nexus-switch-list`，由组件统一绘制外框与可见项间分隔线。
- `.plugin-field` 使用 Host 的 `--nx-form-label-gap` 连接标签与控件，表单栈与网格行间使用 `--nx-form-group-gap`，组合控件与校验反馈留在同组。
- 自绘内嵌区块标注 `data-surface="raised"`；带框卡片、字段与动作按钮统一采用 `1px solid var(--nx-color-border)` 与 `--nx-surface-shadow`，无框空态与分组保持平贴；圆角严格复用宿主变量（独立卡片/弹窗 `--nx-radius-lg`、内嵌区块/浮层 `--nx-radius-md` 均为 10 px，常规操作 `--nx-radius-sm`，紧凑徽标 `--nx-radius-compact`），同一媒体框下的图片与遮罩共用一次裁切。
- `nexus-collapsible-card` 为标题与正文提供同一底色，设置分类与宿主共用单一展开/置顶 owner；有序集合复用公共 `sortable`/`drag-handle`（校验身份集合并保留草稿与焦点）。
- 嵌入 `<form>` 的非保存原生按钮须显式声明 `type="button"`，仅保存走明确提交路径；插件通过公开表面和窄能力交互，不访问 Host 私有 DOM、Vue 实例或全局 store。
- 字段帮助调用 `frontend-ui/src/field-help.ts` 的 `fieldHelp(panel, anchor, content, signal)`（锚点挂载后再绑定，子编辑器传自身 signal，已有明文说明不重复，秘密值不进入帮助，placeholder 仅提示空值格式或配置状态）；其余控件交互细节归 Host [前端 ABI](https://github.com/FlappiBakuse/NexusPipeline/blob/next/docs/reference/frontend-abi.md)。

## 状态与拥有期

`SurfaceContext` 与 surface 传递实例、任务、取消信号与可见性：页面隐藏、卸载、切换账号或新 attempt 时取消旧只读请求，晚到响应核对身份并释放图片租约；已受理写入则由原操作 owner 独立结算。

| 模块或状态 | 归属与行为 |
|---|---|
| 游戏活动设置 | 本地草稿仅在点击保存时交由激活期命令 owner 提交；取消或关闭丢弃，失败保留编辑 |
| 自定义壁纸 | 激活期命令 owner 即时提交，失败还原确认值，未知结果只读核对原操作 |
| 签到任务、Maa 项目与绑定配置 | 通过 `ExtensionSurface.drafts` 按实例、插件与目标保留实际编辑，未修改表单关闭即释放 |
| 敏感输入 | 通过 `drafts.protect` 存放在专用内存并配清除回调，重开默认遮罩，披露与登录授权独立核验 |
| 已受理或未知保存 | 原操作草稿 owner 保留 `operationId`，签到与 Maa 在页面可见时自动只读核验，卸载只释放读资源 |
| 父子编辑协同 | `guardCancel` 递归检查整棵子树，`settle` 结清所属状态，`onParentSaved` 保留独立配置编辑 |

重开未保存草稿时弹一次 Toast 提醒，已有目标恢复后标记变动字段与开关（首次编辑与新建保持普通样式），保存成功更新基线，普通快照刷新保留未提交编辑。删除本次新增的定时项时调用展示 owner 的 `discardNewItem(id)` 清除该项基线（已保存项保留原基线供撤销重建）。警告样式消费宿主 `--warning` 变量以同步深浅主题。公共规则详见 Host 的[编辑草稿](https://github.com/FlappiBakuse/NexusPipeline/blob/next/docs/reference/frontend-state.md#编辑草稿)与[编辑草稿能力](https://github.com/FlappiBakuse/NexusPipeline/blob/next/docs/reference/extension-frontend.md#编辑草稿能力)。

## 登录失败与白屏的最小诊断

原生登录窗口提供刷新、完成并验证与取消操作：验证失败保留隔离会话方便重试，成功后清理窗口、Cookie 与捕获值，取消与迟到响应严格绑定原会话。

诊断日志按「窗口创建 → CDP → 导航 → DOM ready → 加载完成 → 取消清理」分段记录（仅输出阶段、错误码、来源类别与清理结果，绝不输出 Cookie、Token 或带查询参数的 URL）：主 frame 导航网络错误保留窗口并在顶部提示刷新重试（刷新重载当前官方页，加载失败则重试原导航）；捕获初始化或进程故障直接结束会话。原生测试使用断连后可恢复的本地 HTTP 页面验证刷新、核验与取消；官方页面观测不输入账号也不触发签到。

## 错误反馈、首屏准备与构建入口

- **错误反馈**：发起提交的按钮或任务行展示当前进度，错误以 Toast 呈现并保留草稿。签到与 Maa 遇待确认回执时沿原操作短间隔自动核验，超时转静态提示并在可见且在线时低频补读（Maa 恢复与重试须在原编辑区显式授权）；活动轮询失败可保留旧缓存并在帮助中展示最近成功时间。新增错误码须有真实界面或日志消费者，共享 `frontend-ui` 在展示层按当前语言翻译（切换语言同步刷新现有 Toast，原错误与操作 ID 不变）。
- **首屏与隐藏窗口准备**：Host 展示主界面前等待异步 `activate`，随后等待当前页与全局外观 `mount`（总预算 30 秒，超时取消并提供重试）。插件在 `activate` 内预读默认只读状态与本地缓存（活动直接用总览与 `read-cached-cover` 渲染轮播，轮播可见后再读 `read-feed` 与首图缓存，悬停/聚焦详情入口可提前预取首图；壁纸预读当前本地图，签到预读任务列表），不等待外部网络图片或触发业务动作。图片采用与页面可见性无关的独立原始 Blob 解码，禁止依赖隐藏页面的 `HTMLImageElement.decode` 或绘制帧。活动卡片使用 Host 下发的 `--nx-dashboard-height`、`--nx-dashboard-aspect` 和 `--nx-dashboard-min-height`，裁剪视口随卡片变化。尺寸、排序与偏好均由 Host 布局编辑器管理。
- **构建与验证**：前端构建命令见[浏览器模块](building.md#浏览器模块)，浏览器夹具场景见[前端单模块](validation.md#前端单模块)。相关源码：[build_frontend.mjs](../../tooling/build_frontend.mjs)、[fixture.mjs](../../tests/frontend/fixture.mjs)、[CheckInBrowserLogins.cs](../../plugins/managed/game-checkin/src/Application/CheckInBrowserLogins.cs)。
