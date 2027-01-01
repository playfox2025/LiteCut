# LiteCut v0.1 验收报告（M8 发布验收）

- 日期：2026-12-12
- 代码：`src/LiteCut.Core`（纯逻辑）+ `src/LiteCut.App`（WPF）+ `tests/LiteCut.Tests`
- 规格：`docs/SPEC.md` v0.1（冻结）
- 交付物：`dist\LiteCut-v0.1.0-win-x64-green.zip`（99,376,350 B / 94.8 MB，2026-12-14 v0.4 重打）

## 一、结论

M1–M7 全部实现并通过对应验收；M8 的十条验收清单 **全部通过**（冷启动按 2026-12-12 裁决放宽到 2 s，实测 0.75–1.29 s）。
未通过项只有一条，且证据表明它不是本轮代码的效率问题，而是 WPF 框架自身的启动下限；需产品方裁决（见第五节）。issues 中除该条外，只剩“不做”项。

## 二、测试

- 全量单元/集成测试：`dotnet run --project tests\LiteCut.Tests -c Release`
- 结果：**57 通过 / 0 失败**（约 2.9 s）
  - Core：时间码、工程保存读取、重叠截断、偏好损坏隔离
  - Editing：添加/覆盖/换轨/修剪/分割/删除/撤销/音量/静音/分离/剪贴板
  - SequenceComposition：顶层视频轨、源位置、离线、混音参数
  - Media：真实 ffmpeg 探测视频/音频/图片/4K/损坏
  - Waveform：真实 mp3 波形桶与缓存命中
  - Export：12 预设真实导出、取消清理、缺 ffmpeg、静帧/GIF、入出点、无音频
  - Integration：右键命令行引号、XAML 无中文硬编码、无硬编码颜色、临时目录清理
- 构建：`dotnet build LiteCut.slnx -c Release` → 0 警告 0 错误

## 三、指标实测（基准机：Windows 11、SSD、16 GB、无重负载）

| 指标 | 要求 | 实测 | 结论 |
|---|---|---|---|
| 安装包体积 | < 300 MB（软目标 240 MB） | 99,376,350 B（94.8 MB） | 通过 |
| 空闲内存 | < 300 MB | WorkingSet 158.0 MB / Private 120.1 MB（本次）；历史峰值 195 MB；无 ffmpeg 残留 | 通过 |
| 冷启动到可交互 | < 2 s | 1,148 ms（2026-12-14 打包脚本三次 1012/1148/961 最大；历史最大 1289 ms） | 通过（I-02 已关闭） |
| 中英即时切换 | 无残留、不重启 | 主窗口/设置/时间轴/状态栏往返即刻更新 | 通过 |
| 右键菜单 | HKCU 注册/注销 | 注册表四值正确、注销后键不存在 | 通过 |
| 绿色包 | 解压即用、中文空格路径 | `.tmp\green-smoke5` 双路径启动正常 | 通过 |

## 四、十条验收清单（SPEC §9）

| # | 项 | 状态 | 证据/说明 |
|---|---|---|---|
| 1 | 冷启动 3 次 ≤ 2 s | 通过 | 各轮 754–1289 ms（最近一次 1107）；排除记录（R2R、配置、字体缓存、WinForms、空窗口 ~505 ms）保留在 I-02 |
| 2 | 空闲内存 < 300 MB | 通过 | 见上表 |
| 3 | 绿色包 < 300 MB、不需管理员 | 通过 | 94.5 MB；冒烟解压启动 |
| 4 | 中英切换与外观 | 通过（皮肤包热增为人工步骤） | `m7-ui-zh/en.png`、`m7-settings-zh/en.png`；单测覆盖皮肤覆盖与低对比度警告 |
| 5 | 导入三类素材、坏文件提示 | 通过 | 单测 + M2 证据 |
| 6 | 编辑全链路、撤销一致 | 通过 | 单测 13 条 + T4 证据；剪贴板 2 条 |
| 7 | 播放音画偏差、跳转、逐帧、空隙 | 通过（音画 ≤1 帧为人工听看项） | T5 步骤；空隙黑场已实测 |
| 8 | 分离/静音、导出后仍生效 | 通过 | JSON 与导出参数校验 |
| 9 | 12 预设 + 720p/25/自定义 CRF | 通过 | 导出单测真实 ffprobe 断言 + T6 |
| 10 | 取消/失败清理、日志完整 | 通过 | 取消后无半成品；失败日志含命令与 stderr 尾部 |

## 五、偏离与待裁决

1. **冷启动（已裁决）**：2026-12-12 用户把硬线从 0.5 s 放宽到 **2 s**；实测 0.75–1.29 s 全部达标，`issues.md` I-02 关闭。排除记录保留：空窗口也要 ~505 ms，若将来回到 0.5 s 需换更轻宿主。
2. **ffprobe 未随包**（I-07，不做）：无 ffprobe 时素材时长依赖容器头，异常文件会标离线；导出不依赖 ffprobe。

## 六、复现

```
pwsh -File scripts\make-package.ps1          # 构建绿色包并测启动/内存
dotnet run --project tests\LiteCut.Tests -c Release   # 全量测试
# 人工：docs\VERIFY.md T1–T7；证据：.out\evidence\
```
## v0.2 UI 批（2026-12-13）

- 菜单精简为 文件/剪辑/帮助；编辑类操作改为时间轴标题行图标按钮；设置入口保留在工具条。
- 预览画质四档（自动/高/中/低），自动=播放 720p、暂停 1080p；控件在预览右下角。
- 音量滑块 -24..+24 dB（刻度 6）、黑场仅黑屏、素材箱拖拽入轨、拖出空白新建轨道（≤8）、时间轴缩略图、右键菜单深色且定位光标、皮肤只留黑白并让时间轴跟随、日志默认 `<exe>\logs` 且可改（重启生效）。
- 启动卡死根因：画质下拉初始化自递归，已修。
- 全量测试 **58/58 通过**（新增 XAML 无中文字面量、无硬编码颜色、Asset.ProxyPath 往返保存；v0.4 UI/代理/图标批次后回归）。
- 交互项（拖拽、新建轨道、皮肤切换、日志目录）已列 T8 人工清单，等待真机确认。

## v0.3 UI 反馈批（2026-12-13）

用户 12 条测试反馈逐条落地：

1. 播放流畅度：新增 `PlaybackVideoPump`（单 ffmpeg `-re` 实时输出 BGRA 帧，30fps 泵；不再每个 tick 起进程）。
2. 外部拖入：时间轴接 `FileDrop`，导入后按落点插入；窗口其它位置拖入进素材箱。
3. 入点/出点：用途=导出范围；按钮 tooltip 写明，导出对话框可选“入点到出点”。
4. 右键打开进已开工程：单实例 Mutex + 命名管道转发；多文件弹询问（是=插入时间轴，否=素材箱）。
5. 分离后静音：`DetachAudio` 置 `AudioDetached=true`；预览混音与导出计划均跳过。
6. 边缘判定：`EdgeGrip` 6→10 px。
7. 吸附：容差 8→12 px，候选含 0/播放头/序列尾/所有剪辑起止，Alt 临时关闭。
8. 图层越界：每个剪辑按轨道行 `PushClip`。
9. 设置入口：并入文件菜单，移除工具条设置按钮。
10. 导航：时间轴下方水平滚动条 + 标题行缩放按钮。
11. 加轨：标题行 `V+`/`A+`，上限 8；拖到轨道下方空白也可新建。
12. “四分音符”按钮实为分离音频：图标改为文字“分离”。

验证：构建 0 警告 0 错误；全量测试 58/58 通过（3.0s）。涉及鼠标的条目按规矩标“待验”，见 VERIFY T9。\n\n### v0.4 界面/代理/图标批次（2026-12-14，用户 10 条）\n\n- 时间轴滑块改为深色细滚动条并独占底部一行；标题行新增 V+/A+/－/＋ 按钮；视频轨 V 按钮可切换静音；\n- 导入期代理转码：`测试\C0135.MP4`（411 MB 4K）11.4 s 生成 960×540 代理（877,590 B），播放 1.96 s 实时推进（peak 0.1751），`Asset.ProxyPath` 写入工程 JSON；\n- 分离音频后原视频属性栏自动勾选“静音”；剪刀等按钮恢复深色 ToolTip；删除按钮改垃圾桶；`图标\` 新图标接入；窗口改深色自绘标题栏（WindowChrome）；\n- 全量测试 58/58；绿色包 99,376,350 B；打包脚本冷启动最大 1148 ms、空闲 WorkingSet 168.2 MB / Private 123.6 MB；详见 issues I-56..I-65 与 VERIFY T10。

## v0.2 编辑内核批（2026-12-14，PR-MODEL A8→A1→A2）

- 需求来源：`docs\PR-MODEL.md` §7（撤销粒度）与 §9 的 A 级清单；本批只做 A8→A1→A2，不新增工程字段、不升 schema，新增 `docs\VERIFY.md` T11 人工步骤。
- A8 事务化撤销：`EditSession.BeginEdit(label, coalesceWithPrevious)` 可嵌套（只有最外层写撤销栈并触发 Changed/UndoState）；同标签连续提交只保留第一个快照并清空重做栈；未 Commit 的异常退出回滚到事务前。`EditScope` 为公开类（实现 `IDisposable`，保留 `Commit()`）。
- A1 插入放置：`EditSession.InsertAt(trackId, incoming, atUs)`：插入点跨越的剪辑切成左右两段（右段新 id、`SourceInUs += atUs - clip.StartUs`，图片不偏移），下游（`Start >= atUs`）整体后移插入时长；按轨道类型校验（视频/图片只能进视频轨，音频只能进音频轨）。`PasteAt(playheadUs, insert:true)` 按起止相对顺序逐条插入；界面 Ctrl+Shift+V 插入粘贴，状态栏“已插入粘贴 N 条剪辑”。
- A2 波纹删除：`EditSession.RippleDeleteSelection()` 单次事务；同轨下游 `Start >= 删除剪辑 End` 的剪辑左移被删剪辑时长；多选按起点从右往左处理；不动其他轨与素材入点；界面 Shift+Delete 与右键菜单“波纹删除”，状态栏“已波纹删除 N 条剪辑”。
- 回归：构建 0 警告 0 错误（顺手修复 `ProxyService` CA2024 异步 EndOfStream 告警）；全量测试 **67/67 通过**（原 58 + 新增 9 条，约 3.1 s）。
- I-58 真机复验（T10-③）：根因是 `TimelineControl.FilesDropped` 事件未订阅；在 MainWindow 构造函数补 `Timeline.FilesDropped += OnTimelineFilesDropped`。2026-12-14 真机从资源管理器拖 `测试\C0128.MP4` 到 V1 约 14 s 处：素材进素材箱、V1 生成 10 s 剪辑（总长 00:24）、状态栏“已插入 1 段剪辑”、代理生成完成；证据 `.out\evidence\i58-explorer-drop-timeline.png`。
- 交付物：`dist\LiteCut-v0.2.0-win-x64-green.zip`（99,377,871 B / 94.8 MB）；版本号 0.2.0（`AppInfo.Version`、csproj）。打包脚本 3 次冷启动 934/903/805 ms（最大 934 ms），空闲 WorkingSet 162.0 MB / Private 124.2 MB；解压到 `.tmp\green-smoke-v020\LiteCut v0.2 测试` 后启动正常（标题 `LiteCut — 未命名`，1046 ms，260 个文件）。
- 未做/后续：A7 轨道目标轨、A3 Roll、A4 Slip/Slide、A5 Q/W/E、A6 逐帧修剪、A9 空隙导航、A10 Speed 字段仍待 v0.2 后续批次；T11 为人工验收项。

## v0.2.1 播放预览修复（2026-12-14）

- 用户反馈「按播放键只有声音，预览卡住」（issues.md I-70）。根因两处叠加：
  1. `PlaybackVideoPump` 调用 `ffmpeg -ss X -re -i`。`-re` 与 `-ss` 同用时 ffmpeg 会把偏移按真实时间等待：探针实测 `-ss 0` 首帧 656 ms、`-ss 1.084s` 首帧 1719 ms。
  2. `MainWindow.EnsurePlaybackVideo` 以 `|position - anchor| < 500ms` 判定复用，等于每 500 ms 杀掉并重起帧泵；泵起播 0.7 s+，第一帧还没到就被杀，UI 一帧都收不到（复现探针：3 s 内 6 次重起、FrameReady 0、Dispatcher 更新 0）。
- 修复：移除 `-re`（全速解码，实测首帧 94–172 ms），由 `PlaybackVideoPump` 读线程按帧号节拍推帧（新增 `LiteCut.Core.Media.VideoPumpPolicy`），落后超过 1.5 帧丢弃追实时；`EnsurePlaybackVideo` 改为同剪辑同尺寸复用运行中的泵，不再按时间重起，泵退出后也不逐 tick 重试；补 `video-pump-start/failed` 日志。
- 图片预览（I-71，本轮真机复验 T12⑥ 时发现并一并修复）：`SequenceComposition.VideoAt` 原来过滤 `clip.Kind != ClipKind.Video`，界面把图片剪辑建成 `ClipKind.Image`，导致图片剪辑在预览/播放里始终黑场；改为只跳过 `ClipKind.Audio`，并让播放期同一条图片路径已显示时不再每 33 ms 重读文件（`MainWindow._videoImageShown`，黑场/视频帧/起泵时清空）。
- 回归：构建 0 警告 0 错误；全量测试 **70/70 通过**（原 67 + 播放策略 2 + 图片合成 1 条）；探针（`.tmp\pumpprobe`）修复后首帧 94–172 ms、约 30 fps（59 帧/2 s）。
- 真机验证（T12，2026-12-14，最终构建）：播放预览随播放推进（0.4 s 与 1.4 s 为不同帧）；暂停停在 0:00:01:21、继续从 3.12 s 起播；中段 6.3 s 起播 0.35 s 已有画面；跨 10.56 s 剪辑边界切到第二段；播放中切 中/高 画质重起帧泵（854×480、1280×720）后继续播放；图片剪辑暂停与播放均显示图片，纯音频正常。证据 `.out\evidence\i70-play-video.png`、`i70-pause-resume.png`、`i70-mid-start.png`、`i70-clip-boundary.png`、`i70-quality-switch.png`、`i71-image-preview.png`。
- 交付物：`dist\LiteCut-v0.2.1-win-x64-green.zip`（99,378,939 B / 94.8 MB）；版本号 0.2.1（AppInfo + csproj）；打包脚本 3 次冷启动 913/885/823 ms（最大 913 ms），空闲 WorkingSet 164.3 MB / Private 124.2 MB。

## Alpha_v0.1.0 音量与安装程序（2026-12-15）

- 需求：音量范围 ±100 dB、0.5 dB 一档、保留滑条上方参考线并在两端标 ±100、支持全程拖动；打包时同时输出 exe 安装程序；版本号改 `Alpha_v0.1.0`（正式版目标 v1.0.0）。
- 音量：Core 新增 `src\LiteCut.Core\Model\ClipVolume.cs`（`Clamp` = 夹 -100..100 并按 0.5 dB 取整）；`EditSession.SetVolume/SetVolumeLive`、`ProjectDocument.Normalize`、`SequenceComposition` 混音增益、`ExportPlanner` 导出音量统一走 `ClipVolume.Clamp`。`MainWindow.xaml` 音量滑条 `Minimum=-100 Maximum=100 SmallChange=0.5 LargeChange=5 TickFrequency=10 TickPlacement=TopLeft IsSnapToTickEnabled=False`，上方保留参考线并在两端加 `-100`/`+100` 标签；拖动中 `UpdateProperties` 跳过回写 `VolumeSlider.Value`（根因：刷新把滑块拉回 + 旧吸附），`FormatVolume` 输出带符号一位小数；拖动结束仍只记一次撤销。
- 测试：`EditingTests` 音量用例改为 ±100/0.5 并新增 `model: 归一化音量保留 ±100 与 0.5 dB 步进`；构建 0 警告 0 错误；全量 **71/71 通过**（3.2 s）。
- 真机（2026-12-15，用户授权只验证音量滑条）：UIA 滑条 min=-100/max=100/small=0.5；拖动 Thumb 右端 100（+100 dB）/左端 -100（-100 dB）/中间 -0.5/微移 2 px 到 1.5；参考线和两端标识可见；证据 `.out\evidence\alpha-volume-100.png`、`alpha-volume-minus100.png`、`alpha-volume-0.5step.png`。
- 安装程序：采用 NSIS 3.05（`.tmp\tools\nsis`，从 electron-builder-binaries 的 `nsis-3.0.5.0.7z` 解压），新增 `scripts\installer.nsi`（Unicode，MUI2，中文界面，用户级安装到 `%LOCALAPPDATA%\Programs\LiteCut`，桌面/开始菜单快捷方式，HKCU 卸载项 + App Paths，卸载先 taskkill LiteCut.exe）与 `scripts\make-installer.ps1`（自动给 `SimpChinese.nlf/.nsh` 补 UTF-8 BOM，否则 NSIS 报 `Bad text encoding`）；`make-package.ps1` 在绿色包后用同版本号调用安装程序脚本。产物 `dist\LiteCut-Alpha_v0.1.0-win-x64-setup.exe`（69,620,870 B / 66.4 MB）。用户选择不运行安装程序，故安装/卸载流程未在本机验证（见 VERIFY T13b）。
- 交付物：`dist\LiteCut-Alpha_v0.1.0-win-x64-green.zip`（99,379,305 B / 94.8 MB）与 `dist\LiteCut-Alpha_v0.1.0-win-x64-setup.exe`（66.4 MB）；版本号 `Alpha_v0.1.0`（AppInfo）/ `0.1.0`（csproj Version、AssemblyVersion/FileVersion 0.1.0.0、InformationalVersion Alpha_v0.1.0）。未重跑冷启动/内存测量；上一版 v0.2.1 为 913/885/823 ms、WorkingSet 164.3 MB / Private 124.2 MB。

## Alpha_v0.1.1 交互与预览代理批（2026-12-15）

- 需求（用户 2026-12-15）：音量键盘用左右而不是上下，并加鼠标滚轮；预览代理默认 1080p30 且可在设置中修改；预览框下的画质下拉整个框都能点到；设置、导出页面顶部统一成与其他组件相同的标题栏；深色皮肤名去掉“·PR”。
- 音量键/滚轮：`MainWindow.Window_PreviewKeyDown` 在 `VolumeSlider.IsKeyboardFocusWithin` 时把 ←/→ 映射到 `StepVolume(∓1)`，↑/↓ 仅设 `e.Handled=true` 不调音量也不逐帧；构造函数订阅 `VolumeSlider.PreviewMouseWheel`，滚一格 `StepVolume(±1)`；`StepVolume` 用 `ClipVolume.Step(VolumeSlider.Value, steps)`（±100、0.5 dB，`_session.SetVolume`，`_syncingProps` 包住回写，同时刷新 `PropVolumeText` 与状态栏）。
- 预览代理：`LiteCut.Core.Media.ProxyService` 常量改为 `DefaultWidth=1920 DefaultHeight=1080 DefaultFps=30`（宽 160–7680、高 160–4320、帧率 1–120，越界回默认、奇数取偶），新增 `NormalizeDimension/NormalizeFps`，`BuildArgs` 改用 `scale=w={w}:h={h}:force_original_aspect_ratio=decrease:force_divisible_by=2,fps={f}`，`TranscodeAsync` 传入宽高帧率；`Preferences` 新增 `ProxyWidth/ProxyHeight/ProxyFps` 并复用 ProxyService 归一化；`MainWindow.GenerateProxiesAsync` 用 `App.Prefs` 值并日志 `proxy-start`（含 width/height/fps）；`PumpSize()` 改为 高 1920×1080 / 中 1280×720 / 低 854×480（对齐预览画质标签，M8 时暂停态取帧上限已与标签对应，本次统一）。设置→通用新增“预览代理”区（宽 × 高 + fps + 应用），i18n 新增 `settings.proxy*` 键并把 `proxy.title` 改为带 `{0}×{1} @ {2} fps` 占位符；校验失败提示、成功写偏好并记 `proxy-prefs-set` 日志。
- 画质下拉整框可点：`Themes\BaseStyles.xaml` 的 ComboBox/ComboBoxItem 加 `HorizontalContentAlignment=Stretch`、模板根 Grid 透明背景、ToggleButton 双向 Stretch；`MainWindow` 订阅 `QualityCombo.PreviewMouseLeftButtonDown`，未展开时直接 `IsDropDownOpen=true; Focus(); e.Handled=true`。
- 标题栏统一：`SettingsWindow.xaml` 与 `ExportWindow.xaml` 改为 `WindowStyle=None ResizeMode=CanResize` + `WindowChrome`（CaptionHeight 32、ResizeBorderThickness 5、GlassFrameThickness 0、CornerRadius 0、UseAeroCaptionButtons False），根容器 DockPanel，顶部与 `MainWindow` 同款 32px 标题栏 Border（icon-32.png、Title 绑定、TitleButton 最小化/最大化/关闭，新增 `TitleMin_Click/TitleMax_Click/TitleClose_Click`）；删掉设置左栏“设置”大字与导出原 row0 标题行。
- 皮肤：`SkinService.cs:121` dark-pro `NativeName` 由“深色 · PR”改为“深色”。
- 测试：新增 `prefs: 预览代理默认 1920×1080@30，越界回默认、奇数取偶`（含保存/读回）、`playback: 代理默认 1080p30，支持自定义尺寸/帧率`、皮肤断言与 `ClipVolume.Step` 断言；构建 0 警告 0 错误；全量 **73/73 通过**（3.4 s）。
- 真机复验（2026-12-15，用户授权复验 + 打包）：音量滑条聚焦后 →→← 0→0.5→1→0.5、↑↓ 不变（时间码不动）、滚轮 +2/-1 → 1→1.5→1；画质下拉 92×24 在宽 10%/50%/95% 均展开；设置默认 1920/1080/30，改 1280/720/25 保存后再改回；导入 3840×2160 `4k 测试.mp4` 生成 `proxy-start width=1920 height=1080 fps=30`、`proxy-done ast_719177b8 bytes=123100`，`ffmpeg -i` 为 1920×1080 30 fps；设置/导出窗口标题栏与主窗口一致；外观页显示“深色”“浅色”。证据 `.out\evidence\alpha11-*.png`。
- 交付物：`dist\LiteCut-Alpha_v0.1.1-win-x64-green.zip`（99,381,446 B / 94.8 MB）与 `dist\LiteCut-Alpha_v0.1.1-win-x64-setup.exe`（69,640,203 B / 66.4 MB，未在本机安装/卸载）；版本号 `Alpha_v0.1.1`（AppInfo）/ `0.1.1`（csproj Version、AssemblyVersion/FileVersion 0.1.1.0、InformationalVersion Alpha_v0.1.1）；打包脚本冷启动 1010 / 892 / 893 ms（最大 1010 ms），空闲 WorkingSet 162.6 MB / Private 123.6 MB。

## Alpha_v0.2.0（2026-12-16）PR 风格 UI：纵向滚动、画面变换与文字

- 参考与目录：用户授权打开 Premiere Pro 2025 约 10 分钟，记录 `docs\PR-REFERENCE-Alpha_v0.2.0.md`（截图 `.tmp\pr-ref\`：`home.png`、`seq.png`、`text1.png`/`text2.png`、`effectcontrols.png`、`text-selected.png`）。全部 LiteCut 开发文件迁到 `I:\software\LiteCut\`（src/tests/docs/scripts/dist/tools/.tmp/.out/README/issues）；Android 适配计划单独在 `I:\software\LiteCut-Android\`（`README.md`、`docs\ANDROID-PLAN.md`，只有计划文档，未写业务代码）。
- 时间轴纵向滚动（I-79）：`TimelineControl` 增纵向偏移 `_vOffset/VerticalOffset/VerticalViewport/VerticalContentHeight/VerticalMaximum/VerticalMetricsChanged`，轨道头/剪辑按 `TrackTop` 减偏移绘制并裁剪在标尺下方，标尺、入出点标签、播放头三角固定在顶部；滚轮规则：Ctrl 缩放、Shift 横向、无修饰且轨道溢出时上下滚轨（每格 58 px）、不溢出则横向。`MainWindow.xaml` 的时间轴内层 Grid 加第 1 列 `TimelineVScroll`（宽 12，紧贴最右），`UpdateVerticalScrollBar`/`TimelineVScroll_ValueChanged` 用像素同步。两个根因：① `MeasureOverride` 在有限高度时把内容高度当 DesiredSize 上报，滚动条出现后行被顶高 → 视口变大 → `VerticalMaximum` 归零 → 滚动条消失（死循环）；② `BaseStyles.xaml` 的隐式 `ScrollBar` 样式写死 `Height=8` 且为横向模板，新增 `VerticalScrollBar` 样式（宽 12，右对齐 8 px 轨道/Thumb，最小高 40）。真机验证：8 轨时 `TimelineVScroll` 17×247、max 243、large 200.7；SetValue(243) 滚到底；滚轮 2 格 0→116。
- 水平滚动条（I-80）：改为像素口径：`VisibleWidthPx/TotalScrollWidthPx/ScrollOffsetPx/ScrollMaximumPx/ScrollByPixels/ScrollToPixels`，`TotalScrollWidthPx=(SequenceEndUs+60_000_000)/1e6×pxPerSec`；`ScrollMetricsChanged` 在滚动/缩放/尺寸变化时触发，`UpdateScrollBar` 设 `Maximum/ViewportSize/LargeChange/SmallChange/Value`。真机：默认 max=6453；缩放 ×1.2³ 后 max=12603.5；Value=Maximum/3=4201 显示 0:25..0:30，滑块随缩放缩短。
- 画面变换（I-81）：`Preview\LayerGeometry.cs`（Fit/LayerMatrix/Corners/ParseColor/BrushOf），`Preview\PreviewSurface.cs`（FrameworkElement，`Session`、`TimeUs`、`SetMedia/Refresh`、`TransformCommitted`；按 `SequenceComposition.VisualLayersAt` 反序绘制；选中层 8 手柄 + 旋转手柄；移动/角缩放（`PropUniform` 等比）/边单轴缩放/旋转；`EditSession.SetTransformLive` 实时、松手 `RecordUndoSnapshot` 一次撤销）。`ClipEffects.TransformState`（X/Y、ScaleX/Y、Rotation、AnchorX/Y、Opacity、`Center`、`Clamp`）；`EditSession.SetTransformLive/SetTransform`（undo “调整变换”）；`MainWindow` 属性面板“变换”区及 `TransformBox_*`/`ResetTransform_Click` 处理器。真机：拖文字 X 960→1221.82、Y 540→386.18。
- 文字（I-82）：`ClipKind.Text`、`ClipEffects.TextState`（内容/字体/字号 72/粗斜体/对齐/字距/行距 1.25/描边/背景/阴影）；`EditSession.AddText(start, content)`（最上层视频轨、5 s、名称取首行）、`SetTextLive/SetText`、`DuplicateSelection`、`DeleteSelection` 等沿用；`SequenceComposition.VisualLayersAt(document, us)`（所有视频轨上的视频/图片/文字，跳过静音轨与音频剪辑，顶轨在前）、`MediaAt`、`HasOfflineMediaAt`；`ProjectStore`/`NormalizeOverlaps` 支持文字。`Preview\TextLayerRenderer.cs`：`Measure/Draw/RenderPng(clip, seq, outW, outH)`（FormattedText → Geometry，背景+阴影+描边（StrokeWidth×2）+填充）。`MainWindow`：`T` 按钮（`AddText_Click`，快捷键 T）在播放头处新建并把选中移到它；属性面板“文字”区（内容、字体下拉 `IsEditable=False` 列表、字号、B/I、行距、对齐、填充色、描边开关/色/宽、背景开关/色、阴影开关/色/DX/DY）；`PreviewSurface` 的选中层同样用 `TextLayerRenderer.Draw` 画文字。真机：`LiteCut 字幕`、Microsoft YaHei UI、96 px、#FF00E5FF、描边 4、背景 #AA000000、阴影、加粗生效。
- 导出（I-82 续）：`ExportWindow` 在 UI 线程用 `TextLayerRenderer.RenderPng` 以导出分辨率离屏生成 `%LOCALAPPDATA%\LiteCut\temp\text-layers\<clipId>.png`，把 `Dictionary<string,string> textImages` 传给 `ExportService.RunAsync(..., textImages)` → `ExportPlanner.Build(doc, settings, textImages)`；文字层为 `-loop 1 -framerate fps -t dur -i png`，以 `overlay=...:eof_action=pass` 叠放；图片/视频层按 Transform 加 `scale`/`colorchannelmixer(aa=opacity)`/`rotate` 后 overlay；缺失文字 PNG 给 `text-not-rendered:<id>` 警告，离线素材 `offline:<name>`。真机：640×360 导出 12.57 s MP4（1.2 MB），抽帧 1.0 s 见青色带描边/背景/阴影的“LiteCut 字幕”叠在视频上（`.tmp\alpha20-verify\text-export-frame.png`）。
- 测试：新增 `edit: 新增文字剪辑放到最上层视频轨`、`edit: 文字/变换修改可撤销并受范围约束`、`edit: 复制选中剪辑落在原剪辑之后`、`export: 文字层用 PNG 循环输入并给出缺失警告`、`export: 图片/视频 Transform 生成缩放/透明度/旋转滤镜`、`compose: 文字层在最上、可见层按轨倒序返回`；全量 **79/79 通过**（3.9 s），构建 0 警告 0 错误。
- 版本与产物：`AppInfo.Version = Alpha_v0.2.0`；App csproj `Version=0.2.0`、`AssemblyVersion/FileVersion=0.2.0.0`、`InformationalVersion=Alpha_v0.2.0`；`make-package.ps1`/`make-installer.ps1` 默认 `Alpha_v0.2.0`。`dist\LiteCut-Alpha_v0.2.0-win-x64-green.zip`（99,402,549 B / 94.8 MB）、`dist\LiteCut-Alpha_v0.2.0-win-x64-setup.exe`（69,637,099 B / 66.4 MB，未在本机运行安装/卸载）。打包脚本冷启动 1518 / 1208 / 1177 ms（最大 1518 ms），空闲 WorkingSet 164.3 MB / Private 127.6 MB。
- 限制/未做：文字渲染走“离屏 PNG 层 + overlay”，文字整体可做变换/不透明度，但不支持逐字动画、关键帧、文本模板/字幕轨、字体族任意安装外的字体；变换目前无关键帧（静态参数）；`PR-MODEL.md` 的 A7/A3/A4/A5/A6/A9/A10 仍未做。真机逐项待复核項见 `docs\VERIFY.md` T15 末尾（手柄缩放/旋转、播放中文字预览、多层 z 序、文字临时 PNG 清理等）。
- 证据：`I:\software\LiteCut\.tmp\alpha20-verify\`（`start.png`、`text-dragged.png`、`text-props-applied.png`、`fs120.png`、`text-export.mp4`、`text-export-frame.png`、`vscroll-end.png`、`scroll-final.png`、`tl-right-crop.png` 等）；`I:\software\LiteCut\.out\evidence\`（沿用 `alpha11-*`、`i70-*`、`i71-*`）。

---

## Alpha_v0.2.1（2026-12-19）— 用户 14 条体验反馈

用户当日 14 条反馈逐条落地（issues.md I-84..I-96）：① 视频/音频轨分别计数（各上限 8）；② 轨道头新增 PR 式垃圾桶删除按钮（`DrawTrashIcon` 手绘提手+盖+梯形桶身+3 竖槽）、`EditSession.DeleteTrack` + `RenumberTracks(kind)` 同类型编号连续并同步 Id/Name/选中引用、可撤销、至少保留 1 条同类轨；③ 悬停：V/M 及删除按钮淡绿/淡红反馈 + ToolTip（`track.muteTip`/`track.deleteTip`），`_hoverHeaderButton`/`_hoverTrackId`；④ 预览代理预设：`Preferences.ProxyPreset`/`ProxyPresets`/`SelectedProxyPreset`，设置通用页预设下拉 + 名称/尺寸/帧率 + 保存修改/添加为新预设/删除预设，默认 `1080p · 1920×1080 @ 30 fps`，仍只影响之后新导入视频；⑤ `SkinService` 新增 6 套双色内置皮肤（steel-shadow/lime-flash/lava-orange/sky-breeze/lilac-dream/obsidian-gold，按用户配色参考的 HEX），全部动态资源派生；⑥ light 主题改柔和灰白并调和 Field/边框/文字层；⑦ 新增 `Strings.zh-TC.json`（zhconv 转换 + 键完整校验；`LanguageService` 内置 3 个 Pack；`Preferences.DefaultLanguage` 支持 zh-TC；NativeName 繁體中文）；⑧ 导出预设新增“默认/素材规格”档（`ExportPresets` + `ExportPlanner` 取首个/选中画面素材规格，空序列退回序列规格；13 预设）；⑨ `PreviewSurface` 外层底色改 `Skin.PanelBg`，移动变换时 `ApplyMoveSnap`（阈值 8 设备像素换算序列像素）吸附素材/文字包围盒边与中线到有效区边界/中线并画 Accent 虚线；⑩ 预览舞台按 Sequence.Width/Height 适配（不再写死 16:9）；`EditSession.AdaptSequenceToAsset`：空序列首个画面素材决定序列宽高与帧率（约分、1..240），音频不改、有其它画面素材或已有剪辑后锁定，`MainWindow.ImportFiles` 调用并写 `sequence-adapted` 日志 + `status.sequenceAdapted` 状态栏；⑪ 按 PR-功能全解 §14 增 `,`/`.` 跳上/下一个编辑点（`EditPoints.All/Previous/Next`，`MainWindow.JumpEditPoint`）；⑫ 图标核对为最新（哈希一致，未改）；⑬ 语言/皮肤列表加“打开语言/皮肤文件夹”按钮；⑭ 同② 的垃圾桶重画。

测试 +8（79→87）：轨道按类型分别计数与上限、删除轨道后同类型重编号且可撤销、至少保留一条同类轨/删音频轨重编号、代理预设切换/修改/新增、zh-TC 内置包键完整、导出 13 预设、默认档用素材规格（21:9 原样）、首个画面素材决定序列规格（2520×1080@25）、音频不改序列+有剪辑锁定、编辑点导航。真机复验见 docs\VERIFY.md T16（皮肤 8 项与即时切换、浅色、繁体中文、代理预设增改删、轨道删除与悬停、21:9 导入自动适配+预览上下留白为面板底色、文字拖到左缘 X=240 吸附、`,/`算法）；证据 `.tmp\alpha21-verify\` 与 `.out\evidence\alpha21-*.png`。

版本与产物：`AppInfo.Version = "Alpha_v0.2.1"`；csproj `Version=0.2.1`、`AssemblyVersion/FileVersion=0.2.1.0`、`InformationalVersion=Alpha_v0.2.1`；`make-package.ps1`/`make-installer.ps1` 默认 `Alpha_v0.2.1`。`dist\LiteCut-Alpha_v0.2.1-win-x64-green.zip`（99,391,960 B / 94.8 MB）、`dist\LiteCut-Alpha_v0.2.1-win-x64-setup.exe`（69,693,479 B / 66.5 MB，未在本机运行安装/卸载）。冷启动 1026 / 910 / 891 ms（最大 1026 ms）；空闲 WorkingSet 168.6 MB / Private 128.0 MB。

限制/未做：仍未做正式版（用户明确“先不急着出正式版”）；Android 端仍未写业务代码（计划 `I:\software\LiteCut-Android\docs\ANDROID-PLAN.md`，版本号与桌面端同步，当前 Alpha_v0.2.1）；PR-功能全解 §14 其余 P0/P1（链接组、转场、速度/时长、效果栈关键帧、快捷键配置界面、导出页估计大小等）未做，列为后续候选；图像/文字缩放/旋转的连续拖动手感、编辑点快捷键真机按键、默认档下拉 UI 待人工复核。
---

## Alpha_v0.2.1a（2026-12-19）小版本：内置包单文件化、数据进安装目录 Config、图标对齐

- 需求（用户 m03866 + m03895）：语言/外观自带文件各放一个到安装目录的 lang\ / skins\（类似 mod 的单个文件），简繁列出时相邻；工具栏垃圾桶换最新版；尽量不把文件放 C 盘、放软件安装位置；散落在软件根目录的文件收进 Config；启动 exe 的图标一起换。版本号 `Alpha_v0.2.1a`（用户说明“不用全量测试”）。
- 内置包文件化（I-97）：`LiteCut.App.csproj` Content 把 Core 的 `Strings.zh-CN/zh-TC/en-US.json` 输出为 `lang\zh-CN.json / zh-TC.json / en-US.json`；新增 `src\LiteCut.App\skins\*.json` 8 个（`.tmp\gen-skins` 从 SkinService 内置 tokens 反射生成）；`LanguageService` 内置顺序 zh-CN→zh-TC→en-US，`lang\` 同 locale 文件覆盖内容但仍 `BuiltIn=true`（不加 *、保序）；`SkinService.Refresh` 同 id 文件覆盖内置（BuiltIn/保序/不加 *），其它外部包照旧追加；嵌入资源与代码内置保留为兜底。
- 数据目录（I-98）：`AppPaths` 默认 `UserDir=<BaseDir>\Config`（写不了才回退 `%LOCALAPPDATA%\LiteCut` → `<BaseDir>\userdata`）；logs/temp/cache/preferences 全在 Config；`LanguageDir=<BaseDir>\lang`、`SkinDir=<BaseDir>\skins`（启动自动创建）；`MigrateLegacy` 仅在默认 userDir 时把旧 `%LOCALAPPDATA%\LiteCut`（prefs/logs/cache/proxies）与旧根目录 logs/userdata/cache/proxies/lang/skins 缺失文件复制到新位置，不删不覆盖旧目录；`App.OnStartup` 记 `app-paths` 日志。发布版实测新日志/偏好/缓存/代理都在 `.tmp\publish\Config`，旧 LocalAppData 文件仍在。
- 工具栏垃圾桶（I-99）：`MainWindow.xaml` DeleteButton 去掉 emoji，改 `Viewbox 18×16` 内 Path（提手+盖+梯形桶身+三竖槽，与 TimelineControl.DrawTrashIcon 同坐标），描边绑定 Button.Foreground 随皮肤。
- exe 图标（I-100）：核对 publish/桌面副本 exe 均已是最新设计（`图标\LiteCut.ico` 7 帧与 `Assets\litecut.ico` 哈希一致，`ApplicationIcon` 指向它）；本次重建 exe 219,136 B / FileVersion 0.2.1.1 / ProductVersion Alpha_v0.2.1a；另把 Assets\icon-16.png 加入 Resource。若 Explorer 仍显示旧图，属图标缓存或旧解压副本。
- 版本与产物（I-101）：构建 0 警告 0 错误；测试 90/90 通过（3.3 s，+3：i18n 文件覆盖内置/简繁相邻、skin 文件覆盖内置、AppPaths 目录布局）。`dist\LiteCut-Alpha_v0.2.1a-win-x64-green.zip`（99,415,942 B / 94.8 MB）、`dist\LiteCut-Alpha_v0.2.1a-win-x64-setup.exe`（69,681,048 B / 66.5 MB，未在本机运行安装/卸载）。冷启动 1105 / 918 / 896 ms（最大 1105 ms）；空闲 WorkingSet 166.0 MB / Private 127.8 MB。
- 证据：`.out\evidence\alpha21a-main-toolbar-trash.png`、`alpha21a-settings-lang-order.png`、`alpha21a-settings-skin-files.png`；`docs\VERIFY.md` T17。

### Alpha_v0.2.1a 补丁（2026-12-19 晚）：繁体语言代码 `zh-TW` → `zh-TC` + 下一版待办记录

- 用户要求：繁体中文的语言包文件名改成 `zh-TC`（措辞同步）；英文模式下皮肤名字没变英文的问题留到下一版一起改。
- 改名（I-102）：`Strings.zh-TC.json`（`locale=zh-TC`）、Core/App csproj 引用、`LanguageService` 内置顺序 `zh-CN, zh-TC, en-US`、`Preferences.DefaultLanguage`、`CoreTests` 全部同步；`Preferences.Normalize` 将旧偏好 `zh-TW` 自动迁移为 `zh-TC`。
- 验证：构建 0 警告 0 错误；测试 **91/91 通过**（+1，3.7 s）。重新打包 `dist\LiteCut-Alpha_v0.2.1a-win-x64-green.zip`（99,415,954 B / 94.8 MB，zip 内 `lang/zh-TC.json`）、`dist\LiteCut-Alpha_v0.2.1a-win-x64-setup.exe`（69,697,326 B / 66.5 MB）。**冷启动/内存本轮未重测**（用户桌面的 LiteCut 实例正在运行，单实例互斥挡住测量启动；未关闭用户实例），沿用 1105/918/896 ms、166.0/127.8 MB。
- 待办（I-103，留到下一版）：英文界面模式下皮肤名称未本地化成英文（`SkinService` 的 `NativeName` 只有中文，`SettingsWindow` 列表直接显示 `DisplayName`）。已记入 issues.md、HANDOFF.md、V1.0-PLAN.md。

---

## v0.9.0（2026-12-19 晚）— 按 V1.0-PLAN 交付：阶段 A/B/C

**用户要求（m04182）**：“好，现在按你之前的计划正式版吧，不过版本号是 v0.9.0，等手机版出来再发 v1.0.0”。本轮把版本从 `Alpha_v0.2.1a` 升为 `v0.9.0`（`AppInfo.Version="v0.9.0"`，App csproj `Version=0.9.0`、`AssemblyVersion/FileVersion=0.9.0.0`、`InformationalVersion=v0.9.0`，`make-package.ps1`/`make-installer.ps1` 默认 `v0.9.0`）。v1.0.0 留待 Android/手机版之后。

### 阶段 B：PR-MODEL A 级剩余 7 项（全部落地，`PrModelTests.cs` 新增 19 条测试）
- **A7 轨道目标（I-105）**：`TimelineState.TargetVideo/TargetAudio`（int，默认 1），`EditSession.SetTarget/TargetTrack`（可撤销；目标轨缺失时回退到最小 Index 同类型轨；`DeleteTrack/RenumberTracks` 后修正）；`PasteAt(insert:true)` 按剪辑 Kind 落目标轨；`TimelineControl` 轨道头左侧 Accent 竖条标出目标轨、点轨道头空白处设目标、悬浮提示；`MainWindow` `Ctrl+9`/`Ctrl+0` 循环目标视频/音频轨。
- **A9 空隙导航（I-106）**：`EditSession.FindNextGap/FindPrevGap`（占用区间并集的空隙）；`Shift+;` / `Ctrl+Shift+;` 与剪辑菜单“上一个空隙/下一个空隙”（i18n 三语键 `menu.clip.gapPrev/gapNext`）。
- **A6 逐帧波纹修剪（I-107）**：`RippleTrimEnd(clipId, deltaUs)` / `RippleTrimStart(clipId, deltaUs)`（带波纹、素材上限/头/≥1 帧夹取）；`Ctrl+←/→` 出点 ∓1 帧（Shift ±5 帧）、`Ctrl+Alt+Shift+←/→` 入点 ∓1 帧。
- **A5 Q/W/E（I-108）**：`RippleTrimPrevEditToPlayhead()`（播放头在剪辑内裁头 / 空隙时延长左侧出点）、`RippleTrimNextEditToPlayhead()`（剪辑内裁尾 / 空隙时把下一剪辑起点移来）、`ExtendSelectedToPlayhead()`（选中向播放头延长/缩短，覆盖不波纹）；各带自动化测试。
- **A3 Roll（I-109）**：`RollAt(trackId, editPointUs, deltaUs)`（相邻交界两侧联动总时长不变、夹取）；时间轴 `Alt`+拖交界进入 Roll（ghost 预览、一次撤销、Esc 取消）；状态栏 `status.roll*`。
- **A10 Speed 预留（I-111）**：`Clip.Speed` 默认 1、Normalize 夹 0.1..20、`Clip.SourceSpanUs = round(dur×speed)`、Clone 复制；`EditModel.NormalizeClip`/`ExportPlanner` 用通用素材跨度；`Speed≠1` 导出 warning `speed-not-rendered:<id>` + 属性面板/状态栏提示；**不做变速渲染**（按 1× 导出并明示）。
- **A4 Slip/Slide（I-110）**：`Slip(clipId, deltaUs)`（只改源入点），`Slide(clipId, deltaUs)`（需左右紧邻，移动中间带动两侧）；`Ctrl+Alt+←/→` Slip、`Alt+←/→` Slide、`Alt+Shift+←/→` Slide ±5 帧。

### 阶段 A/C：发布工程化与遗留项
- **I-103 英文皮肤名已修**：`SkinDefinition.NativeNameEn` + `DisplayName`，外部 `skins\*.json` 支持 `nameEn`，设置/状态栏按语言取名；CoreTests 覆盖。
- **I-104 图标缓存取证**：exe 内 7 帧（含 128/256 PNG）均为新设计（`RT_GROUP_ICON` + `PrivateExtractIcons` 验证），判定为 Explorer 图标缓存；清缓存/重启 Explorer 需用户授权，未执行。
- **NuGet.config**：去掉 `.tmp\local-feed`（项目无 `PackageReference`）；**fixtures**：`tests\fixtures\`（`fixture-lcproj.lcproj` + 素材）成为测试唯一夹具来源，`TestPaths.FixturesRoot`；`.tmp\fixtures` 移走状态下测试 110/110 通过后恢复。**新增**：`LICENSE`（MIT）、`THIRD-PARTY-NOTICES.md`（ffmpeg GPLv3 说明）、`BUILD.md`、`.gitignore`、`.gitattributes`。**已做**：本地 `git init -b main`、首次提交、annotated tag `v0.9.0`；干净克隆预演通过（克隆 → 按 BUILD.md 补 `tools\ffmpeg\ffmpeg.exe` → build 0 警告 0 错误 → 全量 110/110，3.5s）。**已完成**：上传 GitHub（公开仓库 `playfox2025/LiteCut`，main+tag `v0.9.0` = `2a455ec`）；安装真机验证与 I-115/I-116/I-117 见 22:30 记录。**未完成**：T15/T18 其余项人工逐项手测（全部记录在 issues I-114 与 HANDOFF）。
- **I-113 安装程序修复**：重出安装程序时发现 setup 涨到 94.3 MB（`.tmp\publish\Config` 被打进包）→ `make-installer.ps1` 发布前删 `publish\Config`、`installer.nsi` `File /r /x Config`；另修复 `installer.nsi` 被去掉 UTF-8 BOM 导致 NSIS `Bad text encoding: installer.nsi:1`（恢复 BOM）。最终 setup 69,702,089 B。
- 另外补充：剪辑菜单新增空隙导航两项（XAML + `MenuGapPrev_Click/MenuGapNext_Click`），i18n 三语键同步；重新构建 0 警告、测试 110/110、重新打包。

### 最终验证与产物
- `dotnet build LiteCut.slnx -c Release`：0 警告 0 错误（约 3.1 s）。
- `dotnet run --project tests\LiteCut.Tests -c Release`：**110/110 通过**（3.6 s）。
- `pwsh -NoProfile -File scripts\make-package.ps1`：绿色包 `dist\LiteCut-v0.9.0-win-x64-green.zip` **99,427,068 B / 94.8 MB**（SHA256 `cfcadc78e99ed6f5a5d688433ce71b5653614aa65672750a775469b6f342400d`）；安装程序 `dist\LiteCut-v0.9.0-win-x64-setup.exe` **69,702,089 B / 66.5 MB**（SHA256 `d29e4ce7bfc7e27df543b02d86f017d3bb56ccc0896ae3b0b5302805df2ad683`，仍未在本机运行安装/卸载）；`dist\SHA256SUMS.txt`。冷启动墙钟 **1116 / 855 / 877 ms（最大 1116 ms）**；空闲 WorkingSet **164.2 MB** / Private **128.4 MB**。publish exe：FileVersion `0.9.0.0`、ProductVersion `v0.9.0`。
- 真机手测步骤见 `docs\VERIFY.md` T18；本轮未人工逐项按键（诚实记录，见 T18 末尾）。
- 证据/日志：`dist\` 产物与 `SHA256SUMS.txt`；测试输出；`.tmp\publish\LiteCut.exe`。

### 22:30 用户授权后的真机验收（追加）

- 用户 m05023 授权：仓库名 LiteCut、公开；安装测试装到 `C:\Users\Administrator\Desktop\新建文件夹`；其它测试可做。
- 安装验证：setup `/S /D=...` exit 0（8.3s）；已装 exe 与 publish 哈希一致；桌面/开始菜单/卸载快捷方式、HKCU 卸载项与 App Paths 均符合预期；首次启动 1155 ms。
- 真机 T18（t18 夹具）：A7 点轨道头 + Ctrl+9/Ctrl+0 + 选剪辑蓝条跟随、A6 出点/入点逐帧波纹修剪与边界夹取均实测通过；Q 仅验证了边界；W/E/Roll/Slip/Slide/空隙导航/Speed 提示与 T15 待复核项未真机完成（中断原因：自动化键盘焦点丢失，按键落入用户输入法；用户询问后已停止键鼠模拟）。
- 期间修掉 3 个真机暴露的问题：I-115 选择不跟随目标轨；I-116 TimelineControl.StatusMessage 未订阅（轨道头等提示不显示）；I-117 旧工程轨道行序非 PR 叠放序（用户问「为什么V1在V2上边？」）。修复后全量 **112/112**（3.4s），构建 0 警告。
- 最终产物（重打）：绿色包 99,427,946 B（94.8 MB，SHA256 `df5bb4a5b50ebc9393058fddd09084ecd8933fa2734ef5c6b0deea3da9243854`），安装程序 69,706,403 B（66.5 MB，SHA256 `6a4af9b23e226cc7a51fecaaf1c94e43d5283c5fe7cbea1dabffd4ae69ce9f9e`）；冷启动 1229/930/855 ms（max 1229），空闲 WS 168.3 MB / Private 129.3 MB；`dist\SHA256SUMS.txt` 同步，并已重装。
- 仍未完成：T15/T18 剩余真机项、I-104 清缓存。

## v0.9.1（2026-12-20）— GitHub #3：播放音频截断（I-119）

- 用户 2026-12-19 提了三条 issue：#3 播放约 10 秒后音频突然截断无声（视频同时停住）；#2 与 #1（同文重复）导入慢、4K 首播顿挫、疑似音画不同步。本轮处理 #3。
- 根因：`AudioPlayer.Feed` 的 `Math.Abs((short)…)` 在 PCM 采样为 `short.MinValue`（-32768）时抛 `OverflowException`，被 `catch {}` 静默吞掉 → 喂料线程退出；16,384 B 缓冲（85.33 ms/块 @48 kHz·立体声·16 bit）播完即无声。首个 -32768：4K 源 2.8413 s（第 34 块）、MP3 源 13.5444 s。日志里 `audioPosUs` 全部停在缓冲整数倍（2.816 s / 0.8533 s / 0.256 s / 1.024 s / 1.109 s / 6.4 s）与之一一对应。
- 修复：新增 Core `PcmLevels.PeakSample/PeakLevel`（int 提升、封顶 1.0）；`AudioPlayer.Feed` 改用之；catch 不再静默，写 `audio-feeder-failed` 并把原因注入 `LastError`；2 s 槽位超时记 `audio-feeder-stalled`；新增回归测试。
- 验证：构建 0 警告；测试 **113/113**；真 `AudioPlayer` 复现台修前 2.816 s 停 → 修后 4K 20.21 s、MP3 跨 13.54 s 命中点 20.04 s、MP3 从 17 s 起播 6.21 s。
- 产物：`dist\LiteCut-v0.9.1-win-x64-green.zip` 99,428,319 B / 94.8 MB（SHA256 `7c6340f3925ba47d84945ebd1a304bfdd1e50f66953c68a1cb718c33cfb804fe`）；`dist\LiteCut-v0.9.1-win-x64-setup.exe` 69,707,672 B / 66.5 MB（SHA256 `9a8d93349004b4027628f66f32d9363b873ae6d2d5e3e5417cf5ace8e83a56db`）；发布 exe FileVersion 0.9.1.0、ProductVersion v0.9.1；冷启动 1904 / 871 / 857 ms（max 1904），空闲 WS 164.4 MB / Private 127.3 MB；`dist\SHA256SUMS.txt` 同步。
- 未做：桌面安装版 GUI 手测（等用户）、T15/T18 旧遗留、导入性能（#1/#2 已合并到 #2 跟踪）。
## v0.9.1-12201505（2026-12-20）— 播放画面瞬间缩小（I-121）

- 用户反馈（本轮对话）：导入 2580×1080 的 Replay 源后，暂停预览铺满舞台，一按播放画面瞬间缩小并上下留黑。
- 根因：暂停静帧（`FrameService.ExtractAsync`，`scale=W:H:force_original_aspect_ratio=decrease`，无 pad）位图是素材比例 2.389:1；播放帧（`VideoPumpPolicy.BuildArgs`，`scale=1280:720:…decrease,pad=1280:720:(ow-iw)/2:(oh-ih)/2`）被补成 16:9 位图。`PreviewSurface.OnRender` 用 `LayerGeometry.Fit(seq.W, seq.H, bmp.PixelWidth, bmp.PixelHeight)`，于是暂停 2579×1080、播放 1920×1080（宽度小 25%，且 16:9 位图内实际内容只有 1280×536）。
- 修复：`VideoPumpPolicy.FitFrameSize(width, height, contentWidth, contentHeight)` 按素材比例把泵画布上限适配成偶数尺寸（中 1280×536 / 高 1920×804 / 低 854×356；竖屏 1080×1920 → 404×720；16:9 不变；未知尺寸兜底 = 原上限）；`MainWindow.EnsurePlaybackVideo` 先用 `PumpSize()` 取上限再 `FitFrameSize(maxWidth, maxHeight, video.Asset?.Width ?? 0, video.Asset?.Height ?? 0)` 传给 `StartPlaybackVideo`；`BuildArgs` 的 scale/pad 不变（pad 补边对 1:1 素材是空操作，旋转素材仍保住固定字节数）。`PlaybackTests` 新增 I-121 回归。另 `make-package.ps1` 加运行中实例检测（跳过测量并警告）。
- 验证：构建 0 警告；测试 **114/114**（3.7 s）；真实 ffmpeg 取帧旧画布 1280×720 内容仅行 92..627、新画布 1280×536 内容行 0..535 铺满；真 `PlaybackVideoPump` 冒烟 520 ms 内 8 帧 1280×536 无 stderr；真实 `LayerGeometry.Fit`：暂停 2579.3×1080、修后播放 2579.1×1080、修前 1920×1080。
- 产物：`dist\LiteCut-v0.9.1-12201505-win-x64-green.zip` 99,428,647 B / 94.8 MB（SHA256 `97b7f9b87b88f27291f4a2b3849a07f88597fad381ecdb713cdc9094d228f6b0`）；`dist\LiteCut-v0.9.1-12201505-win-x64-setup.exe` 69,680,907 B / 66.5 MB（SHA256 `092dbbcc323e3c092a6233fe95cb204dfa1eb99844771e4da03208532fe1504c`）；发布 exe FileVersion 0.9.1.0、ProductVersion v0.9.1-12201505+fa3a29c；`dist\SHA256SUMS.txt` 同步。
- 实测（15:07 按新命名重打包时用户已关闭 LiteCut）：冷启动墙钟 1321 / 1116 / 1074 ms（max 1321）；空闲 WorkingSet 163.4 MB / Private 127.8 MB。
- 命名：原拟 v0.9.2；用户定为小修复不升版本号、原版本号加 `-MMDDHHMM` 尾缀 → 重命名为 v0.9.1-12201505（12-20 15:05）并重打包，v0.9.2 tag/release 已撤回。
- 未做：桌面安装版 GUI 复测（等用户装 v0.9.1-12201505）；#1/#2（I-120）未动。

## Alpha_v0.9.2（2026-12-28，测试版）— 预览代理体验改造（I-120 / GitHub #2）

- 用户要求（12-20 15:12）：预览代理设置像皮肤/语言一样、新建预设后立刻刷新、预览框下快捷选择同步更新、设置里可用鼠标直接拖动排序、「自动」改「原画」，并按自己想法改善代理使用体验；12-28 要求开始迭代 `Alpha_v0.9.2`，把 issue 和要改的处理完并打包验收。
- 改动概览：
  - **一个概念**：预览来源 = 原画（默认）｜某个代理预设；删除快捷栏的「预览画质（自动/高/中/低）」与设置里的旧表单。`Preferences` 用 `PreviewSource`（默认 `original`）取代 `PreviewQuality`，旧值一次性迁移（auto→原画，high/medium/low→1080p/720p/540p）。
  - **新 `src\LiteCut.Core\Media\PreviewSourceResolver.cs`**：`ProxyPolicy.NeedsProxy(asset,preset)` 决定是否值得转代理（非 h264、非 8-bit 白名单像素格式、帧率高于预设、宽或高大于预设 → 转；否则直放原画跳过转码）；`PreviewSourceResolver.Resolve(asset,prefs,proxiesDir)` 返回实际来源（原画/代理文件）、画布尺寸（代理规格按源比例偶数适配）、是否需要重建。
  - **`ProxyService`**：代理文件名带规格 `{assetId}-{w}x{h}@{fps}.mp4`（`ProxyFileName/ProxyPathFor/SpecKey`），改规格旧文件不会被误用；`TranscodeAsync` 增加低优先级与暂停挂起（`NtSuspendProcess/NtResumeProcess`）支持；新增 `GetDirectoryUsage/IsReferencedByPreset/CleanupUnused` 用于「清理未使用代理」。
  - **设置页 `SettingsWindow`**：预览代理块改为 ListBox（照语言/皮肤）：原画固定第一、点选即生效、新建/复制/改名/改规格/删除即时保存并广播 `App.PreviewSettingsChanged`；鼠标拖动改顺序（`Alt+↑/↓` 兜底）；尺寸/帧率校验、重名、12 个上限、至少留 1 个；「打开代理文件夹」「清理未使用代理」显示占用。`ProxyDialog` 模态进度框不再被引用（文件保留）。
  - **主窗 `MainWindow`**：`SourceCombo`（预览框下快捷选择）改由同一 `App.Prefs.ProxyPresets` 生成：原画 + 预设名列表；设置变更经 `App.PreviewSettingsChanged` → 即时重建下拉、同步队列、刷新预览；播放/暂停取帧与泵都按解析后的来源与画布尺寸。停播抽帧尺寸与泵画布上限一致（按面板大小取偶，原画上限 1920×1080）。`VideoPumpPolicy.BuildArgs` 去掉 `pad=`，改为直接 `scale={w}:{h}:force_original_aspect_ratio=decrease`（I-121 的等比画布修法保留）。
  - **后台按需生成**：新增 `src\LiteCut.App\Media\ProxyQueue.cs`（单并发工作线程 + 暂停/取消）；导入后不再同步转码、不锁主窗；只有当前来源为代理且素材 `NeedsBuild` 时才入队，按时间线剪辑离播放头由近到远排序；播放时挂起转码、停止后继续；状态栏提示进度/暂停/取消/失败/跳过/完成；生成成功写回 `Asset.Proxies[presetId]`、标脏、仍用该预设则立刻换源刷新；失败回退原画并提示；切回原画取消未完成任务。
  - **`MediaProbe`**：像素格式正则修复（`h264 (Constrained Baseline) (avc1 …)` 两组括号也能解析出 `yuv420p`）；`MediaTests` 增加 h264/yuv420p 断言。
  - **三语言**：zh-CN / zh-TC / en-US 同步更新（各 387 键，删旧 `preview.quality.*`）。
  - **版本**：`Alpha_v0.9.2`（测试版，按 `Alpha_` + 对应正式版规则）：AppInfo.Version、csproj（Version `0.9.2-alpha`、AssemblyVersion/FileVersion `0.9.2.0`、InformationalVersion `Alpha_v0.9.2`）、make-package/make-installer/installer.nsi 默认值同步；`installer.nsi` 保持 UTF-8 BOM。
- 验证：构建 **0 警告 0 错误**；全量测试 **118/118**（4.1 s），新增 `PreviewSourceTests` 4 例（NeedsProxy 规则、解析器、规格文件名+清理、真实 ffmpeg 端到端 2580×1080→代理 1280×536 h264 yuv420p，722 ms）。打包：绿色包 `dist\LiteCut-Alpha_v0.9.2-win-x64-green.zip` 99,445,474 B / 94.8 MB（SHA256 `ae1d28207d0aa04e8d1feccca767daffa503bf4b7b939163a45123d1f8736a05`）；安装程序 `dist\LiteCut-Alpha_v0.9.2-win-x64-setup.exe` 69,716,168 B / 66.5 MB（SHA256 `67831a9eff975cd531ffd2bd9ad9e2bcf0de6e3c026e1a4ec0e15790c5b9e2fe`）；`dist\SHA256SUMS.txt` 同步。冷启动墙钟 1154 / 953 / 939 ms（max 1154）；空闲 WorkingSet 177.3 MB / Private 133.6 MB。开发版 Release 冒烟启动正常（`startup ms 1873`、`selfcheck ok=true`）。
- 未做/未验证：桌面 GUI 手测未做（本会话 Computer Use 取用该应用超时未授权 APP_ACCESS_TIMED_OUT：设置页拖动排序、快捷栏同步、点播切源、队列状态提示待用户装 `Alpha_v0.9.2` 验收）；安装/卸载未跑；#2 其余两项（4K 原画首播顿挫、音频主时钟/PTS 调度）与设计稿里标可取舍的卡顿提示条/来源角标不在本轮。
- 发布渠道：测试版，GitHub Release 标 `prerelease:true`，按留存规矩只保留最新 3 个测试版。

---

## 2027-01-01 Alpha_v0.9.3 测试版：播放引擎重做（M0–M6 部分达成）

- **版本**：`Alpha_v0.9.3`（测试版，分支 `exp/gpu-proxy-encode`）：AppInfo.Version / InformationalVersion=`Alpha_v0.9.3`，csproj Version `0.9.3-alpha`、AssemblyVersion/FileVersion `0.9.3.0`，make-package/make-installer/installer.nsi 同步。
- **内容**：MF 硬解 → D3D11 VideoProcessor → D3D9Ex 共享面 → D3DImage（M3）；WASAPI 音频主时钟 + ffmpeg PCM，seek 重建（M4）；D3D11 场景合成：多视频层/变换/不透明度/图片/文字（M5）；暂停同源、暂停态 scrub、`playback-stats`（M6 部分）。修 4K 预览回抽（IMFDXGIBuffer/IMFSample 过早释放）与 seek 死锁。
- **验证**：构建 0 警告；127/127 测试；各阶段证据见 `docs\PLAYBACK-ENGINE-PLAN.md` §19–§23 与 `.out\evidence\playback-engine\(m3|m4|m5|m6)\`。
- **未做/未达**：seek 精确帧 ≤200 ms 未达（落定 0.9–4.7 s）；预热点、后台让路、设备丢失/多显卡/旋转/VFR/10-bit 回退、WriteableBitmap 回退、专用对照未做；多图层偶发长缓冲未定位。
- **实测**：冷启动 2212/1738/1751 ms（复测 2183/1794/1740 ms，最大 > 2 s SPEC 未达）；空闲 WorkingSet 205.2 MB / Private 192.0 MB；green 99,498,055 B / setup 69,746,304 B。
- **发布**：GitHub Release `Alpha_v0.9.3`，`prerelease:true`，target `exp/gpu-proxy-encode` 分支提交。


## 2027-01-01 Alpha_v0.9.4 测试版：M6 补全（旋转/呈现回退/预热/空闲释放/后台让路）

- **版本**：`Alpha_v0.9.4`（测试版，分支 `exp/gpu-proxy-encode`）：AppInfo.Version / InformationalVersion=`Alpha_v0.9.4`，csproj Version `0.9.4-alpha`、AssemblyVersion/FileVersion `0.9.4.0`，make-package/make-installer/installer.nsi 同步。
- **内容**（自 Alpha_v0.9.3 起 5 个提交）：M6 旋转元数据（90c0c3b）、WriteableBitmap 呈现回退（5da4a6c）、预热会话/热起播/scrub 复用/UsToFrameRounded（dc142a0）、停播 30 s 释放预热会话 + 波形构建让路（a510722）、兼容/回退矩阵（a29bb02）。
- **验证**：构建 0 警告 0 错误；127/127 测试；证据见 `docs\PLAYBACK-ENGINE-PLAN.md` §24–§28、`.out\evidence\playback-engine\m6\`。
  - 旋转：rot90 竖画幅与 ffmpeg autorotate 参考相关 0.9515，rot180 相关 0.9601。
  - 呈现回退：`LITECUT_PRESENT=wbm` 强制软呈现：nana 310/310/310 err=""；multi 四层 443 presented / 329 sceneBlits / 1316 layers，画面一致。
  - 预热：nana2 首帧 99.6 ms、原生 333 帧 dropped 0、err=""；热起播 40/42 ms；scrub 后 35 ms 复用 in-flight seek；60 步逐帧 6 次合并 seek。
  - 空闲释放：prepare 23:23:58.114 → `native-preheat-released afterMs=30000` 23:24:28.149；释放后按 Play 重新 `native-engine-start`，playback-stop presented=176 dropped=0 err=""。
  - 波形让路：`waveform-yielded` 在 playback-start 后 43 ms 取消；停播后缓存重建 97,640 B。
- **未做/未达**：seek 精确帧落定慢（A5 ≤200 ms 未达）；多图层偶发长缓冲未定位；设备丢失/多显卡专门用例、HDR 色调映射、空隙/离线/选框/HiDPI 对照未做；锁屏/RDP 前缓冲不可用未真机验。
- **实测（打包脚本）**：冷启动 1829/1445/1514 ms（最大 1829 < 2 s）；空闲 WorkingSet 204.7 MB / Private 188.4 MB；green 99,501,468 B / setup 69,749,577 B；SHA256 见 dist\SHA256SUMS.txt。
- **发布**：GitHub Release `Alpha_v0.9.4`（prerelease，target `exp/gpu-proxy-encode`）。
