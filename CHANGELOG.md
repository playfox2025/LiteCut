# 更新日志（CHANGELOG）

LiteCut 发布记录。版本号规则：**正式版 v1.0.0 留到 Android 手机版发布之后**；当前为正式版前的稳定版 **v0.9.2**。
产物与校验和见 `dist\SHA256SUMS.txt`；每版的证据、根因与验证步骤见 `docs\REPORT.md`、`docs\VERIFY.md`、`issues.md`。

## v0.9.2 — 2026-12-20

修复用户反馈的「按下播放后 2580×1080 画面瞬间缩小」（I-121）。

### Fixed
- **I-121**：暂停预览走 `FrameService.ExtractAsync`（`scale=W:H:force_original_aspect_ratio=decrease`，无补边），位图就是素材比例（2580:1080 = 2.389）；播放帧走 `VideoPumpPolicy.BuildArgs` 的固定 1280×720 画布并被 `pad=` 补成 16:9，`PreviewSurface.OnRender` 按位图的 `PixelWidth/PixelHeight` 调 `LayerGeometry.Fit`，暂停得 2579×1080、播放只得 1920×1080（宽度小 25%，且补边位图里实际内容只有 1280×536）。新增 `VideoPumpPolicy.FitFrameSize(width, height, contentWidth, contentHeight)` 按素材比例适配泵画布上限并取偶数（中 1280×536 / 高 1920×804 / 低 854×356；竖屏 1080×1920 → 404×720；16:9 源不变；未知尺寸兜底 = 原上限），`MainWindow.EnsurePlaybackVideo` 改用之；`BuildArgs` 的 scale/pad 不变。
- 打包脚本 `scripts\make-package.ps1`：测量前检测到 LiteCut 已在运行（单实例互斥会让测量进程秒退）时跳过冷启动/内存实测并警告，关闭实例后可 `-MeasureOnly` 补测。

### 实测（2026-12-20）
- 构建 0 警告 0 错误；全量测试 **114/114** 通过（3.7 s；新增 I-121 回归）。
- 真实 ffmpeg 8.0.1：旧画布 1280×720 内容只在行 92..627（上下黑条）；新画布 1280×536 内容行 0..535 铺满。真 `PlaybackVideoPump`（引用真实 App 程序集）50 s 起播 520 ms 内 8 帧 1280×536、30 fps 节拍、无 stderr。真实 `LayerGeometry.Fit`：暂停 2579.3×1080，修后播放 2579.1×1080（修前 1920×1080）。
- 绿色包 `LiteCut-v0.9.2-win-x64-green.zip` 99,428,550 B（94.8 MB）；安装程序 `LiteCut-v0.9.2-win-x64-setup.exe` 69,697,051 B（66.5 MB）；`dist\SHA256SUMS.txt` 已同步。
- **未测**：冷启动/内存（打包时用户自己的 LiteCut 正运行，脚本按检测跳过）；桌面安装版 GUI 复测等用户装 v0.9.2。

## v0.9.1 — 2026-12-20

修复 GitHub #3 反馈的「播放中音频突然截断」，并补齐播放喂料线程的故障日志。

### Fixed
- **I-119（GitHub #3）**：播放中音频突然无声。`AudioPlayer.Feed` 统计 PCM 峰值时对 `short.MinValue`（-32768，16 bit PCM 合法采样）调用 `Math.Abs((short)…)` 抛 `OverflowException`，被外层 `catch {}` 静默吞掉 → 喂料线程退出，waveOut 队列播完即无声（播放头由墙钟驱动，预览仍前进，所以并非 10 秒固定寿命）。4K 源首个 -32768 在 2.841 s（第 34 个 16 KiB 缓冲），MP3 源在 13.544 s。改用 `PcmLevels.PeakSample`（先提升 int 再取绝对值）+ `PcmLevels.PeakLevel`（归一化封顶 1）。
- 喂料线程异常不再静默：非停止状态下写 `audio-feeder-failed` 日志并把 `feeder: 类型: 消息` 追加进 `LastError`（随 `playback-stop` 的 `audioErr` 落盘）；槽位等待超 2 s 退出记 `audio-feeder-stalled`。

### 实测（2026-12-20）
- 构建 0 警告 0 错误；全量测试 **113/113** 通过（约 3.4 s；新增 PCM 峰值回归用例）。
- 真 `AudioPlayer` 复现台 `.tmp\repro-real`：修前 4K 从 0 播到 2.816 s 停；修后 4K 从 0 播 20 s → audioPos 20.21 s、峰值 1.0；MP3 从 17.000340 s 播 6 s → 6.21 s（修前 0.256 s）；MP3 从 0 播 20 s（跨 13.54 s 命中点）→ 20.04 s。
- 绿色包 `LiteCut-v0.9.1-win-x64-green.zip` 99,428,319 B（94.8 MB）；安装程序 `LiteCut-v0.9.1-win-x64-setup.exe` 69,707,672 B（66.5 MB）；冷启动 1904 / 871 / 857 ms（max 1904 < 2 s）；空闲 WorkingSet 164.4 MB / Private 127.3 MB（< 300 MB）。
- **未做**：桌面安装版 GUI 手测（安装副本仍 v0.9.0，等用户确认后再装）。
## v0.9.0 — 2026-12-19

正式版前的稳定版，冻结 PR 编辑手感（阶段 B）并做发布工程化。

### Added
- **A7 轨道目标**：点轨道头选中目标轨（左侧蓝条标记）；`Ctrl+9` 切视频目标轨、`Ctrl+0` 切音频目标轨；插入/插入粘贴按剪辑类型落到目标轨（覆盖粘贴仍落原轨）。
- **A9 空隙导航**：`Shift+;` 下一个空隙、`Ctrl+Shift+;` 上一个空隙（「剪辑」菜单同样入口）。
- **A6 逐帧波纹修剪**：`Ctrl+←/→` 修剪出点 ±1 帧、`Ctrl+Alt+←/→` 修剪入点 ±1 帧（带 `Shift` 为 5 帧），下游波纹跟动。
- **A5 Q/W/E**：`Q` 上一编辑点波纹修剪到播放头、`W` 下一编辑点、`E` 选中剪辑延伸到播放头。
- **A3 Roll**：`Alt` 拖动相邻剪辑交界，一侧变长一侧变短，总时长不变、单步撤销。
- **A4 Slip / Slide**：`Ctrl+Alt+←/→` 滑内容（Slip），`Alt+←/→` 滑位置（Slide，带 `Shift` 为 5 帧）；自动夹取素材与邻居边界。
- **A10 Speed 预留**：`Clip.Speed`（默认 1，限定 0.1–20，按倍速换算源区间 `SourceSpanUs`）；导出与属性面板在 Speed≠1 时给提示，暂不做变速渲染。
- 编辑点导航 `,` / `.`。
- 发布工程化：`LICENSE`（代码 MIT）、`THIRD-PARTY-NOTICES.md`（ffmpeg 8.0.1 GPLv3 声明）、`BUILD.md`、`CHANGELOG.md`、`.gitignore`、`.gitattributes`、`dist\SHA256SUMS.txt`。
- 测试夹具随源码：`tests\fixtures\`（`fixture-lcproj.lcproj` + 素材），干净克隆可直接跑全量测试。

### Changed
- 版本号统一为 `v0.9.0`（AppInfo / csproj FileVersion 0.9.0.0 / 打包脚本 / NSIS 默认值）；Android 端 README 同步标注 v0.9.0（尚无 Android 代码/APK）。
- `NuGet.config` 去掉 `.tmp\local-feed`（项目无 `PackageReference`，直接用 SDK 自带框架）。
- `tools\ffmpeg\ffmpeg.exe`（约 99 MB）不进 git 仓库；许可文本随源码，二进制按 `BUILD.md` 放置或随 Release 附件分发。

### Fixed
- **I-103**：英文界面下皮肤列表显示英文名（`SkinDefinition.NativeNameEn` / `DisplayName(locale)`，外部 `skins\*.json` 支持 `nameEn`）；中文界面保持原名。
- **I-104**：核对 exe 内嵌图标资源（7 帧，含 128/256 新设计）均为新图标；资源管理器里旧大图标是 Windows 图标缓存，需清缓存/重启 Explorer（未改代码，清缓存待用户授权）。
- **I-113**：安装程序打包带入了 `Config\` 导致体积从 66.5 MB 涨到 94.3 MB → 打包脚本与 NSIS 排除 `Config`；`.nsi` 需 UTF-8 BOM 否则 NSIS 报 `Bad text encoding`。

### 实测（2026-12-19）
- 构建 0 警告 0 错误；全量测试 **110/110** 通过（约 3.6 s；干净克隆补 ffmpeg 后 3.5 s）。
- 冷启动三次 1116 / 855 / 877 ms（最大 1116 ms < 2 s）；空闲 WorkingSet 164.2 MB / Private 128.4 MB（< 300 MB）。
- `LiteCut-v0.9.0-win-x64-green.zip` 99,427,068 B（94.8 MB）；`LiteCut-v0.9.0-win-x64-setup.exe` 69,702,089 B（66.5 MB）。
- 本地 `git init -b main` + 首次提交 + annotated tag `v0.9.0`；干净克隆预演通过（补 `tools\ffmpeg\ffmpeg.exe` → build 0 警告 → 110/110）。
- **未做**：T18 键鼠真机手测、T15 待复核项人工复核、安装/卸载在本机实跑、上传 GitHub（等用户确认仓库名与公开/私有）。

## Alpha_v0.2.1a — 2026-12-19

- 用户数据跟随 exe 目录（便携）：语言 `lang\`、皮肤 `skins\` 为单文件，放在安装目录可直接改/增删，删除外部文件回退内置；配置/日志/缓存/代理/临时收进 `<安装目录>\Config`，旧 `%LOCALAPPDATA%\LiteCut` 数据非破坏复制迁移。
- 界面语言标识 `zh-TW` 改名为 `zh-TC`（旧偏好自动迁移）；工具栏垃圾桶改用 PR 线性图标；核对并更新 exe 图标（含 16px 图标资源）。
- 测试 90/90（zh-TC 改名后复测 91/91）；绿色包 94.8 MB + 安装程序 66.5 MB；I-97..I-103。

## Alpha_v0.2.1 — 2026-12-19

用户体验反馈 14 条：视频/音频轨各自独立计数（每类 ≤8）并可删除、重编号；轨道头 PR 式垃圾桶按钮（hover 淡绿/淡红 + ToolTip）；预览代理预设可增/改/删（默认 1080p 1920×1080@30）；新增 6 套配色皮肤（机架灰·电光蓝、青柠绿·炭黑灰、烈焰橙·深夜黑、晴空蓝·雪雾白、丁香紫·晨雾灰、曜石黑·荣耀金）与浅色柔化；繁体中文；导出加「使用素材规格」预设；预览留白用面板底色并支持边缘/中线吸附；21:9 等非 16:9 素材自动适配序列；`,` / `.` 跳编辑点；语言/皮肤列表旁「打开文件夹」按钮；图标核对。测试 87/87。

## Alpha_v0.2.0 — 2026-12-16

- 工作区迁到 `I:\software\LiteCut`；PR 风格 UI。
- 时间轴右侧纵向滚动条 + 轨道区滚轮上下；横向滚动条像素口径并随缩放联动。
- 预览中拖动画面/文字调位置、缩放、旋转（属性面板「变换」）；`T` 新建文字，PR 式文字属性（内容/字体/字号/粗斜体/行距/对齐/填充/描边/背景/阴影）+ 预览手柄 + 导出文字合成（临时 PNG 在导出后清理）。
- 多图层预览；导出文字层叠加；序列自适应画面素材。测试 79/79；绿色包 94.8 MB + 安装程序 66.4 MB；I-79..I-83。

## Alpha_v0.1.1 — 2026-12-15

- 音量滑条焦点时 `←/→` 调 ±0.5 dB、鼠标滚轮调音量（上下键不再改音量）。
- 预览代理默认 1080p（1920×1080）@30fps，可在「设置 → 通用 → 预览代理」增/改/删预设。
- 预览画质下拉框整框可点；设置/导出窗口改自绘标题栏；深色皮肤列表去掉「· PR」后缀。测试 73/73；I-74..I-78。

## Alpha_v0.1.0 — 2026-12-15

- 音量范围扩大到 ±100 dB、每小格 0.5 dB；保留滑条上方参考线并在两端加 `-100` / `+100` 标注；修复拖动滑条每次只移动一小格。
- 开始同时输出 exe 安装程序（NSIS 3.05，按用户安装、快捷方式、卸载项）。测试 71/71；I-72/I-73。

## v0.2.1 — 2026-12-14

- **I-70**：修复播放时只有声音、预览卡住——去掉 `-ss + -re` 的双重延迟，改为时钟节拍取帧（首帧约 94 ms），pump 按剪辑/尺寸/位置跳变复用。
- **I-71**：修复图片剪辑在预览中不显示（`SequenceComposition.VideoAt` 把 Image 当做音频跳过）。
- 测试 70/70；绿色包 99,378,939 B（94.8 MB）；冷启动最大 913 ms。

## v0.2.0 — 2026-12-14 前

- 编辑内核 A8/A1/A2：可嵌套事务化撤销（快照栈，容量 200 步）、插入放置、波纹删除。
- 多图层预览、文字/变换基础、时间轴滚动与缩放。测试 67/67（+9）；I-66..I-69。

## v0.1.0 — 2026-12-14 前

- SPEC v0.1 的 M1–M8：骨架/启动/设置/语言/皮肤/自检/日志；素材导入与素材箱；多轨时间轴（框选、拖动换轨、裁剪、分割、删除、撤销重做）；预览与播放；音频波形/分离/音量/静音；导出（12 预设、filter_complex_script、进度/取消）；集成与健壮性。
- 测试 57/57；绿色包 99,121,734 B（94.5 MB）；冷启动最大 870 ms（打包脚本实测）。
