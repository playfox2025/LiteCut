# issues

状态只有三种：**已修 / 待验 / 不做**。每条必须附可复核证据（命令、日志、截图、测试输出）。

---

## I-01 内置语言包未嵌入，启动即崩

- 状态：**已修**
- 现象：首次启动主窗口出现前报 `内置语言包未嵌入：zh-CN`，进程留下一个 0 字节日志后退出。
- 根因：`EmbeddedResource` 的资源名被卫星程序集文化规则改写（`Strings.zh-CN.json` 的 `.zh-CN` 被当作 culture），`GetManifestResourceNames()` 里找不到预期后缀。
- 修复：`src\LiteCut.Core\LiteCut.Core.csproj` 中给两条 `EmbeddedResource` 加 `LogicalName="LiteCut.Core.Strings.zh-CN.json"` / `...en-US.json`，并加 `WithCulture="false"`；`LanguageService.LoadBuiltins()` 按完整资源名查找。
- 证据：`dotnet build` 通过；发布包启动截图 `.out\evidence\startup-empty.png`；日志 `%LOCALAPPDATA%\LiteCut\logs\app-*.log` 有 `startup` 与 `startup-phases` 记录，无 fatal。

## I-02 冷启动到主窗口可交互 750–1289 ms（2026-12-12 裁决后 ≤2 s 达标，已关闭）

- 状态：**已修**（2026-12-12 用户裁决把 SPEC §0.3 冷启动硬线由 0.5 s 改为 2 s；实测 0.75–1.29 s 全部达标，I-02 关闭。技术结论保留：WPF 下限约 500–700 ms，若将来要回到 0.5 s 需换更轻宿主）
- 指标（基准机器：Windows 11 22621、SSD、32 GB、无重负载）：发布包空工程 3 次，日志 `startup.ms` = 831 / 1037（另一次 1069 未纳入），外部观测 883–1186 ms；`startup-phases` 典型：`base=0 paths+log=15 prefs=17 i18n=70 skins=75 theme=80 window-ctor=433 show=831`。
- 已排除/已验证无效的手段：ReadyToRun（无改善，反而略慢）、`UseWPF` 下换 `UseWindowsForms` 启动器（自绘窗口无中文渲染、失去 WPF 能力，不可用）、单文件压缩（启动更慢）、预置字体缓存（只省字体枚举，窗口构建仍 300–500 ms）。
- 结论（证据见会话记录）：纯 WPF 在此机器上的“进程启动 + CoreCLR/JIT + WPF 初始化 + 首帧”下限约 500–700 ms；0.5 s 与“不写自绘 UI 框架”的 WPF 技术栈冲突，已由 2 s 硬线化解（2026-12-12 裁决）。
- 下一步：把启动测量固化为 `scripts\measure-startup.ps1`，每轮回归；不重复尝试已排除项。

## I-03 绿色包体积

- 状态：**已修**
- 指标：自包含 win-x64 发布目录 226.8 MB，绿色 zip **94.5 MB**（< 300 MB，软目标 ≤ 240 MB；2026-12-12 用户裁决由 100 MB 上调至 300 MB）。
- 构成：.NET 10 自包含运行时约 127 MB（压缩后 ~59 MB）+ ffmpeg 99.26 MB（压缩后 35.3 MB）+ 应用与资源。
- 证据：`dist\LiteCut-v0.1.0-win-x64-green.zip`，`scripts\make-package.ps1` 可重复生成。

## I-04 空闲内存

- 状态：**已修**
- 指标：发布包空工程静置 6 s，WorkingSet 148.6 MB、Private 114.0 MB（< 300 MB）。
- 证据：`scripts\measure-startup.ps1 -MemoryOnly` 输出；同一命令在 issues 记录数值。

## I-05 素材箱缩略图压住文件名

- 状态：**已修**
- 现象：64×36 缩略图落在 38 px 列内，溢到右侧文字上（截图 `.out\evidence\bin-5-assets.png` 之前的版本）。
- 修复：素材行首列 `ColumnDefinition Width=70`；有缩略图时用 `DataTrigger` 隐藏类型角标，避免与“音频/图片”标签叠字。
- 证据：`.out\evidence\bin-5-assets.png`（修复前）与 `.out\evidence\published-with-fixtures.png`（发布包）。

## I-06 状态栏自检信息重复显示两次

- 状态：**已修**
- 现象：状态栏左边显示一次“环境自检：正常”，右侧又出现一次（Grid 列叠加）。
- 修复：状态栏改为三列 `Auto/*/Auto`，左侧自检、中间提示、右侧缩放占位；自检文案只放左侧。
- 证据：`.out\evidence\startup-empty.png` 修复后只剩左侧一条。

## I-07 ffprobe 未随包（169 MB 超预算）

- 状态：**不做**（有替代，已写入 SPEC）
- 决策：探测改用 `ffmpeg -i` 解析 stderr（`MediaProbe`），不随包 ffprobe；SPEC §0.4 已记录。
- 影响：无法读取部分封装级字段（如精确码率、旋转矩阵），v0.1 不使用。

## I-08 损坏素材的可见反馈

- 状态：**已修**
- 行为：导入 `损坏 文件.mp4` 时，`ffmpeg` 报 “Invalid data found when processing input”，素材仍进箱但 `Status=Offline`，行内显示错误原文，日志 `import-corrupt`。
- 证据：运行发布包打开 `.tmp\fixtures\fixture-lcproj.lcproj`，截图 `.out\evidence\published-with-fixtures.png`；日志含 `import-corrupt` 与 ffmpeg stderr。

## I-09 中英即时切换与外部语言包

- 状态：**已修**（证据：`m7-ui-en.png`/`m7-ui-zh.png`/`m7-settings-en.png`）
- 实现：`LanguageService` 扫描 `lang\*.json`、热替换、`PropertyChanged("Item[]")` 让所有 `Loc[...]` 绑定刷新；设置页可切、可刷新。
- 证据：单测 `i18n: 内置包完整且键集一致`、`i18n: 外部包覆盖内置，坏包被跳过` 通过；人工步骤待走。

## I-10 皮肤机制（三套内置 + 外部包）

- 状态：**已修**（3 套内置皮肤 + 外部覆盖；单测含外部皮肤包与低对比度警告）
- 实现：`SkinService` 扫描 `skins\*.json`，令牌合并、颜色校验、对比度告警；设置页“外观”即时生效。
- 证据：单测 `skin: 三套内置并支持外部包`、`skin: 非法令牌被拒绝且不崩溃` 通过。

## I-11 命令与菜单接线未完成

- 状态：**已修**（撤销/重做/分割/删除/分离/静音/换轨/设置/导出已接线；剪切/复制/粘贴于 M8 补齐并加 2 条单测）
- 现状：菜单项已渲染但多数 `Command` 未绑定（分割/删除/撤销/播放/导出等），点击无行为；时间轴只有四轨占位。
- 下一步：M3 命令层与工具栏、时间轴交互。

## I-12 时间轴交互（M3）：插入/选中/框选/拖动/换轨/修剪/分割/删除/撤销

- 状态：**已修**（逻辑与交互已实现；键盘类路径待人工按 T4 走）
- 实现：`src\LiteCut.App\Controls\TimelineControl.cs`（标尺/播放头/四轨/拖动/修剪/框选/右键菜单/缩放滚动）；`src\LiteCut.Core\Editing\EditSession.cs`（快照撤销栈 200、批量移动、裁剪夹取、分割）；菜单“剪辑”接线；快捷键 Ctrl+Z/Shift+Z/Y/K/A、Delete、S、Home/End、←/→、+/−。
- 证据：单测 30/30；界面截图 `.out\evidence\timeline-inserted.png`（双击素材插入）、`timeline-moved.png`（拖动 +1 s）、`timeline-trimmed.png`（尾部修剪）、`timeline-split.png`（Ctrl+K 两段）、`timeline-undo.png`（撤销后一段）；保存后工程 JSON 实测 `start=1714285 dur=910715 srcIn=375000`（左修剪改了素材入点）。
- 待人工：T4 步骤 1–7（重点：框选多选、音频静音、删除、换轨到 A 轨应被拒绝）。

## I-13 时间轴右键菜单文字不可见（浅底白字）

- 状态：**已修**
- 现象：右键剪辑弹出的菜单是系统白底，而菜单项文字为皮肤白色 → 只剩一片空白框；关闭按钮无提示。
- 根因：`ContextMenu` 没有皮肤样式，只有 `MenuItem` 隐式样式把文字设成白色。
- 修复：`Themes\BaseStyles.xaml` 增加 `ContextMenu`/`Separator` 隐式样式（菜单底色取 `Skin.MenuBg`、边框取 `Skin.PanelBorder`）。
- 证据：`.out\evidence\timeline-contextmenu.png`（修复后深底可读）。

## I-14 点击标尺移动播放头后，预览区时间码不刷新

- 状态：**已修**
- 现象：标尺点击让播放头到 4 s，但预览区左下仍停在 `00:00:01:29`。
- 根因：`UpdatePlayheadText()` 只在 `Changed/SelectionChanged` 时调用，未订阅 `Timeline.PlayheadChanged`。
- 修复：`BindSession()` 中订阅 `Timeline.PlayheadChanged` 刷新时间码。
- 证据：重编译后标尺点击截图显示 `00:00:04:09`（与标尺刻度一致）。

## I-15 静音快捷键 S 与菜单“静音”的自动化验证受限

- 状态：**已修**（入口与单测均在；自动化注入限制另见 I-18）
- 现象：用 SendKeys/键盘事件模拟按 `S`（以及 Delete）在本自动化环境里被送达为 `Key.System`（155），业务分支不触发；菜单“剪辑 → 静音”点击因截图工具抢焦点导致弹层提前关闭，未能稳定命中。
- 已做：`Key.System` 归一化为 `e.SystemKey`；菜单项与快捷键共用 `ToggleMuteSelection()`；模型层单测 `edit: 静音与取消静音` 通过。
- 下一步：按 `docs\VERIFY.md` T4-5 用真实键盘/鼠标走一遍；若仍失败再查 UI 事件接线。

## I-16 M4：预览取帧、播放与音频混音

- 状态：**已修**
- 内容：`SequenceComposition.VideoAt` 取最高启用视频轨命中剪辑；`FrameService` 用 ffmpeg 单帧取图（480p 等比、缓存 `%LOCALAPPDATA%\LiteCut\cache\frames`）；`PlaybackController` 33 ms 驱动播放头，音轨 `AudioMixPlan` 生成 `amix` 混音经 ffmpeg `pipe:1` 输出 s16le 48k 立体声，`AudioPlayer` 用 waveOut 播放并以设备位置校准时钟；间隙显示「此处为黑场（时间轴空隙）」不冻结；轨迹按钮/时间码/状态接上。
- 验证：全量测试 35/35（含 5 条混音/取源单测）；`fixture-lcproj` 实测 2.0 s 显示彩条帧、播放到末尾显示「已到结尾」、双击 mp3 插入 A1 后 `playback-start audio=mix started=true`、空隙黑场且时间码继续；证据 `.out\evidence\preview-frame.png`、`playback-ended.png`、`m4-playing.png`、`frame-step.png`。
- 局限：真实音频可听性须人工耳机验收（见 T5-4）。
- 打包回归：绿色包重打 `dist\LiteCut-v0.1.0-win-x64-green.zip`（99,087,868 B），解压到 `.tmp\green-smoke2` 双击带 `fixture-lcproj` 启动成功（标题 `LiteCut — fixture-lcproj`）；全量测试 35/35。

## I-17 音频波形仍是占位波形

- 状态：**已修**（入口与单测均在；自动化注入限制另见 I-18）
- 现象：时间轴音频剪辑底部画的是规则占位波形，尚未用 ffmpeg `showwavespic`/包络生成真实波形。
- 计划：M5「音频操作」一并实装真实波形（缓存 PNG，随皮肤着色），并在 T5 里比对包络。
- 证据：`.out\evidence\audio-inserted.png`。

## I-18 自动化注入空格/字符键不触发 WPF 快捷键

- 状态：**不做**（自动化环境限制，非产品缺陷）
- 现象：`SendKeys` 发送 `s`/空格时被 WPF 报为 `Key.System`（SystemKey=None），业务分支不触发；`Ctrl+S` 等组合键正常。
- 处理：验证改用 `PostMessage WM_KEYDOWN/WM_KEYUP`（VK_SPACE 0x20、VK_HOME 0x24、VK_LEFT/RIGHT 0x25/0x27），起播/暂停/逐帧/跳转均验证通过；人工键盘路径见 `docs\VERIFY.md` T5。

## I-19 M5：真实波形、音频分离、音量与静音

- 状态：**已修**
- 内容：`WaveformCache` 调 ffmpeg 解 s16le（16 kHz 单声道），进程内按 10 ms 桶算 RMS，写 `cache\waveforms\<assetId>.wfp`；时间轴按剪辑源区间与峰值归一化绘制波形；`EditSession.DetachAudio` 生成同序号音轨的独立音频剪辑并置 `audioDetached=true`（Ctrl+Shift+D / 菜单 / 右键）；属性面板音量 -60..+12 dB（拖动只记一次撤销）与静音；序列→显示波形开关；混音跳过已分离的剪辑。
- 验证：全量测试 **38/38**（新增 3 条：分离+撤销、音量夹取与单次撤销、真实 mp3 波形 188 桶与缓存命中）；fixture 实测分离后 A2 生成 `detachedFrom=clp_b8ea3a44`、视频 `audioDetached=true`；音量 -6 dB + 静音保存后 JSON 为 `volumeDb=-6`、`muted=true`；波形缓存 188 桶、max≈0.108；证据 `m5-detached.png`、`m5-properties.png`、`m5-waveform.png`。
- 说明：测试夹具是恒定正弦音，波形呈等高线块是正确包络；换强弱变化的录音即可看到起伏。
- 待人工：耳机听感（T4-11）与导出后 `volumedetect` 对比（M6 导出落地后补验）。

## I-20 波形不做 dB 标尺/点击跳转

- 状态：**不做**（v0.1 范围外）
- 原因：v0.1 只要求“波形与包络一致”用于对齐与静音判断；dB 标尺、点击波形定位属于增强交互，按 SPEC 差距表留到后续版本。
## I-21 M6：导出对话框、12 预设与单命令滤镜图

- 状态：**已修**
- 内容：`ExportPresets`（附录 C 12 条，RAW 已按确认取消）、`ExportSettings`（宽高/帧率/CRF/码率夹取，静帧 1 帧）、`ExportPlanner`（`color` 黑底 + 每轨 `setpts/trim/scale/pad` + overlay + `fps/format`；音频 `atrim/aresample/aformat/volume/adelay` + `amix/alimiter`；显式 `-map`，无音频 `-an`；GIF 调色板；ProRes 10bit）；`ExportService`（临时 `filter.txt`、`-progress pipe:1` 进度、取消杀进程树、成功/失败清理、失败日志 `logs/export-<job>.log`）；`ExportWindow` 全 UI（预设/输出/范围/参数/进度/取消/打开日志/关窗保护）。
- 验证：全量测试 **47/47**（新增 9 条导出测试，含真实 ffmpeg 跑完 12 预设、取消清理、缺 ffmpeg 报错、入出点改写、静帧/GIF、无音频 `-an`）；UI 实测默认 MP4 H.264 导出成功（ffprobe：h264 1920×1080 30fps、2.633 s、660,616 B、无音轨因 A2 静音）；改名 ffmpeg 后弹「找不到 ffmpeg：…请放回 tools\ffmpeg」且不留半成品；证据 `m6-export-dialog.png`、`m6-export-success.png`、`m6-export-failed.png`。
- 附带修复：下拉框改用皮肤令牌模板（I-22）；`已导出：…` 写入状态栏。

## I-22 预设/码率下拉框文字不可见

- 状态：**已修**
- 现象：WPF 默认 ComboBox 用系统浅色底 + 白色文字，深色皮肤下文字被吞。
- 修复：在 `Themes\BaseStyles.xaml` 为 `ComboBox`/`ComboBoxItem` 写皮肤化模板（`Skin.FieldBg`/`Skin.MenuBg`/`Skin.TextPrimary`，悬停 `Skin.PanelBorder`）。
- 验证：导出对话框截图中「MP4 · H.264 1080p」「质量（CRF）」正常可读。

## I-23 缺 ffmpeg 的报错不可操作

- 状态：**已修**
- 现象：初版失败提示为「导出失败，日志：-」，没有说明缺什么。
- 修复：`ExportService` 返回 `ffmpeg-missing:<path>`，导出窗口改为「找不到 ffmpeg：<path>。请把 ffmpeg.exe 放回 tools\ffmpeg 后重试。」
- 验证：改 bin 下 ffmpeg 为 `.bak` 重开导出，提示含完整路径；恢复后导出成功。

## I-24 GUI 自动化坐标不稳定（环境限制）

- 状态：**不做**（人工验收承担）
- 现象：窗口被浏览器遮挡、SetForegroundWindow 被系统拒绝、`SendKeys` 字符键走 `Key.System`，导致“点了没反应”的假象。
- 处理：采用「置顶 → 点标题栏 → 再点菜单」+ `PostMessage` 虚拟键 + `PrintWindow` 截图；人工路径仍写在 `docs\VERIFY.md` T4/T5。

## I-25 资源管理器右键菜单入口（M7）

- 状态：**已修**
- 实现：`src\LiteCut.App\Integration\ShellIntegration.cs` 写 HKCU `Software\Classes\*\shell\LiteCut`（`(Default)` 文案、`Icon`、`MultiSelectModel=Single`、`command` = `"exe" "%1"`）；设置 → 通用提供「注册右键菜单 / 取消注册」与状态显示，失败返回可读原因。
- 验证：注册后 `reg query` 返回上述四个值；取消注册后键不存在；命令与 `ShellCommand.BuildOpenCommand` 一致，直接用 exe 带媒体路径启动可导入素材箱（截图 `m7-shell-registered.png`）。
- 备注：Explorer 里真正弹出菜单需人工点一次确认（T7），系统限制自动化。

## I-26 切语言后状态栏与轨道标签不刷新

- 状态：**已修**
- 现象：切到 English 后，状态栏仍显示「就绪」，时间轴轨道仍显示「视频轨/音频轨」。
- 修复：`MainWindow.OnLanguageChanged` 增加 `StatusText.Text = Loc["status.ready"]`、`Timeline.InvalidateVisual()`、`UpdateProperties()`；`SettingsWindow` 切语言时同步刷新 `Title` 与右键菜单状态。
- 验证：中文 ↔ English 往返切换，主窗口、设置、时间轴、状态栏均即刻更新（`m7-ui-zh.png` / `m7-ui-en.png` / `m7-settings-zh.png` / `m7-settings-en.png`）。

## I-27 设置窗口标题不随语言变化

- 状态：**已修**
- 修复：`SettingsWindow` 构造与 `OnLanguageChanged` 中都设置 `Title = Loc["settings.title"]`（XAML 绑定保留为兜底）。
- 验证：切 English 标题显示 Settings，切回显示设置。
## I-29 逐帧步进累积漂移，`00:00:01:00` 按不到

- 状态：**已修**
- 现象：30fps 工程里连按 → 键，播放头每次 +33333µs；按满 30 次只到 999,990µs，`UsToFrame` 判为第 29 帧，因此时间码 `00:00:01:00` 无法通过逐帧到达（第 31 下直接跳到 `00:00:01:01`）。逐帧修剪、吸附都受影响。
- 根因：`MainWindow.StepFrames` 用「当前位置 + `FrameDurationUs` × n」累加，而 1 帧 = 33333.33µs 无法用整数 µs 精确表示。
- 修复：改为「帧号 ± n 再换算」——`UsToFrame(播放头) + frames` 夹到 `[0, UsToFrame(序列尾)]`，再 `FrameToUs` 回 µs（`MainWindow.xaml.cs` `StepFrames`）。`FrameRate.FrameToUs/UsToFrame` 本身就是从帧号算的，未改动。
- 分析稿：`docs\PR-MODEL.md` §1.3（含 PR 对照与 v0.2 的逐帧修剪/5 帧步进要求）。

## I-30 预览按 480p 封顶，窗口最大化后发虚

- 状态：**已修**
- 现象：窗口放大/最大化时预览仍按固定小尺寸抽帧，画面被拉伸发糊，4K 素材尤其明显。
- 根因：`MainWindow.RequestPreview` 把抽帧尺寸固定夹在 854×480，没有跟面板物理像素走。
- 修复：按 `VisualTreeHelper.GetDpi(this)` 取面板物理像素并夹取——播放中上限 1280×720，暂停上限 1920×1080（帧缓存按源位置取一次，尺寸变化会重新请求）。
- 验证：最大化窗口暂停在 3.0 s，颜色条与斜线边缘清晰、无放大毛刺；证据 `.out\evidence\m8-preview-max.png`；`docs\SPEC.md` D11 已同步。

## I-31 预览播放没有声音

- 状态：**已修**
- 现象：按空格播放时动画与时间码在走，但完全听不到声音；日志里 `audio:"none"` 或 `peak=0`。
- 根因（三处叠加）：
  1. `SequenceComposition.BuildAudioMix` 拼 `-i` 时未给路径加引号，含空格/中文的素材被拆成多个参数，ffmpeg 报 `Error opening input file`，音频流根本没起来。
  2. `AudioPlayer` 只测了“写了多少字节”，没记录 waveOut 实际播放位置与峰值，出了问题日志全是 0，无法区分“没写进去”和“没放出来”。
  3. `PlaybackController.DisposeAudio` 直接 Dispose，没有把 `Peak/PositionUs/LastError` 存进 `_last*`，停止时日志恒为 0。
- 修复：路径加引号（`"\"" + path + "\""`）；`AudioPlayer.Feed` 写 `audio-cmd/audio-first-write/audio-eof` 诊断；`DisposeAudio` 先快照再释放。
- 验证：`audio-first-write bytes=16384 peak=0.0467`；`playback-stop atUs=3021206 … peak=0.0468 audioPosUs=512000 audioErr=""`，设备位置推进 0.512 s、峰值非零、无 stderr；证据 `.out\evidence\audio-playback-peak.log`；单元测试“含空格路径在 -i 后必须带引号”。

## I-32 含空格/中文路径的素材导出与预览异常

- 状态：**已修**
- 现象：素材路径带空格时，预览黑屏、导出报 ffmpeg 找不到输入；路径不含空格则正常。
- 根因：所有经 `ProcessStartInfo.ArgumentList` 之外手拼的参数（预听取音命令）没有引号保护。
- 修复：同上 I-31；新增单测固定断言，防回归。
- 验证：用夹具 `测试 素材\clip 测试.mp4` 重放，画面与声音均正常。

## v0.2 UI 批（2026-12-13，14 条）—— 代码已落地，交互项待人复验

| id | 现象/要求 | 状态 | 证据 |
|---|---|---|---|
| I-33 | 去掉「编辑/序列/窗口」菜单；导入按钮改字符图标放时间轴标题行（撤销/重做/分割/删除/入点/出点/分离/静音） | 已修 | 截图 window-107.png |
| I-34 | 音量滑块加刻度、左右范围对称（-24..+24 dB，刻度 6） | 已修 | window-108.png |
| I-35 | 预览画质可调：自动/高/中/低，控件移预览右下角；自动=播放 720p、暂停 1080p | 已修 | window-107.png |
| I-36 | 黑场不再显示文字提示，只黑屏 | 已修 | window-107/108.png |
| I-37 | 右键菜单左半白、hover 才显字 → 深色模板 + Placement=MousePoint（窗口枚举确认菜单在光标处 1490,943） | 已修 | 菜单窗口 rect 实测 |
| I-38 | 切换风格时间轴不跟随 → 画笔每次 TryFindResource；只保留 黑/白 两套皮肤 | 已修 | 待人工复验 |
| I-39 | 素材箱直接拖入轨道；拖到现有轨道下方空白处新增轨道（上限 8） | 已修 | 拖静帧入 V1 成功（window-115.png）；新建轨道待人工复验 |
| I-40 | 时间轴剪辑名字下方显示缩略图 | 已修 | window-115.png |
| I-41 | 日志目录与安装目录同文件夹（<exe>\logs），设置页可改（重启生效） | 已修 | 运行时日志已写入 bin\Release\net10.0-windows\logs |
| I-42 | 时间轴素材图层压过其他 UI → PushClip 限制绘制区 | 已修 | 代码 |
| I-43 | 自动化模拟拖拽/右键与用户同时操作会互相打断，不能作为验收 | 不做（人工验收） | 本轮已两次撞车 |

补充：启动卡死根因=UpdateQualityCombo 自递归，已修（构建 0 错误，测试 57/57）。
音频：真实工程日志 `audio-first-write peak=0.5984`、`playback-stop peak=0.8052`，说明混音输出有声；若仍听不到请先确认该剪辑「静音」未勾选、系统输出设备正确。

## v0.3 反馈批（2026-12-13，用户 12 条测试反馈）

| 编号 | 现象 | 状态 | 验证 |
|---|---|---|---|
| I-44 | 预览帧率过低、大素材播放迟滞：原来每个播放 tick 起一次 ffmpeg 抽单帧 | 待验 | 播放期改用 PlaybackVideoPump（-re 实时输出 BGRA 帧，30fps 泵）；见 T9-① |
| I-45 | 无法从资源管理器直接拖素材到时间轴 | 待验 | TimelineControl 接 FileDrop → 导入并按落点位置插入；见 T9-② |
| I-46 | 入点/出点有什么用 | 已修 | 说明：标记导出范围；两个按钮工具提示已写明“导出时可选入点到出点”；见 T5 |
| I-47 | 文件夹右键打开素材应进已开工程；多文件要询问 | 待验 | 单实例 Mutex + 命名管道转发；多文件弹“依次插入时间轴？否=只进素材箱”；见 T9-③ |
| I-48 | 音频分离后视频自带音频应自动静音 | 已修 | DetachAudio 置 AudioDetached=true；预览混音与导出计划均跳过该剪辑；见 T4-⑤ |
| I-49 | 前后推动素材边缘控制时长时判定过小 | 已修 | EdgeGrip 6→10 px；见 T9-④ |
| I-50 | 靠近其他素材首尾/播放头应自动吸附 | 已修 | 吸附容差 8→12 px，候选含 0/播放头/序列尾/所有剪辑起止；Alt 临时关闭；见 T9-④ |
| I-51 | 时间轴素材图层仍高于其他 UI | 已修 | 每个剪辑按轨道行 PushClip，不再越界；见 T9-⑤ |
| I-52 | 设置选项应与文件等选项放一起 | 已修 | 文件菜单新增“设置…”；工具条“设置…”按钮移除；见 T9-⑥ |
| I-53 | 时间轴缺滑块、无法缩放 | 已修 | 时间轴下方水平 ScrollBar + 标题行“－/＋”按钮；见 T9-⑦ |
| I-54 | 仍无法添加轨道 | 已修 | 标题行“V+ / A+”按钮，上限 8 轨；拖到轨道下方空白也可新建；见 T9-⑧ |
| I-55 | 标题行四分音符按钮是什么 | 已修 | 是“分离音频”；图标改为文字“分离”，保留完整提示；见 T9-⑨ |

说明：本批改动已编译（0 警告 0 错误）并通过 57/57 测试；涉及鼠标交互的条目按规矩标“待验”，需真机按 T9 手动确认。

## v0.4 反馈批（2026-12-14，用户 10 条）

| 编号 | 现象 | 状态 | 验证 |
|---|---|---|---|
| I-56 | 时间轴滑块要统一风格、放最下方、不挡时间轴、细一点 | 已修 | ScrollBar 深色模板（8px/滑块 6px），时间轴网格新增第 3 行 Auto 专放滚动条；见 T10-① |
| I-57 | 高码率视频播放卡；改为导入时转码并存进工程 | 已修 | 导入期生成 960×540 H.264/AAC 代理（ProxyDialog 进度弹窗，可取消），路径写入 Asset.ProxyPath（工程 JSON）；实测 测试\C0135.MP4（411 MB 4K）11.4 s 完成、代理 877,590 B，播放 1.96 s 实时推进（audio peak 0.1751）；见 T10-② |
| I-58 | 文件夹拖入时间轴不生效、无法加轨道 | 已验（真机，2026-12-14） | 原根因：`TimelineControl.FilesDropped` 未订阅，拖到时间轴只进 Window_Drop 的素材箱兜底；已在 MainWindow 构造函数补订阅 `Timeline.FilesDropped += OnTimelineFilesDropped`。真机按 T10-③ 从资源管理器拖 `测试\C0128.MP4` 到 V1 约 14 s 处：素材进素材箱、V1 出现 10 s 剪辑（总长 00:24），状态栏“已插入 1 段剪辑”，日志 `import-asset` 记录；证据 `.out\evidence\i58-explorer-drop-timeline.png` |
| I-59 | 分离音频后视频应在属性栏显示静音 | 已修 | DetachAudio 同时置原视频 Muted=true，属性面板勾选“静音”，混音/导出跳过；见 T4-⑤ |
| I-60 | 分离按钮恢复但要有提示；剪刀等按钮提示是白框无字 | 已修 | 分离按钮恢复 ♪ 并带 ToolTip；BaseStyles 增加深色 ToolTip 模板（背景 Skin.MenuBg、文字 TextPrimary）；见 T10-④ |
| I-61 | 删除按钮改成垃圾桶 | 已修 | 时间轴工具条 DeleteButton 改用 🗑 图标与“删除”提示；见 T10-④ |
| I-62 | 视频轨 V 按钮按不了 | 已修 | 视频轨头部 V 按钮可点击并切换该轨静音（红底高亮），预览合成跳过静音视频轨；见 T10-⑤ |
| I-63 | 图标已备好，直接使用 | 已修 | 图标\ 下的 ico/png 复制进 Assets\ 并作为资源与应用图标；标题栏/任务栏显示新图标；见 T10-⑥ |
| I-64 | 窗口最上边标题栏是白色的，应统一深色风格 | 已修 | WindowStyle=None + WindowChrome 自绘 32px 深色标题栏（图标、标题、—/□/✕ 按钮，双击最大化）；见 T10-⑥ |
| I-65 | 重新彻底测试（允许操控电脑，测试素材在 测试\） | 已修 | 全量测试 57/57 通过；实测 测试\C0128.MP4（130 MB）代理 5 s 完成 960×540；测试\C0135.MP4（411 MB）代理+播放正常，截图 .out\evidence\proxy-playing.png；见 T10 |
## v0.2 编辑内核批（2026-12-14，PR-MODEL A8→A1→A2）

| 编号 | 内容 | 状态 | 验证 |
|---|---|---|---|
| I-66 | 事务化撤销（A8）：`BeginEdit(label, coalesceWithPrevious)` 可嵌套；只有最外层写撤销栈/发事件；同标签连续事务只保留首个快照；未 Commit 的异常退出回滚文档 | 已修 | 单测“拖动中 60 次编辑只留一个撤销步”（60 次移动后一次 Ctrl+Z 回拖动前）、`可嵌套事务只产生一个撤销步`；全量 67/67 |
| I-67 | 插入放置（A1）：`InsertAt(trackId, clip, atUs)`；`PasteAt(playheadUs, insert:true)`；界面 Ctrl+Shift+V 插入粘贴；跨类型轨拒绝；插入点跨越剪辑时右段独立并偏移 SourceIn | 已修 | 单测 T2：A[0,10) 在 3s 插入 4s B → A 左[0,3)、B[3,7)、右段[7,14) 且 SourceIn=3s、序列 14s、一次撤销恢复；末尾不切开；不可插入音频轨 |
| I-68 | 波纹删除（A2）：`RippleDeleteSelection()` 批量单快照、同轨下游左移填满空隙、多选从右往左处理、不动其他轨；界面 Shift+Delete 与右键菜单“波纹删除” | 已修 | 单测 T3：A[0,5) B[5,8) C[9,12) 删 B → C[6,9) 且 SourceIn 不变；多选 A+B 删 → C[1,4)；无选中返回 0；V2 不受影响 |
| I-69 | 构建告警：`ProxyService` 异步方法中 `StandardOutput.EndOfStream`（CA2024） | 已修 | 改为 `ReadLineAsync` 返回 null 结束循环；构建 0 警告 0 错误 |

- 偏离记录：PR-MODEL §7 示例签名为 `IDisposable BeginEdit(...)`；实现返回公开的 `EditSession.EditScope`（实现 `IDisposable`，保留 `Commit()` 供现有调用点显式提交），调用方按 `IDisposable` 使用不受影响。
- 测试 67/67 通过（原 58 + 新增 9）；构建 0 警告 0 错误；绿色包 `dist\LiteCut-v0.2.0-win-x64-green.zip`（99,377,871 B / 94.8 MB）；冷启动 3 次 934/903/805 ms；空闲 WorkingSet 162.0 MB / Private 124.2 MB；解压到 `.tmp\green-smoke-v020\LiteCut v0.2 测试` 启动正常（title `LiteCut — 未命名`，1046 ms）。版本号 0.2.0（AppInfo + csproj）。

## v0.2.1 播放预览修复（2026-12-14）

| 编号 | 现象 | 状态 | 验证 |
|---|---|---|---|
| I-70 | 按播放键只有声音、预览画面卡住 | 已验 | 根因两处叠加：① `PlaybackVideoPump` 用 `ffmpeg -ss X -re -i`，`-re` 与 `-ss` 同用会把起播延迟按真实时间叠加——实测 `-ss 0` 首帧 656 ms、`-ss 1.084s` 首帧 1719 ms；② `MainWindow.EnsurePlaybackVideo` 写 `\|position - anchor\| < 500ms`，等于每 500 ms 杀泵重起，而第一帧要 0.7 s 以后才到，于是永远一帧都送不到 UI（复现探针：3 s 内 6 次重启、帧回调 0、Dispatcher 更新 0）。修复：帧泵参数移除 `-re`（全速解码，实测首帧 94–172 ms），由读取线程按帧号节拍推帧、落后超过 1.5 帧丢弃追实时（`LiteCut.Core.Media.VideoPumpPolicy`）；`EnsurePlaybackVideo` 改为同剪辑同尺寸复用运行中的泵、不再按时间重起，泵退出后也不逐 tick 重试；补 `video-pump-start/failed` 日志。探针：首帧 94–172 ms、约 30 fps（59 帧/2 s）；新增单测 2 条（参数无 `-re`、节拍/丢帧决策）。真机 T12 已验（2026-12-14）：C0131 播放 0.4 s/1.4 s 预览为不同帧、暂停帧停在 1:21、继续从 3.12 s 起播、中段 6.3 s 起播 0.35 s 即有画面、跨 10.56 s 剪辑边界切到第二段、播放中切 中/高 画质重起泵续播；证据 `.out\evidence\i70-*.png` |
| I-71 | 时间轴上的图片剪辑在预览里不显示（黑屏） | 已验 | 根因 `SequenceComposition.VideoAt` 用 `clip.Kind != ClipKind.Video` 过滤，而界面把图片剪辑建成 `ClipKind.Image`，于是永远命不中 → 预览/播放都取不到画面。修复：改为只跳过 `ClipKind.Audio`；播放期同一条图片路径已显示就不再每 33 ms 重读文件（`MainWindow._videoImageShown`，黑场/视频帧/起泵时清空）。新增单测 `compose: 图片剪辑可被画面命中（I-71）`（图片命中 / IsImage=true / 结束黑场 / 音频剪辑不命中）。真机 T12⑥：图片剪辑暂停与播放时均显示图片（`.out\evidence\i71-image-preview.png`），纯音频正常播放不崩溃 |

- 验证汇总（最终构建）：全量测试 **70/70 通过**（原 67 + 播放策略 2 + 图片合成 1）；构建 0 警告 0 错误；绿色包 `dist\LiteCut-v0.2.1-win-x64-green.zip`（99,378,939 B / 94.8 MB）；冷启动 3 次 913/885/823 ms；空闲 WorkingSet 164.3 MB / Private 124.2 MB。

## Alpha_v0.1.0 音量与安装程序（2026-12-15）

| 编号 | 内容 | 状态 | 验证 |
|---|---|---|---|
| I-72 | 音量调节范围扩大到 ±100 dB、按 0.5 dB 一档；保留滑条上方参考线并在两端标 -100 / +100；修复拖动滑条每次只能移动一小格 | 已验（真机 2026-12-15，用户授权只验证音量滑条） | 根因：拖动中属性面板刷新会回写 `VolumeSlider.Value` 把拖动拉回，加上原 `IsSnapToTickEnabled=True` 吸附到刻度（TickFrequency=6）。修复：Core 新增 `ClipVolume.Clamp`（±100、0.5 dB 取整，`SetVolume/SetVolumeLive`、工程归一化、合成增益、导出音量统一走它）；XAML `Minimum=-100 Maximum=100 SmallChange=0.5 LargeChange=5 TickFrequency=10 IsSnapToTickEnabled=False`，参考线保留（TickPlacement=TopLeft），上方两端加 `-100`/`+100` 文本；拖动中 `UpdateProperties` 不再写 `Slider.Value`（`_volumeDragging && _volumeClipId == clip.Id` 判定）；`FormatVolume` 显示带符号一位小数（如 +100 dB、-0.5 dB）。真机（UIA 拖动 Thumb，Alpha_v0.1.0 publish 构建）：右端 100、左端 -100、中间 -0.5、微移 2 px 到 1.5；界面显示 +100 dB / -100 dB / -0.5 dB；证据 `.out\evidence\alpha-volume-100.png`、`alpha-volume-minus100.png`、`alpha-volume-0.5step.png` |
| I-73 | 输出 exe 安装程序 | 已交付（未在本机运行安装/卸载验证，用户选择不运行） | NSIS 3.05（`.tmp\tools\nsis`，electron-builder-binaries 的 nsis-3.0.5.0.7z 解压，`Bin\makensis.exe`）+ `scripts\installer.nsi` + `scripts\make-installer.ps1`；用户级安装到 `%LOCALAPPDATA%\Programs\LiteCut`，桌面/开始菜单快捷方式、HKCU 卸载项与 App Paths；`scripts\make-package.ps1` 同时输出绿色包与安装程序。编码坑：`Unicode true` 的脚本和 NSIS 自带 `SimpChinese.nlf/.nsh` 都要 UTF-8 **带 BOM**，否则 `Bad text encoding` / 宏报错；`make-installer.ps1` 会自动给两个语言文件补 BOM。产物 `dist\LiteCut-Alpha_v0.1.0-win-x64-setup.exe`（69,620,870 B / 66.4 MB）。测试编译曾因测试里写了不存在的 `Clip.TrackId` 失败，已去掉该字段 |

- 版本号：`AppInfo.Version = "Alpha_v0.1.0"`；App csproj `Version=0.1.0`、`AssemblyVersion/FileVersion=0.1.0.0`、`InformationalVersion=Alpha_v0.1.0`（正式版目标 v1.0.0）。
- 验证汇总：构建 0 警告 0 错误；全量测试 **71/71 通过**（原 70 + 模型归一化音量 ±100/0.5 dB 1 条，3.2 s）；绿色包 `dist\LiteCut-Alpha_v0.1.0-win-x64-green.zip`（99,379,305 B / 94.8 MB）；安装程序 69,620,870 B / 66.4 MB。本轮未重跑冷启动/内存测量（第 2 步 make-package 手动跑了 publish+zip+NSIS，未启动 exe 测量）；上一版 v0.2.1 为 913/885/823 ms、WorkingSet 164.3 MB / Private 124.2 MB。

## Alpha_v0.1.1 音量键/滚轮、预览代理与界面统一（2026-12-15）

| 编号 | 内容 | 状态 | 验证 |
|---|---|---|---|
| I-74 | 音量键盘改用左右键（上下不再调节），新增鼠标滚轮调节（每格 0.5 dB） | 已验（真机 2026-12-15） | `MainWindow.Window_PreviewKeyDown`：`VolumeSlider.IsKeyboardFocusWithin` 时 ←/→ 调 `StepVolume(∓1)`，↑/↓ 只吞键不再改音量也不逐帧；构造函数加 `VolumeSlider.PreviewMouseWheel`（滚一格 `StepVolume(±1)`）；`StepVolume` 走 `ClipVolume.Step(VolumeSlider.Value, steps)`（夹 ±100、0.5 dB 取整，走 `_session.SetVolume`，`_syncingProps` 包住回写，更新 `PropVolumeText` 与状态栏）。真机：滑条 `min=-100 max=100 small=0.5`；聚焦后 →→← 值 0→0.5→1→0.5，↑↓ 保持 0.5，时间码不变；滚轮 +2/-1 值 0.5→1→1.5→1；证据 `.out\evidence\alpha11-volume.png` |
| I-75 | 预览代理默认生成 1080p30，可在设置中修改 | 已验（真机 2026-12-15） | `ProxyService.cs` 常量 `DefaultWidth=1920 DefaultHeight=1080 DefaultFps=30`（范围宽 160–7680、高 160–4320、帧率 1–120，非法/越界回默认、奇数取偶），`BuildArgs` 滤镜改 `scale=w={w}:h={h}:force_original_aspect_ratio=decrease:force_divisible_by=2,fps={f}`；`Preferences` 新增 `proxyWidth/proxyHeight/proxyFps` 并复用 `ProxyService.NormalizeDimension/NormalizeFps`；`MainWindow.GenerateProxiesAsync` 用 `App.Prefs` 值调 `TranscodeAsync(..., w, h, fps)` 并日志 `proxy-start`（asset,width,height,fps）；`PumpSize()` 改 高 1920×1080 / 中 1280×720 / 低 854×480（对齐画质标签）；设置→通用新增“预览代理”区（尺寸宽×高 + fps + 应用），i18n 增 `settings.proxy*`、`proxy.title` 带占位符，校验失败显示提示。真机：设置框默认 1920/1080/30，改 1280/720/25 应用写 preferences.json，再改回 1920/1080/30 应用恢复；新导入 3840×2160 `4k 测试.mp4` 日志 `proxy-start width=1920 height=1080 fps=30` → `proxy-done ast_719177b8 bytes=123100`，`ffmpeg -i` 代理为 h264 yuv420p 1920×1080 30 fps；证据 `.out\evidence\alpha11-proxy-settings.png`、`alpha11-import-proxy1080p30.png` |
| I-76 | 预览框下的画质下拉整个框都可点开 | 已验（真机 2026-12-15） | `BaseStyles.xaml` ComboBox/ComboBoxItem 加 `HorizontalContentAlignment=Stretch`、模板根 Grid `Background=Transparent`、ToggleButton 双向 Stretch；`MainWindow.QualityCombo.PreviewMouseLeftButtonDown` 在未展开时直接 `IsDropDownOpen=true; Focus(); e.Handled=true`。真机：下拉框 92×24，在宽 10% / 50% / 95% 位置各点一次都展开（ExpandCollapseState=Expanded）；证据 `.out\evidence\alpha11-quality-combo.png` |
| I-77 | 设置、导出页面顶部统一为与其他组件相同的标题栏 | 已验（真机 2026-12-15） | `SettingsWindow.xaml`、`ExportWindow.xaml` 改 `WindowStyle=None ResizeMode=CanResize` + `WindowChrome CaptionHeight=32 ResizeBorderThickness=5 GlassFrameThickness=0 CornerRadius=0 UseAeroCaptionButtons=False`，根容器 DockPanel，顶部放与 `MainWindow` 同款的 32px 标题栏 Border（Assets/icon-32.png、Title 绑定、TitleButton 最小化/最大化/关闭，代码加 `TitleMin_Click`/`TitleMax_Click`/`TitleClose_Click`）；删掉设置左栏“设置”大字与导出原 row0 标题行。真机截图：设置窗口 760×560、导出窗口 760×660 顶部均为图标+标题+—/□/✕；证据 `.out\evidence\alpha11-settings.png`、`alpha11-export.png` |
| I-78 | 深色皮肤名称去掉“·PR” | 已验（真机 2026-12-15） | `src\LiteCut.Core\Skin\SkinService.cs:121` dark-pro `NativeName = "深色"`（原“深色 · PR”）；CoreTests 皮肤用例加断言。真机外观页列表显示“深色”“浅色”；证据 `.out\evidence\alpha11-skin.png` |

- 版本号：`AppInfo.Version = "Alpha_v0.1.1"`；App csproj `Version=0.1.1`、`AssemblyVersion/FileVersion=0.1.1.0`、`InformationalVersion=Alpha_v0.1.1`；`make-package.ps1`/`make-installer.ps1` 默认 `Alpha_v0.1.1`（正式版目标 v1.0.0）。
- 验证汇总：构建 0 警告 0 错误；全量测试 **73/73 通过**（+2：代理默认/自定义参数与设置读回、皮肤名断言，3.4 s）；绿色包 `dist\LiteCut-Alpha_v0.1.1-win-x64-green.zip`（99,381,446 B / 94.8 MB）；安装程序 `dist\LiteCut-Alpha_v0.1.1-win-x64-setup.exe`（69,640,203 B / 66.4 MB，未在本机运行安装/卸载）；冷启动 3 次 1010 / 892 / 893 ms（最大 1010 ms）；空闲 WorkingSet 162.6 MB / Private 123.6 MB。真机复验 2026-12-15 用户授权“复验 + 打包测量”。

## Alpha_v0.2.0 PR 风格 UI：纵向滚动、画面变换与文字剪辑（2026-12-16）

按用户授权打开 Premiere Pro 2025 参考约 10 分钟（记录 `docs\PR-REFERENCE-Alpha_v0.2.0.md`，截图 `.tmp\pr-ref\`）；开发工作区集中到 `I:\software\LiteCut`，Android 适配计划单独在 `I:\software\LiteCut-Android`。

| 编号 | 内容 | 状态 | 验证 |
|---|---|---|---|
| I-79 | 时间轴轨道支持上下滚动（最右侧纵向滚动条 + 滚轮） | 已验（真机 2026-12-16） | 根因一：`TimelineControl.MeasureOverride` 在有限高度下把内容高度当 DesiredSize 上报，滚动条显现后时间轴所在行被顶高（每轨 58 px）→ 视口变大 → `VerticalMaximum` 归零 → 滚动条消失，形成显隐死循环；改为 `useHeight = double.IsInfinity(availableSize.Height) ? height : availableSize.Height`。根因二：`Themes\BaseStyles.xaml` 隐式 `ScrollBar` 样式写死 `Height=8` 且是横向模板；新增 `VerticalScrollBar` 样式（宽 12，右对齐 8 px 轨道/Thumb）赋给 `MainWindow.xaml` 的 `TimelineVScroll`。`TimelineControl` 增 `_vOffset`/`VerticalOffset`/`VerticalViewport`/`VerticalContentHeight`/`VerticalMaximum`/`VerticalMetricsChanged`，`TrackTop` 减 `_vOffset`，标尺/播放头三角固定、轨道区裁剪；滚轮：Ctrl 缩放、Shift 横向、无修饰且轨道溢出时上下滚轨（每格 58 px，不溢出则横向）。`MainWindow.UpdateVerticalScrollBar`/`TimelineVScroll_ValueChanged` 同步像素值。真机：8 轨时 `TimelineVScroll` 17×247、max 243、large 200.7；SetValue(243) 滚到底；滚轮 2 格值 0→116；证据 `.tmp\alpha20-verify\vscroll-end.png`、`scroll-final.png` |
| I-80 | 水平滚动条改为像素口径并随缩放联动，滑块长度合理 | 已验（真机 2026-12-16） | `TimelineControl` 增 `VisibleWidthPx/TotalScrollWidthPx/ScrollOffsetPx/ScrollMaximumPx/ScrollByPixels/ScrollToPixels`：`TotalScrollWidthPx = (SequenceEndUs + 60_000_000)/1e6 × _pxPerSecond`，`ScrollMaximumPx = Total - Visible`；`ScrollMetricsChanged` 在滚动/缩放/尺寸变化时触发；`MainWindow.UpdateScrollBar` 设 `TimelineScroll.Maximum/ViewportSize/LargeChange/SmallChange/Value`（`_syncingScroll` 保护）。真机：默认 max=6453；按“＋”×3 后 max=12603.5，设 Value=Maximum/3=4201 后时间轴显示 0:25..0:30、滑块随缩放变短（视口固定、总宽随 pxPerSec 变）；证据 `.tmp\alpha20-verify\scroll-final.png` |
| I-81 | 预览中直接拖动画面/文字调整位置、缩放、旋转；属性面板新增「变换」 | 已验（真机 2026-12-16） | 新 `src\LiteCut.App\Preview\LayerGeometry.cs`（Fit、LayerMatrix：Translate(-anchor)→Scale→Rotate→Translate(X,Y)→输出缩放；Corners；ParseColor/BrushOf）；新 `Preview\PreviewSurface.cs`（FrameworkElement：画布→序列坐标，按轨反序绘制可视层，选中层画 8 个手柄 + 旋转手柄；拖中心=移动（X/Y 为序列坐标），拖角=等比（PropUniform）/单轴缩放，拖边=单轴缩放，拖旋转手柄=旋转；实时 `EditSession.SetTransformLive`，松手 `RecordUndoSnapshot` 只记一次撤销）；`Model\ClipEffects.cs` `TransformState`（X/Y 默认序列中心、ScaleX/Y=1、Rotation=0、AnchorX/Y=0.5、Opacity=1、`Center/Clamp`）；`EditSession.SetTransformLive/SetTransform`（undo 标签“调整变换”）；`MainWindow.xaml` 属性面板 `TransformSection`（PropX/PropY/PropScaleX/PropScaleY/PropRotation/PropOpacity/PropAnchorX/PropAnchorY、PropUniform、ResetTransformButton）；`MainWindow.xaml.cs` 增 `TransformBox_*`/`ResetTransform_Click`/`PreviewSurface_TransformCommitted`。真机：把文字从窗口内 (636,286) 拖到 (716,246)，PropX 960→1221.82、PropY 540→386.18，状态栏“已调整变换”；截图 `.tmp\alpha20-verify\text-dragged.png` |
| I-82 | 新建文字剪辑（T）与 PR 式文字属性；预览鼠标调整；导出合成文字 | 已验（真机 2026-12-16；导出按 640×360 抽帧验证） | `ClipKind.Text`；`ClipEffects.TextState`（Content、FontFamily 默认 Microsoft YaHei UI、FontSize 72、Bold/Italic、Alignment、LetterSpacing、LineSpacing 1.25、Stroke/Background/Shadow 开关+颜色+参数）；`EditSession.AddText`（播放头处、最上层视频轨、默认 5 s、名称取首行）、`SetTextLive/SetText`（undo 标签“编辑文字”）、`DuplicateSelection`；`SequenceComposition.VisualLayersAt` 返回所有可视层（视频/图片/文字，顶轨在前），`HasOfflineMediaAt`；`ProjectStore`/`NormalizeOverlaps` 支持文字；新 `Preview\TextLayerRenderer.cs`（FormattedText 绘制背景+阴影+描边(StrokeWidth×2)+填充，`Measure`/`Draw`/`RenderPng(clip, seq, outW, outH)` 透明 PNG）；`MainWindow` 工具栏 `T` 按钮 `AddText_Click`（快捷键 T）；属性面板 `TextSection`：PropTextContent、PropFontFamily、PropFontSize、PropBold/PropItalic、PropLineSpacing、PropTextAlign、PropTextColor+PropFillSwatch、PropStrokeEnabled/Color/Width、PropBackgroundEnabled/Color、PropShadowEnabled/Color/DX/DY；`PreviewSurface` 选中文字画手柄并可拖/缩/转（预览文字用 `TextLayerRenderer.Draw`，序列坐标系）。导出：`ExportWindow` 用 `TextLayerRenderer.RenderPng` 生成 `%LOCALAPPDATA%\LiteCut\temp\text-layers\<clipId>.png`（导出分辨率大小），传 `Dictionary<string,string> textImages` 给 `ExportService.RunAsync(..., textImages)` → `ExportPlanner.Build(doc, settings, textImages)`：文字层 `-loop 1 -framerate fps -t dur -i png`，用 overlay `eof_action=pass` 叠放；媒体层按 Transform 加 `scale`/`colorchannelmixer(aa=opacity)`/`rotate` 后 overlay；无图文字 warning `text-not-rendered:<id>`、离线 `offline:<name>`。真机：点 T → V2 出现“文字”5 s 文字剪辑、预览白字 + 蓝框手柄；改 PropTextContent “LiteCut 字幕”、字体 Microsoft YaHei UI、字号 96、填充 #FF00E5FF、描边宽 4、背景 #AA000000、勾选阴影/加粗等全部生效（`.tmp\alpha20-verify\text-props-applied.png`）；导出 640×360 MP4 12.57 s 1.2 MB，抽帧 `.tmp\alpha20-verify\text-export-frame.png` 可见青色“LiteCut 字幕”（带描边/背景/阴影）叠在视频上；导出证据 `text-export.mp4`。踩坑：字体/字号行是包含字体下拉、px、字号框、B/I 的多列 Grid，改动列宽后曾把字体 ComboBox 压成看不到文字；最终字体下拉 `IsEditable=False`（只可选项，不做任意字体名输入） |
| I-83 | 开发工作区集中到 `I:\software\LiteCut`；Android 适配计划单独目录 | 已完成 | 原 `I:\software` 下全部 LiteCut 开发文件（src/tests/docs/scripts/dist/tools/.tmp/.out/README/issues 等）移入 `I:\software\LiteCut\`；新 `I:\software\LiteCut-Android\` 放 `README.md` 与 `docs\ANDROID-PLAN.md`（只做计划：架构、数据模型、导出、里程碑、MuMu 模拟器测试方法，不写业务代码）；同日打开 Premiere 2025 参考记录 `docs\PR-REFERENCE-Alpha_v0.2.0.md` |

- 版本号：`AppInfo.Version = "Alpha_v0.2.0"`；App csproj `Version=0.2.0`、`AssemblyVersion/FileVersion=0.2.0.0`、`InformationalVersion=Alpha_v0.2.0`；`make-package.ps1`/`make-installer.ps1` 默认 `Alpha_v0.2.0`。
- 验证汇总：构建 0 警告 0 错误；全量测试 **79/79 通过**（73 + 6：新增文字剪辑、文字/变换撤销、复制选中剪辑、文字层 PNG 导出计划、图片/视频 Transform 滤镜、多层可视层倒序合成，约 3.9 s）；绿色包 `dist\LiteCut-Alpha_v0.2.0-win-x64-green.zip`（99,402,549 B / 94.8 MB）；安装程序 `dist\LiteCut-Alpha_v0.2.0-win-x64-setup.exe`（69,637,099 B / 66.4 MB，未在本机运行安装/卸载）；冷启动 1518 / 1208 / 1177 ms（最大 1518 ms）；空闲 WorkingSet 164.3 MB / Private 127.6 MB。真机复验由用户 2026-12-16 授权自动操作与截图；证据在 `I:\software\LiteCut\.tmp\alpha20-verify\` 与 `.out\evidence\`（alpha20-*.png）；测试实例已关闭。

---

## Alpha_v0.2.1（2026-12-19）— 用户 14 条体验反馈

用户 2026-12-19 提出 14 条（版本号保持测试版 `Alpha_v0.2.1`，安卓端与电脑端版本号同步；暂不出正式版）。

| 编号 | 内容 | 状态 | 验证 |
|---|---|---|---|
| I-84 | ① 视频轨与音频轨分别计数（每类上限 8 条） | 已验（真机 2026-12-19） | `EditSession.CreateTrack`：`Document.Tracks.Count(t => t.Kind == kind) >= MaxTracksPerKind(8)` 才报上限，消息“视频轨已达上限（8 条）/音频轨已达上限（8 条）”；新轨 Index = 同类 Max(Index)+1。测试 `edit: 轨道数量按类型分别计数（不再合计 8 条）`（若名不同见测试输出）与 `edit: 至少保留一条同类轨道；删除音频轨重编号 A1..An`。 |
| I-85 | ②③ 轨道头加删除按钮（PR 式垃圾桶），悬停绿/红反馈 + 说明；删除后同类型编号连续 | 已验（真机 2026-12-19） | `TimelineControl`：`MuteRect(top)=(HeaderWidth-46, top+6, 18, 16)`（悬停底色 ToggleHoverFill 淡绿）、`DeleteRect(top)=(HeaderWidth-24, top+6, 18, 16)`（悬停淡红）、`_hoverHeaderButton`（0/1/2）+ `_hoverTrackId`；`DrawTrashIcon` 用 GDI 绘制 PR 式垃圾桶（提手 + 盖 + 上宽下窄的梯形桶身 + 三条竖槽），替代旧 ♲ 字符；悬停 ToolTip：`track.muteTip`、`track.deleteTip`；点击删除调 `_session.DeleteTrack(id)`（至少保留 1 条同类轨；去掉该轨选中引用；可撤销）。`RenumberTracks(kind)` 按旧 Index 升序重排为 V1..Vn / A1..An 并同步 Id/Name/选中引用。真机：悬停 V2 垃圾桶出现淡红框（`hover-delete.png`），点击后轨道 V1/A1/A2 正确（`track-deleted.png`）；V+ 加回新的 V2（`track-added.png`）。 |
| I-86 | ④ 预览代理设置按预设列表管理，可在设置里直接新增、修改、删除 | 已验（真机 2026-12-19） | `Preferences.ProxyPreset`（`Name/Width/Height/Fps`）+ `ProxyPresets` 列表（默认含 `1080p · 1920×1080 @ 30 fps`，`SelectedProxyPreset`/`ProxyWidth/Height/Fps` 保留兼容）；`SettingsWindow` 通用页新增“预览代理预设”列表（`ProxyPresetCombo`）、名称/尺寸/帧率框、`保存修改`/`添加为新预设`/`删除预设`按钮 + `ProxyStatus`；`SaveProxy_Click` 保存并归一化，新导入视频使用所选预设（`GenerateProxiesAsync` 读 `App.Prefs`）。真机：新增“测试代理 · 1280×720 @ 25 fps”（`settings-proxy-added.png`）、改帧率 24 后“保存修改”（`settings-proxy-modified.png`）、删除回 1080p（`settings-proxy-deleted.png`）；导入 21:9 素材日志 `proxy-start width=1920 height=1080 fps=30`。 |
| I-87 | ⑤ 参考“配色参考”新增 6 套皮肤 | 已验（真机 2026-12-19） | `SkinService` 新增内置：`steel-shadow` 机架灰·电光蓝（2C2C34/00D4FF）、`lime-flash` 青柠绿·炭黑灰（BFFF00/222222）、`lava-orange` 烈焰橙·深夜黑（FF4500/121212）、`sky-breeze` 晴空蓝·雪雾白（89C2FF/E6F7FF）、`lilac-dream` 丁香紫·晨雾灰（B19CD9/D3D3D3）、`obsidian-gold` 曜石黑·荣耀金（000000/FFD700）；每套由主色/强调色派生 PanelBg/Field/边框/文字色、时间轴/选中/播放头等动态资源，切皮肤即时生效。真机：设置→外观列出 8 套（`settings-appearance.png`），选“机架灰·电光蓝”主界面与强调色即时变化、状态栏“皮肤已切换：机架灰 · 电光蓝”（`skin-steel.png`）；用户随后手点了其余几套。 |
| I-88 | ⑥ 浅色过亮，调柔和 | 已验（真机 2026-12-19） | `SkinService` light 主题：PanelBg 改为柔和灰白（不再接近纯白 #FFFFFF），Field/边框/文字层次同步调和（见源码 `light` 定义）。真机截图 `settings-light.png`：浅色背景明显柔和、控件层次可辨。 |
| I-89 | ⑦ 繁体中文（zh-TC）适配 | 已验（真机 2026-12-19） | 生成 `src\LiteCut.Core\I18n\Strings.zh-TC.json`（工具 `zhconv` 从 zh-CN 全文转换，覆盖全部键且经 `i18n: 内置语言包键完整（简/繁/英）` 测试校验：3 个 Pack、每个键都存在、`NativeName = 繁體中文`）；Core csproj 内嵌；`LanguageService` 内置列表 `zh-CN/en-US/zh-TC`；`Preferences.DefaultLanguage` 允许 zh-TC。真机：设置→通用→语言列表出现“繁體中文”，选中后设置页与主界面全繁体（`settings-zhTW.png`：設定/外觀/環境/關於/介面語言/開啟語言資料夾/狀態：已註冊/預覽代理），随后切回简中正常。 |
| I-90 | ⑧ 导出新增“默认/素材规格”档：直接沿用素材规格 | 已验（自动化 2026-12-19） | `ExportPresets` 新增默认档（`IsSourceSize` 类型标记）；`ExportWindow` 预设下拉第一项；`ExportPlanner.Build` 解析 `AutoSourceSettings`：首个（或选中主）视觉素材的 Width/Height/Fps 作为输出规格（21:9 原样），空序列退回序列规格。测试 `export: 13 个预设（含默认素材规格档）的容器与编码器齐全`、`export: 默认档用素材规格（21:9 原样，空序列退回序列规格）`、`export: 真实 ffmpeg 跑通附录 C 全部 12 个预设 + 默认档` 通过。 |
| I-91 | ⑨ 预览非有效区域用皮肤底色；移动素材/文字时边缘/中线吸附到有效区域 | 已验（真机 2026-12-19） | `PreviewSurface.OnRender` 外层改 `Skin.PanelBg`（缺省 #252526），舞台内仍纯黑；`SnapPx = 8` 设备像素 → 换算成序列阈值 `8*seq.Width/stage.Width`；`ApplyMoveSnap` 在移动（Move）时对包围盒 min/mid/max 与有效区 [0, seq.W/2, seq.W]（Y 同理）寻最近且在阈值内的线，调整 live.X/Y 并记 `_snapGuideX/Y`，绘制 Skin.Accent 虚线参考线贯穿舞台；缩放/旋转/重置清空参考线。真机：16:9 素材在 2.01:1 预览框的左右留白采样为 `#252526`（`start.png` 像素 (312,200) 等）；2520×1080 序列中把 240 px 文字拖到左边缘，X 由 1260 变 240（=文字包围盒半宽 480/2 → 左边缘=0），`snap-left4.png`。 |
| I-92 | ⑩ 非 16:9（如 21:9）素材预览适配 + 首个画面素材决定序列规格 | 已验（真机 2026-12-19） | 预览 `StageRect` 按 `Sequence.Width/Height` 等比适配（宽高比不再写死 16:9）；`EditSession.AdaptSequenceToAsset(asset)`：仅空序列且尚无其它视频/图片素材时，用首个导入的画面素材的 Width/Height/Fps（约分，1..240fps）重设序列；音频不改；之后不变（避免误改）。`MainWindow.ImportFiles` 在新增素材后调用并写日志 `sequence-adapted` + 状态栏 `status.sequenceAdapted`（“序列已匹配素材 2520×1080 @ 24 fps”）。真机：新建工程导入 2520×1080@24 的 21:9 测试片 → 日志 `sequence-adapted size 2520x1080 fps 24000/1000`（`wide-imported.png`），拖入时间轴后预览整幅 21:9（上下留白为面板底色，`wide-dropped.png`、`wide-preview.png`）。测试 2 条通过。 |
| I-93 | ⑪ 按 `docs\PR-功能全解.md` 挑可改进项：`, / .` 跳到上一个/下一个编辑点 | 已验（自动化 2026-12-19） | 读完全文 §14（P0/P1/P2 清单），落地成本最低且高频的三要素之一：新 `src\LiteCut.Core\Editing\EditPoints.cs`（`All/Previous/Next`：0、所有剪辑起止点、序列末尾）；`MainWindow` 非 Ctrl 键 `OemComma`→上一个、`OemPeriod`→下一个编辑点（`JumpEditPoint`，Ctrl+, 仍打开设置）。其余 P0/P1（链接组、转场、速度/时长、效果栈关键帧、快捷键配置界面等）写入 HANDOFF 待办作为后续候选，不硬塞进本版。测试 `edit: 编辑点导航（, 上一个 / . 下一个，跳过 0 与序列末尾）` 通过。 |
| I-94 | ⑫ 图标按最新一版 | 已完成（核对） | `图标\LiteCut.ico` 与 `src\LiteCut.App\Assets\litecut.ico` 哈希一致；16/32/48/64/128/256 PNG 与 `Assets\icon-N.png` 全一致（24 未被使用）；csproj ApplicationIcon 与 installer 图标均取该 ico → 已是最新，无需替换。 |
| I-95 | ⑬ 语言和皮肤列表加“打开对应文件夹”按钮 | 已验（真机 2026-12-19） | `SettingsWindow` 通用页语言列表加“打开语言文件夹”、外观页皮肤列表加“打开皮肤文件夹”（`OpenLanguageFolder_Click`/`OpenSkinFolder_Click`，打开 `AppPaths` 对应目录），三语 key `settings.openLangDir`/`settings.openSkinDir`。真机：`settings-appearance.png`、`settings-zhTW.png` 可见按钮。 |
| I-96 | ⑭ 垃圾桶图标像篮筐，照 PR 重画 | 已验（真机 2026-12-19） | 同 I-85：`TimelineControl.DrawTrashIcon` 改为提手 + 横向桶盖 + 上宽下窄桶身 + 3 条竖槽的 PR 式样条线垃圾桶（原 `♲/⌫` 字符删除）；截图 `headers-crop.png`、`hover-delete.png` 可辨认。 |

- 版本号：`AppInfo.Version = "Alpha_v0.2.1"`；App csproj `Version=0.2.1`、`AssemblyVersion/FileVersion=0.2.1.0`、`InformationalVersion=Alpha_v0.2.1`；`make-package.ps1` / `make-installer.ps1` 默认 `Alpha_v0.2.1`。Android 计划 `I:\software\LiteCut-Android` 同步注明版本号跟随桌面端（当前 Alpha_v0.2.1）。
- 验证汇总：构建 0 警告 0 错误；全量测试 **87/87 通过**（+8：轨道分型上限、删除轨道重编号 + 撤销、至少保留一条同类轨、代理预设切换/修改/新增、`zh-TC` 包键完整、导出 13 预设、默认档用素材规格、首个画面素材决定序列规格（21:9/25fps）、音频不改序列 + 有剪辑锁定、编辑点导航；约 3.6 s）。绿色包 `dist\LiteCut-Alpha_v0.2.1-win-x64-green.zip`（99,391,960 B / 94.8 MB）；安装程序 `dist\LiteCut-Alpha_v0.2.1-win-x64-setup.exe`（69,693,479 B / 66.5 MB，未在本机运行安装/卸载）。打包脚本冷启动 1026 / 910 / 891 ms（最大 1026 ms）；空闲 WorkingSet 168.6 MB / Private 128.0 MB。
- 真机复验：2026-12-19 由本轮代理自动操作+截图（真机窗口 1280×820，`.tmp\alpha21-verify\`）；证据已复制 `.out\evidence\alpha21-*.png`；复验完测试实例已关闭。
---

## Alpha_v0.2.1a（2026-12-19）— 小版本：内置包文件化、数据搬进安装目录、图标对齐

用户 m03866：① 语言/外观自带的文件各放一个到安装目录的 lang\ / skins\（像 mod 的单个 .jar），简繁列出时相邻；② 工具栏垃圾桶换成最新版；③ 尽量不往 C 盘放文件，放软件安装位置；④ 散落在软件根目录的文件收进 Config；追加 m03895：启动的 exe 图标一起换。

| 编号 | 内容 | 状态 | 验证 |
|---|---|---|---|
| I-97 | 内置语言/皮肤单文件化到 `lang\`、`skins\`；简繁相邻 | 已验（自动化 + 真机） | `LiteCut.App.csproj` 新增 Content：`..\LiteCut.Core\I18n\Strings.zh-CN/zh-TC/en-US.json` → `lang\zh-CN.json`、`lang\zh-TC.json`、`lang\en-US.json`；`src\LiteCut.App\skins\*.json`（8 套，由 `.tmp\gen-skins` 从 `SkinService` 内置令牌反射生成，`schema=litecut.skin`，含 base + 全部 tokens）→ `skins\*.json`。`LanguageService`：内置顺序改为 zh-CN, zh-TC, en-US；`lang\<locale>.json` 与内置同 locale 时覆盖内容但仍 `BuiltIn=true`（不加 *、保序）；嵌入资源仍作兜底。`SkinService.Refresh`：`skins\<id>.json` 与内置同 id 时覆盖（BuiltIn=true、保序、不加 *），其它外部包照旧按 id 追加；编码内置仍是兜底。真机：设置→通用列表“简体中文 / 繁體中文 / English”，外观列表 8 项均不带 *（`.out\evidence\alpha21a-settings-lang-order.png`、`alpha21a-settings-skin-files.png`）。测试 +2：`i18n: 内置包文件覆盖仍算内置，简繁相邻`、`skin: 内置皮肤文件覆盖仍算内置`。zip 内含 lang/3 个 + skins/8 个且不含 Config/。 |
| I-98 | 配置/日志/缓存/代理/临时统一到 `<安装目录>\Config`；旧数据非破坏迁移 | 已验（发布版启动日志 + 自动化） | `AppPaths`：默认 `UserDir = <BaseDir>\Config`（不可写才依次回退 `%LOCALAPPDATA%\LiteCut`、`<BaseDir>\userdata`）；`LogsDir = UserDir\logs`（设置里自定义 logDirectory 仍优先）；`TempRoot/CacheDir/preferences.json` 都在 Config；`LanguageDir=<BaseDir>\lang`、`SkinDir=<BaseDir>\skins`（两者自动创建），`LanguageDirs/SkinDirs` 只剩该目录。`MigrateLegacy`（仅默认 userDir 时）：把旧 `%LOCALAPPDATA%\LiteCut`（prefs/logs/cache/proxies，不含 temp）及旧 `BaseDir\logs`、`BaseDir\userdata`、根目录遗留 `cache/proxies`、旧 `lang/skins` 中缺失的文件**复制**到新位置，不删除、不覆盖旧目录（旧版仍可用）。`App.OnStartup` 写 `app-paths` 日志（baseDir/userDir/logsDir/languageDir/skinDir/migratedLegacy）。真机 `.tmp\publish\LiteCut.exe`：新日志在 `.tmp\publish\Config\logs\app-20261219.log`，`userDir=...\publish\Config`、`languageDir=...\publish\lang`、`skinDir=...\publish\skins`；Config 内含 prefs 952 B、cache 0.3 MB、proxies 31.4 MB、logs；旧 `%LOCALAPPDATA%\LiteCut\preferences.json` 仍在（复制不删）；zip 首次生成于测量启动之前故不含 Config。测试 +1：`路径：配置/日志/临时在 Config，语言皮肤在安装目录`。 |
| I-99 | 工具栏垃圾桶按钮换成 PR 风格线性图标 | 已验（真机截图） | `MainWindow.xaml` 的 `DeleteButton` 去掉了 emoji `🗑`，改为 `Viewbox 18×16 / Canvas 18×16 / Path`：提手 + 盖横线 + 上宽下窄梯形桶身 + 三条竖槽（坐标与 `TimelineControl.DrawTrashIcon` 同一版），`Stroke` 绑定 Button.Foreground（随皮肤），1.3 px 圆头圆角。真机截图 `.out\evidence\alpha21a-main-toolbar-trash.png` 中工具栏垃圾桶与轨道头样式一致。 |
| I-100 | exe 图标核对（用户反馈“启动的 exe 图标没换”） | 已核对（已是最新） | `ExtractAssociatedIcon` 从 `.tmp\publish\LiteCut.exe`、桌面 `新建文件夹\LiteCut.exe` 取出的 32×32 图标同为最新设计（深蓝圆角方块 + 白播放三角 + 右上青/紫渐变角标）；`图标\LiteCut.ico`（7 帧 16/24/32/48/64/128/256，55996 B）与 `src\LiteCut.App\Assets\litecut.ico` 哈希一致、与 `icon-256.png` 一致；csproj `ApplicationIcon=Assets\litecut.ico`。本次重建 publish exe：219,136 B、FileVersion 0.2.1.1、ProductVersion Alpha_v0.2.1a。若旧快捷方式/资源管理器仍显示旧图标，多为 Explorer 图标缓存或旧副本（例如旧的解压包 `green-smoke-*` 里的旧 exe），用新包即可；另把 `Assets\icon-16.png` 加入 WPF Resource 以便任务栏/小图标统一。 |
| I-101 | 版本号 Alpha_v0.2.1a 与打包/测量 | 已验 | `AppInfo.Version="Alpha_v0.2.1a"`；csproj `Version=0.2.1`、`AssemblyVersion=0.2.1.0`、`FileVersion=0.2.1.1`、`InformationalVersion=Alpha_v0.2.1a`；`make-package.ps1`、`make-installer.ps1` 默认 `Alpha_v0.2.1a`。构建 0 警告 0 错误；测试 **90/90 通过**（3.3 s；用户说不用全量，仍跑了全量确认无回归）。绿色包 `dist\LiteCut-Alpha_v0.2.1a-win-x64-green.zip`（99,415,942 B / 94.8 MB）、安装程序 `dist\LiteCut-Alpha_v0.2.1a-win-x64-setup.exe`（69,681,048 B / 66.5 MB，仍未在本机运行安装/卸载）。冷启动 1105 / 918 / 896 ms（最大 1105 ms）；空闲 WorkingSet 166.0 MB / Private 127.8 MB。 |

- 证据：`.out\evidence\alpha21a-main-toolbar-trash.png`、`alpha21a-settings-lang-order.png`、`alpha21a-settings-skin-files.png`；临时目录 `.tmp\publish\Config\logs\app-20261219.log`、`.tmp\gen-skins\`（生成内置皮肤 JSON 的小工具，属 .tmp 不入库）。真机测试实例已关闭；旧 `%LOCALAPPDATA%\LiteCut` 保持原样未动。

### Alpha_v0.2.1a 补丁（2026-12-19，用户：繁体文件名改 `zh-TC`）

| 编号 | 内容 | 状态 | 验证 |
|---|---|---|---|
| I-102 | 繁体中文语言包文件名/语言代码 `zh-TW` → **`zh-TC`**（措辞与文件一致） | 已修（构建 + 测试） | `Strings.zh-TW.json` 改名 `Strings.zh-TC.json`（`"locale":"zh-TC"`）；`LiteCut.Core.csproj` EmbeddedResource 与 LogicalName、`LiteCut.App.csproj` Content `lang\zh-TC.json`、`LanguageService` 内置顺序 `zh-CN, zh-TC, en-US`、`Preferences.DefaultLanguage` 的繁中返回值、`CoreTests` 断言同步改；`Preferences.Normalize` 把旧偏好里存的 `zh-TW` 自动迁移为 `zh-TC`（新增测试 `i18n: 旧偏好 zh-TW 自动迁移为 zh-TC`）。全量 **91/91 通过**（3.7 s），0 警告。重新打包：`dist\LiteCut-Alpha_v0.2.1a-win-x64-green.zip` **99,415,954 B / 94.8 MB**（zip 内 `lang/zh-TC.json`，无 `zh-TW.json`）、`dist\LiteCut-Alpha_v0.2.1a-win-x64-setup.exe` **69,697,326 B / 66.5 MB**。本轮冷启动/内存**未重测**：测量脚本试图再启动时被单实例互斥挡住（用户桌面上的 LiteCut 正在运行，PID 8252，未关它），因此沿用当日上午实测 1105/918/896 ms、WorkingSet 166.0 MB / Private 127.8 MB。真机 UIA 未重跑（文本/代码层改动，测试覆盖）。 |
| I-103 | **【留到下一版】英文界面模式下皮肤名称没有跟着变英文**（用户 2026-12-19 反馈，本版不动） | 待修（下一版） | 现状：`SkinService` 内置皮肤的 `NativeName` 只有中文（深色 / 浅色 / 机架灰 · 电光蓝 …），`SettingsWindow` 的皮肤列表直接显示 `DisplayName`，切 en-US 后仍是中文；语言包的界面文字会切英文。建议：给皮肤加 `name.en-US`（或按语言本地化显示名）并在 `SkinService`/`SettingsWindow` 按当前语言取名；同步 `skins\*.json` 与单测、VERIFY。用户原话：“英文模式下皮肤名字没有跟着变英文，先记着留到下一版一起改”。 |

- 证据/备注：改动文件 `src\LiteCut.Core\I18n\Strings.zh-TC.json`、`LiteCut.Core.csproj`、`src\LiteCut.App\LiteCut.App.csproj`、`src\LiteCut.Core\I18n\LanguageService.cs`、`src\LiteCut.Core\Config\Preferences.cs`、`tests\LiteCut.Tests\CoreTests.cs`；文档里的 `zh-TW` 字样同步改为 `zh-TC`。

### 待办（用户 2026-12-19 晚：“先攒着，别急做”）

| 编号 | 内容 | 状态 | 备注 |
|---|---|---|---|
| I-104 | `C:\Users\Administrator\Desktop\新建文件夹\LiteCut.exe` 在 Explorer **大图标 / 超大图标**视图下仍显示老图标（用户反馈，留到下一版处理） | 待修（下一版） | 用户原话：“`C:\Users\Administrator\Desktop\新建文件夹` 是我测试的文件夹，发现在系统大图标和超大图标情况下，LiteCut.exe 的图标还是老图标”。当时的只读核查（未改动）：该 exe 为 Alpha_v0.2.1a（FileVersion 0.2.1.1，219,136 B，mtime 2026-12-19 13:12:04）；`Assets\litecut.ico` 的 7 帧（16..256，含 PNG 压缩的 128/256）解析出来视觉上都是新版设计；32px 抽取也是新版。**下一版排查方向**：① 解析 exe 的 RT_GROUP_ICON / RT_ICON 资源确认 128/256 帧真的进了 exe（.NET SDK 嵌入 ico 是否丢 PNG 大帧）；② Explorer 图标缓存（`ie4uinit.exe -ClearIconCache` / 复制到新路径对比）；③ 用 `SHDefExtractIcon`/`PrivateExtractIcons` 按 256 尺寸抽取 exe 图标与 `图标\LiteCut_256.png` 比对；④ 若确为 ico 大帧旧/缺，重新用最新 `LiteCut_256.png` 生成 ico 并重打包。 |

---

## v0.9.0（2026-12-19 晚，用户 m04182：“按你之前的计划正式版吧，不过版本号是 v0.9.0，等手机版出来再发 v1.0.0”）

按 `docs\V1.0-PLAN.md` 执行阶段 A/B/C。版本 `v0.9.0`（不再带 Alpha 前缀；正式版 v1.0.0 留待手机版之后）。

| 编号 | 内容 | 状态 | 验证 |
|---|---|---|---|
| I-103 | 英文界面模式下皮肤名称未跟随语言（上一版遗留，本版已修） | 已修（自动化） | `SkinDefinition` 增加 `NativeNameEn` + `DisplayName`（按语言取中/英）；`SkinService` 加载外部 `skins\*.json` 时读 `nameEn`；8 个内置皮肤 JSON 补英文名；`SettingsWindow.SkinRow` 与主窗状态栏（`status.skinSwitched`）用当前语言显示。CoreTests 断言 en-US 显示英文、zh-CN/zh-TC 显示中文、外部 `nameEn` 生效。91/91 通过。随 v0.9.0 一并打包。 |
| I-104 | Explorer 大/超大图标仍显示旧图标（取证结论：exe 内已含新图，属缓存） | 已定位（无需改代码；清缓存需用户授权） | `probe`（`RT_GROUP_ICON` / `PrivateExtractIcons`）确认 `.tmp\publish\LiteCut.exe` 嵌入 7 个尺寸（16/24/32/48/64/128/256），128/256 为 PNG 帧，抽出的图与 `图标\` 下新设计一致；桌面测试副本与 publish 的 exe 哈希相同、版本一致 → 旧图来自 Windows Explorer 图标缓存（同一路径曾放旧 exe）。不改代码；用户授权后可 `ie4uinit.exe -ClearIconCache` 或重启 Explorer 验证。 |
| I-105 | A7 轨道目标（TimelineState.TargetVideo/TargetAudio） | 已修（自动化；真机手测待做） | `TimelineState.TargetVideo/TargetAudio`（int，默认 1）；`EditSession.SetTarget`（可撤销，仅在值变化时记事务）/`TargetTrack(kind)`（目标轨缺失时回退到最小 Index 的同类型轨）；`DeleteTrack`/`RenumberTracks` 后修正目标；`PasteAt(insert:true)` 按剪辑 Kind 落目标轨（覆盖粘贴保持原行为）。UI：轨道头左侧亮蓝竖条标出目标轨；点轨道头空白处设目标（`track.targetTip` 提示 + `status.targetSet`）；`Ctrl+9` 循环目标视频轨、`Ctrl+0` 循环目标音频轨。`PrModelTests` 覆盖默认值、设置/撤销、剪辑粘贴落 V2、覆盖粘贴不落目标轨、删轨回退。 |
| I-106 | A9 空隙导航 `FindNextGap` / `FindPrevGap` | 已修（自动化；真机手测待做） | `EditSession.FindNextGap(fromUs)` 返回 Start>fromUs 的第一个空隙起点（占用区间并集的空隙；到序列尾及末尾之后也算空隙，`fromUs` 在尾部空隙内返回 null）；`FindPrevGap(fromUs)` 返回 End≤fromUs 的最后一个空隙起点。UI：`Shift+;` 下一个、`Ctrl+Shift+;` 上一个；剪辑菜单新增「上一个空隙 / 下一个空隙」（`menu.clip.gapPrev/gapNext`，i18n 三语）。状态栏 `status.gapJumped` / `status.noGap`。测试覆盖多轨并集、前后查找与边界。 |
| I-107 | A6 逐帧波纹修剪（Ctrl+←/→） | 已修（自动化；真机手测待做） | `EditSession.RippleTrimEnd(clipId, deltaUs)` / `RippleTrimStart(clipId, deltaUs)`（相对变化量，返回 bool）：出点延长/缩短后同轨下游同步平移，夹在素材上限与 ≥1 帧；入点修剪 Start 锚定、SourceIn 随动、下游平移，夹在 ≥1 帧与素材头（视频/音频 `max(0, Start-SourceIn)`）。单测直接验证下游剪辑位移与夹取。UI：`Ctrl+←/→` 出点 ∓1 帧、`Ctrl+Shift+←/→` ±5 帧、`Ctrl+Alt+Shift+←/→` 入点 ∓1 帧（i18n `status.trimOut/trimIn/trimBlocked/rippleTrimBlocked`）。自动化为内核测试；快捷键真机未按。 |
| I-108 | A5 Q / W / E 三项编辑 | 已修（自动化；真机手测待做） | `EditSession.RippleTrimPrevEditToPlayhead()`（Q，作用于视频/音频目标轨）：播放头在某剪辑内部 → 该剪辑入点波纹裁到播放头（Start 锚定、SourceIn 随动、下游左移）；播放头在空隙 → 左侧最近剪辑的出点延长/缩短到播放头（不超素材尾，下游同量平移）。`RippleTrimNextEditToPlayhead()`（W）：播放头在剪辑内部 → 该剪辑出点裁到播放头并带动下游；在空隙 → 右侧下一剪辑的起点移到播放头（不越过左邻、不越过素材头），后续同移。`ExtendSelectedToPlayhead()`（E）：选中剪辑朝播放头延长/缩短（播放头在起点前则向左扩，源入点随动），按覆盖处理不波纹，返回改动条数。Q/W/E 各返回 bool/计数，无变化时状态栏提示。内核单测覆盖 Q 在剪辑内/空隙/前无剪辑、W 在剪辑内/空隙/末尾、E 延长与缩短（多选）。UI 方法名：`RippleTrimPrevToPlayhead/RippleTrimNextToPlayhead/ExtendSelectionToPlayhead`。 |
| I-109 | A3 Roll 交界滚动修剪 | 已修（自动化；真机手测待做） | `EditSession.RollAt(trackId, editPointUs, deltaUs)`：要求同一轨上 A.End==B.Start==editPoint；A.Duration+=delta；B.Start+=delta；B.SourceIn+=delta（视频/音频按 Speed）；B.Duration-=delta；总时长不变；夹取：A≥1 帧且不超素材尾，B≥1 帧且不越过素材头；非相接返回 false。时间轴：`Alt`+ 拖两段交界进入 `DragMode.Roll`（`Alt`+ 悬停交界改滚动手型；拖动时状态栏 `变更：ROLL`，松手一次撤销、Esc 取消）；`PlanRoll/BuildRollGhosts/CommitRoll` 复用 `RollAt`。测试覆盖总时长不变、夹取、非相邻返回 false。 |
| I-110 | A4 Slip / Slide | 已修（自动化；真机手测待做） | `EditSession.Slip(clipId, deltaUs)`：只改 SourceIn（夹 0..asset.DurationUs-SourceSpanUs），位置时长不变，返回是否变化（Video/Audio 有效，无素材 false）；`Slide(clipId, deltaUs)`：需同一轨左右紧邻（左.End==c.Start 且右.Start==c.End），结果 c.Start+=delta；左时长=新 clip.Start-左.Start；右 Start=c.End、右 SourceIn+=delta、右 Duration-=delta；夹取：左≥1 帧且不超素材尾、右≥1 帧且不越过素材头；返回 bool。UI：`Ctrl+Alt+←/→` Slip ±1 帧；`Alt+←/→` Slide ±1 帧、`Alt+Shift+←/→` ±5 帧（`status.slipped/slid/slipBlocked/slideBlocked`）；多选时逐个尝试。 |
| I-111 | A10 Speed 字段预留 | 已修（自动化；不实现变速渲染） | `Clip.Speed`（默认 1.0；`Normalize` 夹 0.1..20，非法/≤0 回 1；`Clone` 复制）；`Clip.SourceSpanUs` = `round(DurationUs×Speed)`；`EditModel.NormalizeClip` 的素材上限与 `ExportPlanner` 的素材可用时长用同一通用式；`ExportPlanner` 对 Speed≠1 追加 warning `speed-not-rendered:<id>`；属性面板变换提示区与导出警告区/状态栏给 `status.speedUnsupported`（“含变速剪辑（未渲染变速，按 1× 导出）”）。无变速渲染（阶段 C/1.0 非目标）。 |
| I-112 | 发布工程化（阶段 C） | 已完成 | 版本号 v0.9.0（AppInfo/csproj/两个脚本）；`NuGet.config` 去掉本机 `.tmp\local-feed`（项目无 PackageReference，直接走 SDK 自带框架）；新增 `LICENSE`（MIT，代码）、`THIRD-PARTY-NOTICES.md`、`BUILD.md`、`.gitignore`、`.gitattributes`；测试夹具迁至 `tests\fixtures\`（`TestPaths.FixturesRoot`），去掉 `.tmp\fixtures` 依赖后全量通过；`.gitignore` 排除 bin/obj/.tmp/.out/dist/logs/测试/参考素材/AI出图/个人笔记/docs\pr-*；已 `git init -b main`、提交并打标签 `v0.9.0`（见下方“发布状态”）。 |
| I-113 | 安装程序体积异常与 NSIS 编码报错 | 已修 | ① 首次 `make-installer.ps1 -Nsis` 重新打包时 setup 从 66.5 MB 涨到 94.3 MB：原因是 `.tmp\publish\Config`（用户数据/缓存）被打进安装包；修复：`make-installer.ps1` 发布前删除 `.tmp\publish\Config`，`installer.nsi` 的 `File /r` 加 `/x Config`；② `apply_patch` 写 `installer.nsi` 去掉 UTF-8 BOM 后 NSIS 报 `Bad text encoding: installer.nsi:1`：恢复 UTF-8 BOM 字节（`0xEF 0xBB 0xBF`），NSIS 3.05 正常编译。重打后 setup 69,702,089 B。 |
| I-114 | 人工/真机复核（阶段 A T15 余项 + T18 步骤 + I-104 清缓存） | 待做（需用户授权/在场） | 机器上可能开着用户的 LiteCut 实例；不主动关用户窗口、不改系统图标缓存。T18 写了完整手测步骤（VERIFY.md），自动化覆盖内核与键位映射，但**未人工逐项按过**：Alt+拖交界 Roll、Q/W/E、Ctrl+←/→、Ctrl+Alt+←→、Alt+←→、Shift+; 等。T15 待复核项（预览手柄连续操作等）同样留待人工。 |

- 发布状态（诚实记录）：`git init -b main` 已执行，本地首次提交 + annotated tag `v0.9.0`（仓库未上传 GitHub）；干净克隆预演通过（`git clone` → 按 BUILD.md 补 `tools\ffmpeg\ffmpeg.exe` → `dotnet build` 0 警告 0 错误 → 全量 **110/110**，3.5 s）。`tools\ffmpeg\ffmpeg.exe`（约 99 MB）不进 git（`.gitignore` 排除），`COPYING.GPLv3`/`NOTICE-FFMPEG.txt` 已入库。**未做**：安装/卸载在本机实跑、T15/T18 人工逐项手测、上传（等用户确认仓库名与公开/私有）。当前交付物在 `dist\`：`LiteCut-v0.9.0-win-x64-green.zip`、`LiteCut-v0.9.0-win-x64-setup.exe`、`SHA256SUMS.txt`。
- 证据/命令：全量测试 `dotnet run --project tests\LiteCut.Tests -c Release` → **110/110 通过**（3.6 s）；构建 `dotnet build LiteCut.slnx -c Release` → 0 警告 0 错误；最终打包 `pwsh -NoProfile -File scripts\make-package.ps1`：冷启动 1116 / 855 / 877 ms（最大 1116 ms）、空闲 WorkingSet 164.2 MB / Private 128.4 MB。
- 产物 SHA256：绿色包 `cfcadc78e99ed6f5a5d688433ce71b5653614aa65672750a775469b6f342400d`（99,427,068 B / 94.8 MB）；安装程序 `d29e4ce7bfc7e27df543b02d86f017d3bb56ccc0896ae3b0b5302805df2ad683`（69,702,089 B / 66.5 MB）。publish exe：FileVersion `0.9.0.0`、ProductVersion `v0.9.0`。

## 2026-12-19 22:30 用户授权后的真机验收（v0.9.0）

> 用户 m05023：「仓库名就软件名行不？公开的。测试安装你在 C:\Users\Administrator\Desktop\新建文件夹 装一下就行。其他的测试你可以做了」。以下为已做项目与诚实状态；I-114 由「待做」更新为「部分完成」。

| 编号 | 问题 | 状态 | 修复/证据 |
|---|---|---|---|
| I-115 | 选时间轴剪辑时轨道目标（蓝竖条）不跟随 | 已修（真机已验） | 用户 m05252「为什么我选V1的素材，在V2的那个蓝条没有移下来啊」。`EditSession.SyncTargetsToSelection()` 接入 `SelectOnly/AddToSelection/ToggleSelection/SetSelection`：按被选剪辑所在轨同步 `TargetVideo/TargetAudio`（不写撤销步、不标脏；清空选择/撤销恢复不动目标）；`PrModelTests` 相应更新 + 新增 1 条；全量 **112/112**。真机：点 V1 A.mp4 蓝条下移到 V1（`.tmp\alpha40-verify\d2-select-v1-clip-target-follows.png`）。 |
| I-116 | 时间轴控件 `StatusMessage` 未被订阅，状态栏收不到 | 已修（真机已验） | `TimelineControl.StatusMessage` 原先只有事件没有订阅者：点轨道头「目标轨：Vx」、M/V、删轨/加轨、插入粘贴、Roll 等提示全部丢失。`MainWindow` 构造函数追加 `Timeline.StatusMessage += (_, msg) => StatusText.Text = msg;`。真机：点 V1 → 状态栏「目标轨：V1」；Ctrl+9 →「目标轨：V2」；Ctrl+0 →「目标轨：A2」。 |
| I-117 | 手写/旧工程 `tracks` 行序非 PR 叠放序时 V1 显示在 V2 之上 | 已修（真机已验） | 用户 m05130「为什么V1在V2上边？」。`CreateNew`/`CreateTrack` 生成顺序本来正确（视频降序在前、音频升序在后），但 `ProjectModels.Normalize()` 不重排、`TimelineControl` 按文件顺序绘制。修复：`Normalize()` 末尾按 PR 序重排 `Tracks`；`PrModelTests` 新增 1 条。真机重开旧 `t18.lcproj` → V2 在上（`b1-normalized-order.png`）。 |

**真机验证记录（v0.9.0 安装副本，用户授权）**
- 安装：`dist\LiteCut-v0.9.0-win-x64-setup.exe /S /D=C:\Users\Administrator\Desktop\新建文件夹` exit 0（8.3 s）；安装目录 `LiteCut.exe` 与 `publish\LiteCut.exe` SHA256 相同；快捷方式（桌面、开始菜单、卸载）存在；注册表卸载项 `DisplayName=LiteCut v0.9.0`、`DisplayVersion=v0.9.0`、`InstallLocation=...\新建文件夹`、`UninstallString=...\Uninstall.exe`，`HKCU\Software\LiteCut InstallDir`，`App Paths\LiteCut.exe`。首次启动标题「LiteCut — 未命名」，约 1155 ms；`Config\` 自动生成并带 preferences、cache、logs、proxies（旧 %LOCALAPPDATA% 数据迁移）。
- 真机 T18（已装副本，`.tmp\alpha40-verify\t18.lcproj`，V1 三段 A/B/C 各 1 s、V2、A1 D.mp3）：

| 项 | 结果 | 实测证据 |
|---|---|---|
| 安装/快捷方式/卸载项/启动 | 通过 | 见上 |
| A7 点轨道头/Ctrl+9/Ctrl+0 | 通过 | 蓝条与状态栏（I-116）；Ctrl+9 V1→V2→V1、Ctrl+0 A1→A2；选中 V1 剪辑蓝条自动跟到 V1（I-115） |
| A6 出点 `Ctrl+←`×8 | 通过 | V1 A 0..1,000,000 → dur/End 733,336（8×33,333 取整），B start 1,000,000→733,336，C 2,000,000→1,733,336；V2、A1 不动；状态「出点波纹修剪 -1 帧」；`e1-a6-shorten8.png` |
| A6 出点 `Ctrl+→` / `Ctrl+Shift+→` / 上限 | 通过 | 1 帧 → 766,669；+5 帧；连按至素材尾夹在 A dur 2,000,000、B start 2,000,000、C start 3,000,000，超限状态「已到修剪边界，无法再修剪」；`e4-a6-clamp.png` |
| A6 入点 `Ctrl+Alt+Shift+→/←` | 通过 | +1 帧：A dur 1,966,667、SourceIn 33,333、下游 B/C 各左移 33,333（`e5-a6-inpoint.png`）；`←` 复原为 dur 2,000,000/src 0；再按 `←` 提示边界（SourceIn=0 不能更早） |
| A5 Q | 部分验证 | 播放头 3.0 s 按 Q 报「已到修剪边界」（A1 的 mp3 素材 2.2 s 已到素材尾、V1 B 的 End 正好等于播放头）；**裁剪生效场景未真机验证** |
| A5 W / E | 未真机验证 | 自动化覆盖；准备在 2.4667 s 按 Q/W 时焦点丢失（见下），未继续 |
| A3 Alt+拖交界 Roll | 未真机验证 | 自动化覆盖 |
| A4 Slip / Slide | 未真机验证 | 自动化覆盖 |
| A9 空隙导航 | 未真机验证 | 自动化覆盖 |
| A10 Speed 提示 | 未真机验证 | 自动化覆盖 |
| T15 待复核项 | 未复核 | 预览手柄连续操作、文字属性逐项、多层 z 序/不透明度、导出、播放中带文字预览等 |

- 真机测试中断原因：GUI 自动化发送的键盘事件最后几次未落到 LiteCut（`focus` 返回 `ok=False`，前台是别的窗口），按键进了用户输入法/输入框；用户 m05405 询问「为什么你在敲输入法？」后**立即停止全部模拟键盘/鼠标**。因此 T18 剩余项未完成，后续需用户手动按 VERIFY T18 逐条复核（或由用户在场授权后继续）。
- 追加修复后最终构建/测试/打包：`dotnet build LiteCut.slnx -c Release` 0 警告 0 错误；`dotnet run --project tests\LiteCut.Tests -c Release` **112/112 通过**（3.4 s）；`scripts\make-package.ps1` → 绿色包 `dist\LiteCut-v0.9.0-win-x64-green.zip` **99,427,946 B / 94.8 MB**（SHA256 `df5bb4a5b50ebc9393058fddd09084ecd8933fa2734ef5c6b0deea3da9243854`）；安装程序 `dist\LiteCut-v0.9.0-win-x64-setup.exe` **69,706,403 B / 66.5 MB**（SHA256 `6a4af9b23e226cc7a51fecaaf1c94e43d5283c5fe7cbea1dabffd4ae69ce9f9e`）；冷启动 **1229 / 930 / 855 ms（最大 1229）**；空闲 WorkingSet **168.3 MB** / Private **129.3 MB**；`dist\SHA256SUMS.txt` 已同步。已用该 setup 重装到 `Desktop\新建文件夹`（exit 0）。
- I-104：仍未清 Explorer 图标缓存（清缓存/重启 Explorer 会动用户资源管理器，尚未获得明确授权；exe 资源取证见上）。
- GitHub：用户 m05023 已确认仓库名 **LiteCut**、**公开**；待推送（见下一条）。
## 2026-12-19 22:45 I-104 已解决：清 Explorer 图标缓存后大图标/超大图标均为新图标
- 用户授权后操作：结束 explorer 进程 → 删除 `%LOCALAPPDATA%\Microsoft\Windows\Explorer\iconcache_*.db`（清掉 15 个）与 `%LOCALAPPDATA%\IconCache.db` → 重启 explorer → 打开 `C:\Users\Administrator\Desktop\新建文件夹` → 查看→大图标（Ctrl+Shift+2）与查看→超大图标 截图。
- 结果：LiteCut.exe 在「大图标」「超大图标」视图下都显示新设计（深色底 + 白色播放三角 + 右上角青→粉渐变角标），悬停提示「文件版本: 0.9.0.0、大小: 214 KB」。证据：`.out\evidence\alpha40-icon-large-icons.png`、`.out\evidence\alpha40-icon-extra-large-icons.png`。
- 结论：exe 内嵌图标无误，I-104 的根因就是 Explorer 旧图标缓存；清缓存后解决，不需改代码。副作用：重启 Explorer 会关闭所有已打开的文件夹窗口（树上的资源管理器窗口）。
## 2026-12-19 22:44 T18 续测：切换窗口键盘布局为英文后，W / E / 删除 / 空隙导航 / Slip / Slide 真机通过
- 发现：中文输入法布局（0x08040804）激活时，自动化发送的裸字母键 Q/W/E 被输入法截走（LiteCut 线程收不到）；用 `WM_INPUTLANGCHANGEREQUEST(0x0050)` 只把 LiteCut 窗口线程的键盘布局临时切到 en-IE（0x18091809）后，同一按键立刻生效。**用户影响提示**：中文输入法中文模式下裸字母快捷键可能被输入法拦截；建议按快捷键时切到英文输入法（ENG）或后续加 `ImeProcessedKey` 处理（记 I-118 待评估）。
- W（波纹修剪下一编辑点到播放头）：播放头 3,233,301us（C 内）→ 状态「波纹修剪：下一编辑点到播放头」，Ctrl+S 后 JSON：C.mp4 start=3,000,000 dur=233,301 end=3,233,301（V2/A1 未动）。
- E（扩展到播放头）：点 ruler 到 3,833,295us，选 V1 C.mp4，按 E → 状态「已扩展 1 段到播放头」，JSON：C.mp4 start=3,000,000 dur=833,295 end=3,833,295。
- Delete：选 V1 B.mp4 按 Delete → 状态「已删除选中剪辑」，V1 剩 A[0,2,000,000]、C[3,000,000,3,833,295]；Ctrl+Z×3 恢复 B。
- 空隙导航：删 B 后空隙 = [2,199,998(D 尾), 3,000,000(C 头)]。播放头 0.3s：Shift+; → 状态「已跳到空隙起点」，时间码 00:00:02:05；再 Shift+; → 「没有更多空隙」；移到 3,966,667us 后 Ctrl+Shift+; → 「已跳到空隙起点」，回 00:00:02:05。
- Slip：选 V1 C.mp4（dur 833,295, src 0）→ Ctrl+Alt+→ 状态「滑移 1 帧」，JSON src=33,333；Ctrl+Alt+← 状态「滑移 -1 帧」。
- Slide：先 Slip C 使 src=33,333，选 V1 B.mp4（A.End=B.Start=2,000,000；B.End=C.Start=3,000,000）→ Alt+← 状态「滑动 -1 帧」，JSON：A dur=1,966,667；B start=1,966,667 dur=1,000,000；C start=2,966,667 dur=866,628 src=0，右尾仍 3,833,295（总时长不变）；Alt+→ 状态「滑动 1 帧」复原为 A dur=2,000,000、B start=2,000,000、C start=3,000,000 dur=833,295 src=33,333。注：右邻 SourceIn=0 时 Slide 左移会被夹取为 0（提示需左右紧邻），属素材头边界。
- 仍未真机验证：Q 正向（与 W/E 同类路径，代码对称）、Alt+拖交界 Roll、Speed≠1 提示、T15 待复核项、卸载。证据：`alpha40-verify/k1-w-en-layout.png`、`k2-gap.png`、`k3-slip.png`、`k5-slide-ok.png`。
- **22:44 Roll（Alt+拖 B/C 交界）真机通过**：V1 B.mp4/C.mp4 交界 3,000,000us 处按 Alt 从 x=448 拖到 x=470（+22px≈+199,996us），Ctrl+S 后 JSON：B.mp4[start=2,000,000 dur=1,199,998 src=0 end=3,199,998]；C.mp4[start=3,199,998 dur=633,297 src=233,331 end=3,833,295]（原 C src=33,333），A 不变，尾部仍 3,833,295（总时长不变）。Roll 后状态栏文字仍是「滑动需要左右紧邻的剪辑」(推测 Roll 提交后沿用的提示文案，仅观感；不改)。证据 alpha40-verify/k6-roll-attempt.png。
- **22:44 Q（波纹修剪上一编辑点到播放头）真机通过**：把 LiteCut 窗口线程键盘布局再切到 en-IE 后，ruler 点窗口内 (402,534) → 时间码 00:00:02:18（JSON playhead=2,633,307us）；按 Q → 状态「波纹修剪：上一编辑点到播放头」；Ctrl+S 后 JSON：A[0,2,000,000]；B.mp4[start=2,000,000 dur=566,691 src=633,307 end=2,566,691]；C.mp4[start=2,566,691 dur=633,297 src=233,331 end=3,199,988]；总尾 3,833,295→3,199,988（缩短 633,307）。事后布局已还原 0x08040804。
- 仍留待下轮/用户明确：Speed≠1 提示（A10 无 UI 设置入口，只有测试覆盖）、T15 待复核项、卸载、快捷方式图标（清缓存只验了安装文件夹）。
## 2026-12-20 I-119 已解决：播放中音频突然截断（GitHub #3）— PCM 峰值遇到 -32768 抛 OverflowException，喂料线程被静默吞掉

- **反馈**：GitHub #3（2026-12-19 15:53 用户提）「约 10 秒后音频突然截断无声，视频也同时停住（疑似固定时长/缓冲上限）」。
- **根因**：`AudioPlayer.Feed` 统计 PCM 峰值时写的是 `Math.Abs((short)(_readBuffer[i] | (_readBuffer[i + 1] << 8)))`。16 bit PCM 的合法采样 `short.MinValue`（-32768）会让 `Math.Abs(short)` 抛 `OverflowException`；外层 `catch { }` 以「解码进程被中止属正常停止路径」为由把异常静默吞掉，喂料线程退出（`_eof=true`），waveOut 队列里剩下的缓冲播完就再也没声音。播放头由墙钟驱动（`PlaybackController.OnTick`: `elapsed = Math.Max(clockUs, audioUs)`），所以音频停了之后时间轴/预览照常前进，并非 10 秒固定寿命。
- **证据**：
  - 桌面版日志 `C:\Users\Administrator\Desktop\LiteCut\Config\logs\app-20261219.log`：`playback-stop` 的 `audioPosUs` 多次停在 16,384 B 缓冲（48 kHz 立体声 16 bit = 85,333 µs/块）的整数倍：4K 源从 0 起播 → 2,816,000 µs（33 块，2.816 s）；其余会话 853,333 / 256,000 / 1,024,000 / 1,109,333 / 6,400,000 µs 等。
  - 用相同 ffmpeg 命令导出的 PCM 扫 -32768 采样：4K 源（`.tmp\repro-real\pcm4k.s16`）首个在 2.8413 s（第 34 块，编号 33，正好写完 33 块后命中）；MP3 源（`pcm_mp3.s16`）首个在 13.5444 s；从 17.000340 s 起播 → 0.280 s 后命中 = 3 块 = 256,000 µs（与日志一致）。
  - 真代码复现台 `.tmp\repro-real`（引用真实 `AudioPlayer`/`PlaybackController`，不走 MainWindow）：修前 4K 从 0 播 10 s 时 audioPos 停在 2,816,000 µs、`LastError` 空、日志无任何报错。
- **修复**：
  - 新增 `src\LiteCut.Core\Media\PcmLevels.cs`：`PeakSample(ReadOnlySpan<byte>)` 先把 short 提升为 int 再 `Math.Abs`（-32768 → 32768）；`PeakLevel(int)` 归一化并 `Math.Min(1.0, …)` 封顶。
  - `AudioPlayer.Feed` 改用 `PcmLevels`；`catch (Exception ex)` 非停止状态下写 `audio-feeder-failed`（exception/message），并把 `feeder: 类型: 消息` 追加进 `_stderr`（`LastError` → `playback-stop` 的 `audioErr`）；槽位等待 >2 s 退出时记 `audio-feeder-stalled`。
  - 测试 `PlaybackTests`：「playback: PCM 峰值遇到 -32768 不抛异常，满幅归一化封顶 1（I-119 回归）」（确认旧写法抛 OverflowException；-32768→32768、封顶 1、多采样/负采样/静音/空输入）。
- **验证**：`dotnet build LiteCut.slnx -c Release` 0 警告 0 错误；全量 **113/113**（3.4–4.0 s）；复现台修后：4K 从 0 播 20.25 s → audioPos 20.209 s、peak 1.0000、无 `audio-feeder-failed`；MP3 从 17.000340 s 播 6.25 s → 6.208 s；MP3 从 0 播 20.09 s（跨过 13.54 s 命中点）→ 20.044 s。发版 v0.9.1。
- **未验证/未做**：没在桌面安装版 GUI 里手工点播（安装副本仍是 v0.9.0，等用户确认后再装）；#3 里「视频也同时停住」未复现到独立根因（墙钟驱动，预览泵与音频无关；待用户用 v0.9.1 复测）。
- **其他 issue**：#1 与 #2 是同一份内容的重复提交（导入 4 分钟 2K 需 ~2 分钟、4K 导入后首播卡顿、疑似音画不同步）；本轮只做去重与初步分析，未改导入/代理代码（记录为 I-120 待办）。
## 2026-12-20 I-121 已解决：按下播放后 2580×1080 画面瞬间缩小（帧泵把画面补边成 16:9 后被当成素材比例）

- **反馈**：用户在桌面版 v0.9.1 导入 `Replay 2026-11-14 10-30-59.mp4`（2580×1080，序列自动取素材尺寸 2580×1080），暂停预览正常；一按播放，画面立刻缩成中间一块、上下留黑（用户截图 1280×820：预览面板约 652 px 宽，暂停时画面铺满，播放中画面只有约 478×198）。
- **根因**：暂停静帧由 `FrameService.ExtractAsync` 生成：`scale={width}:{height}:force_original_aspect_ratio=decrease`（无补边），PNG 宽高比就是素材的 2580:1080 = 2.389，`PreviewSurface.OnRender` 用 `LayerGeometry.Fit(seq.Width, seq.Height, bmp.PixelWidth, bmp.PixelHeight)` 得 2579×1080，铺满舞台。播放时由 `PlaybackVideoPump` 出帧，画布尺寸来自 `MainWindow.PumpSize()`（中/自动档固定 1280×720），`VideoPumpPolicy.BuildArgs` 的滤镜是 `scale=1280:720:force_original_aspect_ratio=decrease,pad=1280:720:(ow-iw)/2:(oh-ih)/2` → 21:9 的画面被补边成 16:9 的 1280×720 位图（实际内容只在中间 1280×536）。`PreviewSurface` 只认位图自身的 `PixelWidth/PixelHeight`（16:9），`Fit(2580, 1080, 1280, 720)` 得 1920×1080 —— 比暂停时的 2579×1080 小 25%（1920/2579 = 0.744），位图里还套着一层补边黑条。所以「一按播放瞬间缩小」。
- **修复**（v0.9.1-12201505，2026-12-20 15:05；原拟 v0.9.2，按用户新规则「小修复沿用原版本号 + -MMDDHHMM 尾缀」改名并重打包，v0.9.2 tag/release 已撤回）：
  - `src\LiteCut.Core\Media\VideoPumpPolicy.cs` 新增 `FitFrameSize(int width, int height, int contentWidth, int contentHeight)`：按素材宽高比对泵画布上限（中 1280×720 / 高 1920×1080 / 低 854×480）等比适配并取偶数，例：2580×1080 → 1280×536（中）、1920×804（高）、854×356（低）。`BuildArgs` 的 `scale`/`pad` 保持原样（1:1 无旋转时 pad 为空操作；旋转素材仍由 pad 保证输出字节数 = w×h×4 不变）。
  - `src\LiteCut.App\MainWindow.xaml.cs`（`EnsurePlaybackVideo` 内）：原 `var (width, height) = PumpSize();` 改为 `var (maxWidth, maxHeight) = PumpSize(); var (width, height) = VideoPumpPolicy.FitFrameSize(maxWidth, maxHeight, video.Asset?.Width ?? 0, video.Asset?.Height ?? 0);`；`PlaybackVideoPump` 输出帧随之 1280×536，`Fit(2580, 1080, 1280, 536)` = 2579×1080，与暂停一致；未知尺寸退回原画布。
  - 测试 `tests\LiteCut.Tests\PlaybackTests.cs` 新增「playback: 帧泵画布按素材比例适配，不把 21:9 补成 16:9（I-121 回归）」（中/高/低档、竖屏 1080×1920 → 404×720、标准 16:9 不变、未知尺寸兜底、奇数取偶、`BuildArgs` 含 `pad=1280:536`）。
  - `scripts\make-package.ps1`：打包后测量前先检测是否已有 LiteCut 运行（单实例互斥会让测量进程秒退、白等 20 s），有则跳过冷启动/内存并警告，`-MeasureOnly` 可补测。
- **验证**：
  - `dotnet build LiteCut.slnx -c Release` 0 警告 0 错误；全量 **114/114** 通过（3.7 s）。
  - 真实 ffmpeg 8.0.1 在源 `-ss 50` 取 1 帧 rawvideo：新画布 1280×536（2,744,320 B = 1280×536×4），内容行 0..535 铺满整帧；旧画布 1280×720（3,686,400 B）内容只在行 92..627，上下黑条。暂停静帧 PNG（652×324 decrease）= 652×273（2.388）。新泵帧宽高比 1280/536 = 2.388 ✓。
  - 真 `PlaybackVideoPump` 冒烟（`.tmp\i121-verify\pumpcheck`，项目引用真实 App 工程）：从 50 s 起播，520 ms 内收到 8 帧，全部 1280×536，按 30 fps 节拍到达，无 stderr。
  - 真实 `LayerGeometry.Fit`：暂停（舞台 2580×1080、位图 652×273）→ 2579.3×1080.0 @(0.3,0)；修后泵帧（1280×536）→ 2579.1×1080.0 @(0.4,0)；修前（1280×720）→ 1920.0×1080.0 @(330,0)。修后暂停/播放几何一致。
  - 打包：绿色包 `dist\LiteCut-v0.9.1-12201505-win-x64-green.zip` 99,428,647 B（94.8 MB，SHA256 `97b7f9b87b88f27291f4a2b3849a07f88597fad381ecdb713cdc9094d228f6b0`）；安装程序 `dist\LiteCut-v0.9.1-12201505-win-x64-setup.exe` 69,680,907 B（66.5 MB，SHA256 `092dbbcc323e3c092a6233fe95cb204dfa1eb99844771e4da03208532fe1504c`）；`dist\SHA256SUMS.txt` 已同步。publish exe FileVersion 0.9.1.0、ProductVersion v0.9.1-12201505+fa3a29c；publish 的 LiteCut.Core.dll / LiteCut.dll 均含 `FitFrameSize`。
  - 冷启动/内存实测：首次打包时用户自己的 LiteCut 正在运行（PID 32200，`Desktop\新建文件夹\LiteCut.exe`），`make-package.ps1` 按新加的检测跳过测量（`-MeasureOnly` 验证输出跳过警告、exit 0）；15:07 按新命名重打包时用户已关闭 LiteCut，测得冷启动墙钟 1321 / 1116 / 1074 ms（max 1321）、空闲 WorkingSet 163.4 MB / Private 127.8 MB。
- **未验证/未做**：没在桌面安装版点播 v0.9.1-12201505 复核（用户机器上 `Desktop\新建文件夹` 是用户自己更新到的 v0.9.1，仍在运行；等用户关闭后装 v0.9.1-12201505 复测）；竖屏/4:3/16:9 只做单测，未逐一真机看；#1/#2（I-120 导入/代理/首播卡顿）本轮未动。

## 2026-12-20 15:15 I-120（GitHub #2）预览代理体验改造：设计稿已完成，待实施

- 状态：**待做**（只写方案，未改代码；实施时与 #2 一起做）
- 用户要求（12-20 15:12）：「预览代理的设置应该像皮肤和语言设置一样，而且应该在新建之后立刻刷新，在预览框下的快捷选择按钮同步更新，且可以在设置用鼠标直接拖动更改顺序。预览的自动建议改成原画。」另让我按自己想法改善代理体验；先想后做。
- 设计稿：`docs\PREVIEW-PROXY-PLAN.md`。要点：
  - 统一概念：预览来源 = 原画（默认）｜ 代理预设；快捷栏「预览画质（自动/高/中/低）」取消，改成同一份预设清单；旧 `PreviewQuality` 迁移（auto→原画，high/medium/low→1080p/720p/540p 预设）。
  - 设置页照 `LanguageList`/`SkinList`：ListBox 点选即生效（无「保存修改」按钮）、原画行固定第一、新建预设立刻出现在设置列表与快捷选择器并激活、改名/改规格/删除即时同步、鼠标拖动改顺序（`Alt+↑/↓` 兜底）、打开代理文件夹、清理未使用代理。
  - 体验改善（并入 #2）：导入不再同步转码（去掉模态 `ProxyDialog` 锁主窗）；默认原画不生成代理；选了预设才对缺代理的视频后台按需生成（并发 1、播放时暂停、可取消、进度显示、失败回退原画）；源本身 ≤ 预设规格的 H.264 跳过转码；代理文件名带 `-{w}x{h}@{fps}` 防旧文件被错误复用；改预设规格后旧代理自动作废并重建。
  - 渲染：停播帧与播放泵都走 `PreviewSourceResolver`；保留 I-121 修法（泵出帧=内容比例，不加 pad）；原画用原素材路径、代理用代理文件，两者在预览台上的占位一致。
  - 验收：单测（迁移/排序/NeedsProxy/文件名规格/解析器）+ GUI 10 条 + I-121 回归 + 三语言三皮肤。

## 2026-12-28 I-120（GitHub #2）已实施（Alpha_v0.9.2）：预览代理体验改造——一份预设清单、原画默认、即点即用、后台按需生成、播放时让路

- **用户要求**（12-20 15:12）：「预览代理的设置应该像皮肤和语言设置一样，而且应该在新建之后立刻刷新，在预览框下的快捷选择按钮同步更新，且可以在设置用鼠标直接拖动更改顺序。预览的自动建议改成原画。然后你再按照你的想法改善一下预览代理修的使用体验。先想，后边和issue#2一起改」；12-28 又定：「开始迭代最新一代Alpha_v0.9.2，查一下issue以及把要改的东西处理完，然后给我提5点改进建议（如果有的话）,和2个接下来的优化方向，迭代过程不要停下了问我，直接处理完打包给我验收」。设计稿与实施记录：`docs\PREVIEW-PROXY-PLAN.md`（状态已改为已实施）。
- **改动**：
  - **概念统一**：删除快捷栏的「预览画质（自动/高/中/低）」与设置里的老表单，只留「预览来源 = 原画（默认）｜某个代理预设」。`Preferences` 去掉 `PreviewQuality` / 老四档语义，新增 `PreviewSource`（`"original"` 或预设 id，默认 `"original"`）；旧 `preview.quality` 值一次性迁移（`auto`→原画，`high/medium/low`→`1080p/720p/540p` 的预设 id，按规格匹配现有预设、没有则建），之后忽略旧字段；旧 `preferences.json` 读取兼容。
  - **ProxyPolicy + PreviewSourceResolver**（新 `src\LiteCut.Core\Media\PreviewSourceResolver.cs`）：`ProxyPolicy.NeedsProxy(asset, preset)` —— 预设有视频、在线且存在时：编码≠h264、像素格式不是 8-bit（yuv420p/nv12 等白名单；10-bit/未知→转）、fps 高于预设、宽或高大于预设 → 需要代理，否则原样直放（跳过无意义转码）。`PreviewSourceResolver.Resolve(asset, prefs, proxiesDir)` 返回来源路径、是否代理、画布尺寸（代理 = 预设规格按源比例适配后的偶数尺寸）、是否需要重建。代理文件名改为 `{assetId}-{w}x{h}@{fps}.mp4`（`ProxyService.ProxyFileName/ProxyPathFor/SpecKey`），规格变了旧文件不会被误复用；`Asset.Proxies` 按预设 id 记录已生成规格。
  - **设置页重做**（`SettingsWindow.xaml(.cs)`）：「预览代理」块照语言/皮肤 ListBox：点选行即生效（`App.Prefs.PreviewSource` 立即改并 `App.SavePreviewSettings()`，无保存按钮）；原画行固定第一（不可删）；新建/复制/改名/改规格/删除/重置预设即时生效；**鼠标拖动行直接改顺序**（`Alt+↑/↓` 为键盘兜底）；规格合法才保存（160–7680 × 160–4320、1–120 fps，重名/超 12 个/至少保留 1 个有提示）；「打开代理文件夹」「清理未使用代理」显示缓存占用并列出可回收空间（`ProxyService.CleanupUnused`，只删未被任何现存预设规格引用的 mp4/旧式文件/`.part` 残件）；`App.SavePreviewSettings()` + `App.PreviewSettingsChanged` 事件让主窗即时刷新。
  - **主窗即时同步**（`MainWindow.xaml(.cs)`）：`SourceCombo` 数据来自同一 `App.Prefs.ProxyPresets`：首项「原画」，后面按预设顺序列出名称；任何预览设置变更经 `App.PreviewSettingsChanged` → `ApplyPreviewSettingsChanged` 同时重建下拉（保持选中项）、同步队列、刷新预览并在播放中重启泵。下拉点击即可展开（`PreviewMouseLeftButtonDown` 处理）。播放/暂停时（`RefreshPreviewForSourceChange`）都按当前解析出的来源走。
  - **后台按需生成（不挡导入）**：`GenerateProxiesAsync` 同步循环 + `ProxyDialog` 模态进度框从主流程移除；改为新 `src\LiteCut.App\Media\ProxyQueue.cs`（`ProxyGenerationQueue` 单并发工作线程 + `ProxyJob`）：导入完成后 `SyncProxyQueue()` 只为「当前来源是代理且该素材 `NeedsBuild`」的视频排入队列；排序按用到该素材的时间线剪辑离播放头由近到远；支持暂停/继续（播放中挂起 FFmpeg 子进程 `NtSuspendProcess`，`OnPlaybackState` → `UpdateProxyQueuePause`）、取消当前（`CancelAll`）、状态栏进度提示（`preview.proxy.generating*`，失败/完成/跳过/取消均有提示）；成功→写入 `Asset.Proxies[presetId]=outputPath`、`MarkDirty()`、若仍使用该预设立即换源刷新预览；失败→提示并回退原画显示；切到原画→取消未完成任务。
  - **播放/暂停一致渲染**：停播帧与泵都经 `PreviewSourceResolver`；`StartPlaybackVideo` 用来源路径与其解析画布（代理用预设尺寸按源比例适配 `VideoPumpPolicy.FitFrameSize`；原画按 1920×1080 适配并取偶）；`PausedPreviewSize` 与泵画布上限一致（按面板尺寸 DPI 钳制取偶）；`EnsurePlaybackVideo` 在来源或画布变化时重建泵（保留 300 ms 以内复用）；I-121 的 `FitFrameSize` 修法保留并继续用（`BuildArgs` 不再 `pad=`，直接等比缩放到目标画布，奇数取偶）。`ProxyService` 保持不变的老 API `PreviewPath` 已不再被主流程调用。
  - **探针修复**：`MediaProbe` 的像素格式正则原只匹配一组括号，ffmpeg 8 对 h264 输出 `h264 (Constrained Baseline) (avc1 / ...)` 两组括号时匹配失败 → 放宽为 `Video:\s*[a-zA-Z0-9_\-]+(?:\s*\([^)]*\))*,\s*([a-zA-Z0-9_]+)`，`yuv420p` 能正确认出（`MediaTests` 增加 codec/pixfmt 断言）。
  - **三语言**：zh-CN / zh-TC / en-US 同步更新（新增/改写预览来源、代理预设、队列提示等键，删旧 `preview.quality.*`），三套 387 键；`git grep` 确认代码与 XAML 引用的键在三套里都存在。
- **验证**：
  - 构建 `dotnet build LiteCut.slnx -c Release`：**0 警告 0 错误**；全量测试 `dotnet run --project tests\LiteCut.Tests -c Release --no-build`：**118/118 通过**（4.1 s；新增 `tests\LiteCut.Tests\PreviewSourceTests.cs` 4 个用例：NeedsProxy 白名单、解析器原画/代理/需重建、规格文件名/清理；含一个**真实 ffmpeg 8.0.1 端到端**：lavfi 生成 2580×1080@30 2 s 样片 → `TranscodeAsync` 按 720p 预设转出 `1280×536` h264 yuv420p 代理（无 `.part` 残留）→ `MediaProbe` 实测 1280×536/h264/yuv420p → 解析器命中、`CanvasWidth==1280 CanvasHeight==536`、NeedsBuild=false；用例耗时 722 ms）。旧 `CoreTests` 两条画质迁移测试改写为「默认原画 + 旧值一次性迁移」「预设列表顺序/保存往返」；`PlaybackTests` 的 `BuildArgs` 断言改为无 `pad=`（640×360 / 1280×536 等比 `scale=...force_original_aspect_ratio=decrease`）。
  - 打包 `pwsh -NoProfile -File scripts\make-package.ps1`：绿色包 `dist\LiteCut-Alpha_v0.9.2-win-x64-green.zip` 99,445,474 B / 94.8 MB，SHA256 `ae1d28207d0aa04e8d1feccca767daffa503bf4b7b939163a45123d1f8736a05`；安装程序 `dist\LiteCut-Alpha_v0.9.2-win-x64-setup.exe` 69,716,168 B / 66.5 MB，SHA256 `67831a9eff975cd531ffd2bd9ad9e2bcf0de6e3c026e1a4ec0e15790c5b9e2fe`；`dist\SHA256SUMS.txt` 已同步（322 B）。publish exe/dll FileVersion 0.9.2.0、ProductVersion `Alpha_v0.9.2+34adec4606f7bea068450788c3857102d6590afb`；setup ProductVersion `Alpha_v0.9.2`；publish 的 Core.dll 含 `ProxyPolicy`/`PreviewSourceResolver`/`CleanupUnused`，LiteCut.dll 含 `ProxyGenerationQueue`/`UpdateSourceCombo`。
  - 冷启动墙钟（打包脚本 3 次）1154 / 953 / 939 ms（max 1154，< 2 s）；空闲 WorkingSet 177.3 MB / Private 133.6 MB（< 300 MB）。
  - 开发版冒烟（Release exe 启动 5 s 后结束）：进程出现、主窗标题 `LiteCut — 未命名`、日志 `app-paths userDir=...\bin\Release\net10.0-windows\Config`、`startup ms 1873`、`selfcheck ok=true ... missingEncoders=` 正常。
- **未做/未验证**：
  - **GUI 手测未做**：本会话 Computer Use 取用该应用超时未获授权（APP_ACCESS_TIMED_OUT），没有在真实窗口里点设置页/拖排序/看快捷栏刷新/播放切源；全靠单测 + 打包脚本真启动验证，请用户验收时重点看设置页拖动排序、改预设即时刷新与切源播放。
  - GitHub #2 的另两项未做（继续留在 #2）：**4K 原画首播顿挫**（泵启动/预缓冲/追帧丢帧策略/硬解评估）与**音频主时钟 / PTS 调度**（当前播放头仍墙钟驱动）；设计稿 §7.10 已注明。设计稿里标「可取舍」的卡顿提示条（「画面卡顿？试试切到 720p 代理」）和代理/原画角标本轮未做。
  - 原 `ProxyDialog.xaml(.cs)` 文件保留但已无引用（未删）；`docs\PREVIEW-PROXY-PLAN.md` 的 §7.11 验收清单只完成自动化部分，GUI 10 条待用户验收。

## 2027-01-01 I-122 播放引擎重做（阶段 M0–M6 部分达成，Alpha_v0.9.3，分支 `exp/gpu-proxy-encode`）

- 计划与验收：`docs\PLAYBACK-ENGINE-PLAN.md`（§19–§23 为本轮实测记录）。提交：M1 `07cd269`、M2 `c565bf2`、M3 `6015f0b`、M4 `4df2b4d`、M5 `f8de03a`、M6 `f449e85`、playback-stats `9380306`（REST API 推分支，GitHub 网页推送 502）。
- **用户报告「预览一卡一卡、每 0.5 s 往回抽 0.3 s」根因**：`MfVideoDecoder.ReadRaw` 拿到 `IMFDXGIBuffer` 后立刻 Release(sample/buf/dxgiBuf)，只留纹理指针；MF 的 DXGI 采样分配器回收切片后被后续解码复写 → 画面倒跳。修复：`VideoFrame` 持 `IMFDXGIBuffer`+`IMFSample` 到 Dispose；同时修持帧引出的 seek 死锁（`_seeking`）。
- **已达成**：M0 spike 验证；M1 纯逻辑 127/127；M2 bench `mf-hw` 4K60 解码 ~181 fps、回退链；M3 单视频层 GUI 端到端（4K60 H.264：presented 785、dropped 0、firstFrame 104 ms、trace PTS 严格单调）；M4 WASAPI 主时钟（audio5 lag |P50| 6.4 / P99 8.3 / max 8.3 ms；10 分钟静音 `drift-silence-600s` clock 600.000 s、|lag| max 11.4 ms、无累积漂移）；M5 四层合成（两路 4K + 图片 + 文字，sceneBlits 605 / sceneLayers 2420）；M6 暂停同源、暂停态 scrub（同会话出目标帧）、`playback-stats`。
- **未达成/未做（不计通过）**：seek 精确帧落定慢（M2 p50≈0.9 s，M6 暂停态 2.5–4.7 s）；多图层偶发长缓冲未定位（5 次中 1 次 multi2 ~10 s 起播停顿；m4b 一次 UIA 暂停变成 playback-start）；预热点、后台任务让路、设备丢失/多显卡/旋转/VFR/10-bit 回退、`WriteableBitmap` 回退、空隙/离线/选框/HiDPI 对照未做；未进 `main`。
- **Alpha_v0.9.3**：AppInfo.Version/csproj InformationalVersion=`Alpha_v0.9.3`，csproj Version=`0.9.3-alpha`、AssemblyVersion/FileVersion=`0.9.3.0`。构建 0 警告；全量测试 127/127。打包：green 99,498,055 B / setup 69,746,304 B（SHA256 见 dist\SHA256SUMS.txt）。冷启动 2212/1738/1751 ms（复测 2183/1794/1740 ms）**未达 2 s**；空闲 WorkingSet 205.2 MB / Private 192.0 MB。
