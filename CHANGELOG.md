# 更新日志（CHANGELOG）

LiteCut 发布记录。版本号规则：**正式版 v1.0.0 留到 Android 手机版发布之后**；当前稳定版为 **v0.9.1**（最新小修复 `v0.9.1-12201505`），最新测试版为 **Alpha_v0.9.7**（2027-01-02，分支 `exp/gpu-proxy-encode`，修 4K 叠层切入卡顿并新增 GPU 导出编码器/硬件解码配置；Alpha_v0.9.6 系列记录保留在下方）；小修复不升版本号，沿用原版本号加 `-MMDDHHMM`（月日时分）尾缀，如 **v0.9.1-12201505**；只有功能/较大改动才升 x.y.z。要加试验性功能或改底层结构先测时，用 `Alpha_` + 对应的正式版版本号（如现时点大改叫 `Alpha_v0.9.1`）。
产物与校验和见 `dist\SHA256SUMS.txt`；每版的证据、根因与验证步骤见 `docs\REPORT.md`、`docs\VERIFY.md`、`issues.md`。

## Alpha_v0.9.7 — 2027-01-02（测试版，待用户验收）

> 分支 `exp/gpu-proxy-encode`：修用户验收反馈「1080p 上叠未对齐 4K 素材，切入 4K 时约 0.5 s 卡顿」，并新增全套 GPU 导出配置；未合入 main、未发 Release/tag。

### Added
- **GPU 导出配置**：`ExportHardware.cs` 并行探测 NVENC/QSV/AMF 的 H.264/HEVC 六种编码器（`libx264`/`libx265` 恒可用，`auto` 选当前最佳可用项——本机 RTX 3060 Ti 为 `h264_nvenc`；不可用项在界面禁用/回退）。`ExportSettings`/`Preferences` 持久化 `exportEncoder`（默认 `auto`）与 `exportHardwareDecode`（默认 `true`，加 `-hwaccel auto`），旧配置缺字段按默认，非法编码器归一为 `auto`。
- `ExportWindow` 增加编码器下拉、硬件解码勾选与可用性提示，`PresetHint` 实时显示最终编码器（如 `容器 MP4 · 编码 h264_nvenc`）；三语字符串补全。滤镜、合成、文字栅格化仍由 CPU 处理。
- 测试隔离支持：仅在设置 `LITECUT_INSTANCE_SUFFIX`（单实例 Mutex/管道后缀）或 `LITECUT_WINDOW_X/Y/W/H`（窗口位置/大小）环境变量时生效；正常启动默认行为不变，保证副屏实测不打扰用户正在使用的实例。

### Fixed
- **4K 叠层边界卡顿**（`PlaybackSession.cs`）：原策略在每次图层集合变化时 `StartLayerRebind`，停掉全部活跃层与时钟并新建解码器；4K 本地 H.264（5 s GOP、入点 6 s）须从 GOP 头丢解 60 帧才能出目标帧，基线 `overlay-base-pip` 跨入 4K 机位的 `bufferReadyMs=473.1 ms`、`stalls=5 maxGap=139.7 ms`。现改为在暂停/预热期（前瞻 30 s）或播放中提前 3.8 s 异步预取下一剪辑边界所需的新解码器（预取层按 33 ms/帧让路、不进调度与合成）；到边界用 `TryActivateBoundaryLocked` 增量接入就绪层，未替换的层继续解码、时钟不停，未就绪才回退 `StartLayerRebind`。`PlaybackScheduler.ResetLayer` 清理换层后的调度状态；全量 seek 行为不变。
- 已知限制：播放中才进入 3.8 s 前瞻窗口的边界仍可能因新解码器建立出现一次短卡顿（典型 40–80 ms）；5 路**不同源** 4K60 的总解码吞吐仍受 NVDEC 聚合上限限制（约 280 fps），本轮不解决。

### Verified
- Release 构建 0 警告 0 错误（3.32 s）；全量测试 **133/133**（5.4 s；新增 3 条 GPU 导出参数/真实探测/偏好测试，并更新 6 条受 `auto` 与 `-hwaccel` 影响的旧断言）。
- 播放（隔离副屏实例，用户运行中的实例未受影响）：`overlay-fix6-pip`（4–10 s 4K 小窗叠在 1080p 主轨）`firstFrameMs=182.9 bufferMs=176.9 decoded=1211 presented=1195 dropped=0 superseded=0 stalls=1 maxGapMs=43.8 underrun=0 sceneLayers=1205 sceneBlits=845`，唯一停顿为启动首帧；`overlay-fix6-late`（V2 12–18 s 稳态入点）同样通过。回归均 `ok=true underrun=0 dropped=0 superseded=0`：`reg-boundary` 153.3/146.7 ms, 608/602, stalls 2, maxGap 46.8 ms（诊断版边界连帧 24 ms，`ps-prefetch`→`ps-activate` 无慢读）；`reg-overlay-full` 130.8/120.9 ms, 969/963, stalls 1, maxGap 42.6 ms；`reg-replay` 300.0/292.2 ms, 607/601, stalls 0, maxGap 20.3 ms；`reg-target2` 170.8/157.7 ms, 984/972, stalls 1, maxGap 31.6 ms；`reg-stress5` 264.2/247.6 ms, 1488/2450, stalls 0, maxGap 21.0 ms。
- 导出（8 s 3440×1440@60 项目，同一副屏隔离实例）：`export-nvenc-8s-b`（auto→h264_nvenc）`16.2 s`、提示 `h264_nvenc`、错误空、进度 30 个采样单调平滑，输出 25,736,724 B；ffprobe 8.00 s / H.264 Main `avc1` bt709 / 60 fps / AAC 48 kHz stereo，编码器 tag `h264_nvenc`，解码 0 错误；抽帧查看右下角 PiP 完整。`export-hevc-nvenc-8s`（手选 hevc_nvenc）`15.7 s`、20,526,824 B；ffprobe HEVC Main `hvc1` 20,316 kb/s + AAC，tag `hevc_nvenc`，解码 0 错误。`export-cpu-x264-8s-b`（libx264 + 硬解关）`36.0 s`、11,824,754 B。NVENC 约 **2.2×** CPU。

### 打包
- 绿色包 `dist\LiteCut-Alpha_v0.9.7-win-x64-green.zip` **99,522,746 B**（SHA256 `d9bbf2dd8e92c8ec05b73fe4a85f249abef487dcb369aff6f8052595cfa2d02c`）；安装包 `dist\LiteCut-Alpha_v0.9.7-win-x64-setup.exe` **69,772,904 B**（SHA256 `da088d24d7e8cd17f817f0a2ef679e47e98102759ace9aa5f48e9d88ab2ed531`）；`dist\SHA256SUMS.txt` 顶部已加新两行。绿色包 270 条目、含 `LiteCut.exe` 与 `tools\ffmpeg\ffmpeg.exe`、不含 `Config`；publish exe FileVersion 0.9.7.0、ProductVersion `Alpha_v0.9.7+f0b2acf…`。因用户正在运行 LiteCut，`make-package.ps1` 按设计跳过冷启动/空闲内存测量（未杀用户实例）。
- 说明：编辑 `scripts\installer.nsi` 曾丢失文件 BOM 导致 NSIS 报 `Bad text encoding`（已恢复单 BOM 后重打成功）。

### 证据
- `.out\evidence\playback-engine\nle-perf-2027-01-02\v097-2027-01-02\`（`runs\overlay-*`、`runs\reg-*`、`runs\export-*` 的 `result.json`/`applog.txt`、`measure_playback.ps1`、`measure_export_nle.ps1`、`make_overlay_fixture.py`、夹具、`export-out\`）；细节见 `docs\PLAYBACK-ENGINE-PLAN.md` §38/§39。

## Alpha_v0.9.6-01021644 — 2027-01-02（小修复）

> 分支 `exp/gpu-proxy-encode`：这是 `Alpha_v0.9.6` 的 bugfix，**不升版本号**，按小修复规则沿用原版本号加 `-01021644`（01-02 16:44）尾缀；修用户验收反馈「跳时间轴直接音画不同步」。未合入 main。

### Fixed
- **暂停态跳时间轴后音画不同步**：根因是暂停/预热态 `SeekPausedStill` 复用同一个播放会话，视频层和时钟按新位置跳转，但 `AudioPipe` 仍按旧会话起点顺序输出音频；`Prepare` 同位置早退、`StartOrResumeNative` 同位置复用，使播放时音频从旧起点开始，与画面错位。
- 修法：`PlaybackController` 加 `_nativePausedAudioStale`；`SeekPausedStill` 检测到实际位移 ≥ 1ms 时置位；`StartOrResumeNative` 的暂停/缓冲复用分支与 `Prepare` 的同位置早退都要求未 stale，否则销毁会话并以目标位置重新创建 `PlaybackSnapshot`、`AudioPipe`、时钟与解码器；新会话及 `DisposeEngine` 清除标记。播放中跳转（走 `Play(us)`）行为不变。
- 排查用 `LITECUT_AUDIO_TAP=<路径>` 环境变量可把 WASAPI 实际写入设备前的 PCM 导出为 s16le 抓包（默认不设，零开销）；`measure_seek_sync.ps1 -AudioTap` 自动设置。

### Verified
- 抓包对照（0.25–0.5s 窗归一互相关，48kHz 单声道）：修复前 `seek-bug-tap-prefix-1`（跳到 13s 播放，但引擎仍只有 fromUs=0 一次创建）抓包 RMS 0.0191，与旧起点 `hand_0-1s` 相关 **0.9982**、与正确位置 `main_13-14s` 仅 0.4346；修复后 `seek-fix-tap-1`（跳后 1.8s 重建 `native-engine-start fromUs=13000000`，音频参数 `-ss 6 -t 1`）抓包 RMS 0.144，与 `main_13-14s` 相关 **0.982**、与旧起点 0.4664；最佳滞后 -240 样本 ≈5ms（与参考同源抽取，远小于一帧 16.67ms）。
- 顺序跨段回归 `pb-boundary-after-seekfix`：`firstFrameMs=218.4 bufferMs=33.6 decoded=601 presented=595 dropped=0 superseded=0 stalls=3 maxGapMs=40.7 underrun=0 audio=mix`，无黑屏/漂移。
- Release 构建 0 警告 0 错误；全量测试 **130/130**（4.7s）。

### 打包
- 绿色包 `dist\LiteCut-Alpha_v0.9.6-01021644-win-x64-green.zip` **99,511,976 B**（SHA256 `d8e3dfb0c5109b7ae76dca16ab259c49624cd07d1d6d069db7b028aa4966de34`）；安装包 `dist\LiteCut-Alpha_v0.9.6-01021644-win-x64-setup.exe` **69,759,962 B**（SHA256 `b1f55eb292341ab547290a4af2ef4ce5bc9bbad68f70da2d8f800419ca08eb73`）；`dist\SHA256SUMS.txt` 顶部已同步新两行（旧 v0.9.6 校验和保留）。绿色包 270 条目、含 `LiteCut.exe`/`tools\ffmpeg\ffmpeg.exe`、不含 `Config`；publish exe FileVersion 0.9.6.0、ProductVersion `Alpha_v0.9.6-01021644+eaf2e46…`。未跑冷启动/空闲内存测量（避免弹窗干扰）。

### 证据
- `.out\evidence\playback-engine\nle-perf-2027-01-02\seek-sync-2027-01-02\`；细节见 `docs\PLAYBACK-ENGINE-PLAN.md` §37。

## Alpha_v0.9.6 — 2027-01-02（测试版，待用户验收）

> 分支 `exp/gpu-proxy-encode`：修用户对 `Alpha_v0.9.5` 的验收反馈，并包含导出验证后的一轮修复；未合入 main。产物见下方“打包”。

### Fixed
- **顺序播放跨剪辑黑屏**：`PlaybackSession` 原只在 seek 时重建解码层，顺序播过剪辑 `EndUs` 后仍用旧剪辑的图层。新增 `LayersCoverTimeline` 边界检测与 `RebindAtBoundary`（复用 `ApplySeek` 的 `StartLayerRebind`）：时钟暂停→旧 worker 退出→按当前位置重建并预缓冲→自动从目标位置续播。实测 `pb-boundary-2`（0–7s 1080p hand → 7–14s 4K main，带真实音轨，播 10s）：边界 `tl=7,003,311us`，重缓冲约 36ms，前后 emit 57ms 间隔后连续；`presented=606 decoded=612 dropped=0 superseded=0 underrun=0 audio=mix`，`firstFrameMs=109.7`，`audioPos 10,079,439 vs atUs 10,074,095`。跨段有 36–57ms 主动重缓冲（计入 `stalls=3`）；只测了单视频轨跨段，多视频轨同时换组未专门测。
- **旧偏好自动切代理**：`Preferences` v1 把旧 `PreviewQuality`（抽帧画质）误迁成 1080p/720p/540p 代理档位。升 v2：加载 `Version<2` 的落盘文件一次性把 `previewSource` 重置为 `original`；旧 high/medium/low 一律迁回原画；此后 v2 手选 720p 保存保持并正常起代理；旧 `proxyPresetId` 等不再误触发。
- **帧率显示**：`ExportSettings.FpsText` 用 GCD 约分，`60000/1000` 显示 `60`，`30000/1001` 这类真分数保持原样，导出参数不变。
- **导出进度条 / 100% 卡住 / 文案闪烁**：根因是 ffmpeg `-progress` 的 `out_time_ms` 实际单位也是微秒，旧 `ParseProgress` 再 ×1000，导致通常约 0.5s 后进度就判为 100%。现 `out_time_us`/`out_time_ms` 均按微秒；ffmpeg 运行期间进度封顶 99%，out_time 到片尾只显示“正在完成收尾：正在写入快速启动索引……”，成功退出才 100% + “已导出”；失败进度归零 + “导出失败 — 详情见下方”，下方保留日志路径，取消归零；ETA 前 2% 显示“正在估算剩余时间…”，之后对总耗时估计做指数平滑（每 ≥400ms，0.75 旧 + 0.25 新），不再从几分钟跳到几十秒。三语新增 `export.estimating`、`export.finalizing`、`export.failedState`。
- **导出日志乱码**：`ExportService` 以 UTF-8 读取 ffmpeg stdout/stderr；中文路径与 mp4 错误在日志中正常显示。

### Verified
- `export-v3-progress-8s-b`（8s 目标双层工程，真实导出界面）：ok，点击到完成 28.0s；44 个数字进度采样从 2% 单调升到 99%，无回退、无数字↔收尾交替；最后 99%（27,709ms）→ 已导出（27,834ms）；输出 11,824,754B，仍为 8.00s / H.264 High 3440×1440@60 + AAC 48kHz stereo / 480 帧。
- `export-v3-fail-locked`（测试脚本独占锁输出文件）：约 0.2s 报“导出失败 — 详情见下方”，进度归零，`ErrorText` 指向日志；日志含 `Error opening output ... Permission denied`，中文路径不乱码（脚本 `ok=false` 为预期）。
- Release 构建 0 警告 0 错误；全量测试 **130/130**（4.6s；新增 `out_time_ms` 进度解析单测、v1→v2 偏好迁移/保持单测、帧率约分单测）。
- 打包：绿色包 `dist\LiteCut-Alpha_v0.9.6-win-x64-green.zip` **99,511,650 B**（SHA256 `47c8a0cf5d069318bf0fb1308ed7f715578d50c88b19126545759ab40ed7a31c`）；安装包 `dist\LiteCut-Alpha_v0.9.6-win-x64-setup.exe` **69,767,316 B**（SHA256 `e46048c71b99128c8c4e940f84c4764b6e3954a1c9b871418cd11b99773f0fee`）。绿色包 270 个条目、解压 227.5 MB，含 `LiteCut.exe` 与 `tools\ffmpeg\ffmpeg.exe`，不含 `Config`。为不弹窗打扰未跑 `make-package.ps1` 的冷启动/空闲内存测量；已发布 Release 构建并实际执行了 ZIP 与 NSIS 安装包生成脚本。

### Known issues / 边界
- 顺序播放跨段会有约 36–57ms 的主动重缓冲停顿（不丢帧、不黑屏）；多视频轨同时换组、跨段时轨道数量变化未专门覆盖。
- 5 路不同源 4K60 同时播放仍超出本机解码聚合上限（沿用 v0.9.5 限制；同源同映射镜像有效）。
- 导出只复测 8s 截短；5min 长片导出未在本轮重跑；ETA 为估算，片尾可能高估 1–2s。
- 精确 seek 落定仍慢；冷启动/空闲内存未在本版重新测量；`main` 未合并，测试包仍在 `exp/gpu-proxy-encode`。

## Alpha_v0.9.5 — 2027-01-02（测试版，待用户验收）

> 分支 `exp/gpu-proxy-encode`：4K 级多层播放修复、导入提速与导出验证（未合入 main）。按用户要求先出测试包，用户验收通过后再决定是否合并。

### Fixed
- 多层播放：`PlaybackSession` 改为每视频层一条独立解码线程，旧单线程同步 `ReadFrame` 串行会卡死；同素材、同入点、同速度、同帧率映射的图层改为共享一路解码（帧镜像）。60s 实测：目标 2 层（3440×1440@60 主画面 + 1080p PiP + 真实音轨）0 丢帧/0 跳过、最大帧间隔 31.2 ms；5 层同源压力场景 0 丢帧/0 跳过、33.1 ms，音画无累积漂移。
- 导入素材箱：`ImportFilesAsync` 改为最多 4 个后台 worker 并行探测，完成后回 UI 落表；缩略图抽取串行并降为 `BelowNormal` 进程优先级；波形构建整体移出 UI 线程。4 个本地 4K60 文件入箱耗时 948/971 ms → 302–335 ms，导入期最长 UI 停顿 80/142 ms → 21–23 ms，导入后 106/203 ms → 25–27 ms。

### Verified
- 导出：目标双层工程 8s 截短，真实导出窗口走 `ExportService` → H.264 High 3440×1440@60 + AAC 48k stereo，8.00s / 480 帧；PiP 几何与源帧相关系数 0.9892，音频相对源偏移约 4.98 ms（<1 帧）。完整 5 分钟导出未跑。
- Release 构建 0 警告，全量测试 127/127。

### Known issues / 边界
- 5 路不同源 4K60 同时播放超出本机解码聚合上限，不保证 60fps（帧镜像只适用于同源同映射）。
- 精确 seek 落定仍慢；冷启动/空闲内存未在本版重新测量（未启动 GUI 测量，避免弹窗打扰）。
- `main` 未合并；本包为 `exp/gpu-proxy-encode` 的测试版。

## Alpha_v0.9.4 — 2027-01-01（测试版）

> 分支 `exp/gpu-proxy-encode`：M6 完成度补全（旋转、呈现回退、预热点、空闲释放、后台让路、兼容矩阵）。测试版 Release 标 `prerelease:true`。

### Added
- M6 旋转元数据：`MediaProbe` 解析 displaymatrix → `Asset.RotationDeg` → `PlaybackClip.RotationDeg`；MF 路径 `SceneCompositor` UV 旋转 + 90/270 宽高互换（rot90/rot180 对照 ffmpeg autorotate 通过，相关 0.95/0.96）。
- M6 呈现回退：`IScenePresenter` / `WriteableBitmapPresenter`（staging 读回 → `WritePixels`）；`D3DImage` 构造失败自动软呈现（`native-presenter-fallback`），前缓冲不可用切换（`native-presenter-switch`）；`LITECUT_PRESENT=wbm` 可强制。
- M6 预热会话：`PlaybackController.Prepare` 在播放头预建会话（防抖）；Play 命中 PreparedSession 直接起时钟（热起播 ≤42 ms，实测 40/42 ms）；scrub 后 Play 复用 in-flight seek（35 ms）。
- M6 停播 30 s 空闲释放预热会话（`ReleaseIdle` → 回旧逐层静帧路径）；波形构建让路：播放时取消构建（`waveform-yielded`），停播后续跑完成；代理转码播放时挂起（沿用已有）。
- M6 兼容/回退矩阵：VFR / MKV / 10-bit（MPEG-2 8-bit NV12 可播，HDR 色调映射未做）/ mf-sw / ffmpeg 回退，见 plan §24。

### Fixed
- 逐帧步进 `UsToFrameRounded`（Timecode.cs），60 步逐帧只剩 6 次合并 seek。
- 预热点：Buffering 中不重发 in-flight seek（`RequestedTargetUs`）。

### Known issues（不计通过）
- seek 精确帧落定仍慢（约 0.9–4.7 s 量级；A5 ≤200 ms 未达）；多图层偶发长缓冲未定位。
- 设备丢失/多显卡专门用例、HDR 色调映射、空隙/离线/选框/HiDPI 专用对照未做；锁屏/RDP 前缓冲不可用未在真机验证。
- 冷启动本次 1829/1445/1514 ms（最大 1829 < 2 s）；空闲 WS 204.7 MB / Private 188.4 MB。
- 打包：green 99,501,468 B / setup 69,749,577 B。

## Alpha_v0.9.3 — 2027-01-01（测试版）

> 分支 `exp/gpu-proxy-encode`：播放引擎重做（`docs\PLAYBACK-ENGINE-PLAN.md` M0–M6 部分达成）。测试版 Release 标 `prerelease:true`。

### Added
- 原生播放引擎（M0–M3）：Media Foundation 硬解（`mf-hw`，失败回退 `mf-sw`/FFmpeg 管道）→ D3D11 VideoProcessor ↔ D3D9Ex 共享面 → D3DImage → PreviewSurface；`PlaybackController` 接入（`LITECUT_PLAYBACK_ENGINE=legacy` 可强制旧路径，失败自动回退旧帧泵）。
- 播放会话 `PlaybackSession`（queueDepth 12、prebuffer 8、帧 PTS 调度与丢帧策略）。
- M4：WASAPI 共享模式音频输出 + `ffmpeg` 连续 PCM（s16le 48k stereo）；`WasapiAudioClock` 作主时钟（`IAudioClock` 位置按其 `GetFrequency()`=384000 换算）；seek 时重建音频管线；无音频回退 QPC 时钟。
- M5：D3D11 场景合成——多视频层 + `TransformState`（位置/缩放/旋转/不透明度）+ 图片层 + 文字层，经自写 HLSL 预乘 alpha src-over 叠到一张 BGRA8 输出纹理。
- M6（部分）：暂停保留同一 GPU 场景帧；暂停态定位走同一原生会话（`SeekPausedStill`）；`playback-stats` 每 10 s 一条统计日志。

### Fixed
- 4K60 硬解预览「往回抽」：MF 解码输出 `IMFDXGIBuffer`/`IMFSample` 过早释放，切片被解码器回收复写；`VideoFrame` 持有到 Dispose。
- 持帧引入的 seek 死锁（`_seeking` 标记 + 先释放队列/Shown 再取 `_codecGate`）。
- 音频时钟被 `RealFrames` cap 夹住导致的 seek 后位置急冲。

### Known issues（不计通过）
- seek 精确帧落定仍慢（2.5–4.7 s 量级；A5 ≤200 ms 未达）；多图层偶发长缓冲未定位。
- 预热点、后台任务让路、设备丢失/多显卡/旋转/VFR/10-bit 回退用例、`WriteableBitmap` 回退、空隙/离线/选框/HiDPI 专用对照未做。
- 本机冷启动实测 2212/1738/1751 ms（复测 2183/1794/1740 ms），最大 > 2 s SPEC（Alpha_v0.9.2 为 1154/953/939 ms），待查。

## Alpha_v0.9.2 — 2026-12-28（测试版）

> 按用户规则「试验性功能 / 改底层结构先测的版本 = `Alpha_` + 对应正式版版本号」命名；测试版 Release 标 prerelease，只保留最新 3 版。

预览代理体验改造（I-120 / GitHub #2），默认预览来源改为**原画**。

### Changed
- **预览来源 = 原画（默认）｜某个代理预设**：取消预览框下「预览画质（自动/高/中/低）」与设置页的旧表单，两处共用同一份 `Preferences.ProxyPresets` 清单；旧 `preview.quality` 值一次性迁移（auto→原画，high/medium/low→1080p/720p/540p）。
- **设置页预览代理照皮肤/语言**：列表点选即生效，新建/改名/改规格/删除即时保存并广播刷新；**鼠标拖动行直接排序**（`Alt+↑/↓` 兜底）；原画固定第一不可删；显示代理占用、可打开代理文件夹、可清理未使用代理。
- **快捷栏即时同步**：下拉列出「原画」+ 按设置顺序排列的预设名；设置一改，快捷栏、队列、预览（含播放中）立刻刷新并保持当前选择。
- **导入不再同步转码**：去掉模态代理进度框；只有选了代理预设且素材确实需要时才在**后台单并发按需生成**（时间线在用/近播放头的优先）；播放时自动挂起转码、停止后续跑，可取消；状态栏显示进度/失败/跳过/完成；成功后立刻换源刷新，失败回退原画。
- **跳过无意义转码**：素材本身为 8-bit H.264 且尺寸、帧率不超过所选预设时直接用原画，不生成代理。
- **代理文件名带规格** `{assetId}-{w}x{h}@{fps}.mp4`：改预设规格后旧代理不会被误用，自动按新规格重建；新增「清理未使用代理」（`ProxyService.CleanupUnused`）。
- **播放/暂停一致**：代理与原画分别按解析出的画布尺寸渲染（代理 = 预设规格按源比例偶数适配；原画上限 1920×1080 按比例适配）；`VideoPumpPolicy.BuildArgs` 去掉 `pad=`，直接等比缩放（保留 I-121 修法）。
- **`MediaProbe`**：修复视频像素格式解析（h264 带两组括号时识别出 `yuv420p`），`ProxyPolicy` 才能可靠判断是否跳过转码。

### Tests
- 构建 0 警告；全量测试 **118/118**（新增 `PreviewSourceTests` 4 例：规则、解析器、规格文件名与清理、真实 ffmpeg 端到端 2580×1080→1280×536 代理）。
- 产物：`dist\LiteCut-Alpha_v0.9.2-win-x64-green.zip` 99,445,474 B（SHA256 `ae1d28207d0aa04e8d1feccca767daffa503bf4b7b939163a45123d1f8736a05`）；`dist\LiteCut-Alpha_v0.9.2-win-x64-setup.exe` 69,716,168 B（SHA256 `67831a9eff975cd531ffd2bd9ad9e2bcf0de6e3c026e1a4ec0e15790c5b9e2fe`）；冷启动 1154 / 953 / 939 ms；空闲 WorkingSet 177.3 MB / Private 133.6 MB。
- 未验证：桌面 GUI 手测（设置页拖动排序、快捷栏同步、切源播放、后台生成提示）等用户安装 `Alpha_v0.9.2` 验收；#2 的 4K 原画首播顿挫、音频主时钟/PTS 调度未做。


## v0.9.1-12201505 — 2026-12-20

> 命名：这是 v0.9.1 的小修复，原拟版本号 v0.9.2；用户定为「小修复不升版本号，原版本号加 `-MMDDHHMM` 尾缀」，故改名 v0.9.1-12201505（12-20 15:05）重打包，v0.9.2 的 tag/release 已撤回。

修复用户反馈的「按下播放后 2580×1080 画面瞬间缩小」（I-121）。

### Fixed
- **I-121**：暂停预览走 `FrameService.ExtractAsync`（`scale=W:H:force_original_aspect_ratio=decrease`，无补边），位图就是素材比例（2580:1080 = 2.389）；播放帧走 `VideoPumpPolicy.BuildArgs` 的固定 1280×720 画布并被 `pad=` 补成 16:9，`PreviewSurface.OnRender` 按位图的 `PixelWidth/PixelHeight` 调 `LayerGeometry.Fit`，暂停得 2579×1080、播放只得 1920×1080（宽度小 25%，且补边位图里实际内容只有 1280×536）。新增 `VideoPumpPolicy.FitFrameSize(width, height, contentWidth, contentHeight)` 按素材比例适配泵画布上限并取偶数（中 1280×536 / 高 1920×804 / 低 854×356；竖屏 1080×1920 → 404×720；16:9 源不变；未知尺寸兜底 = 原上限），`MainWindow.EnsurePlaybackVideo` 改用之；`BuildArgs` 的 scale/pad 不变。
- 打包脚本 `scripts\make-package.ps1`：测量前检测到 LiteCut 已在运行（单实例互斥会让测量进程秒退）时跳过冷启动/内存实测并警告，关闭实例后可 `-MeasureOnly` 补测。

### 实测（2026-12-20）
- 构建 0 警告 0 错误；全量测试 **114/114** 通过（3.7 s；新增 I-121 回归）。
- 真实 ffmpeg 8.0.1：旧画布 1280×720 内容只在行 92..627（上下黑条）；新画布 1280×536 内容行 0..535 铺满。真 `PlaybackVideoPump`（引用真实 App 程序集）50 s 起播 520 ms 内 8 帧 1280×536、30 fps 节拍、无 stderr。真实 `LayerGeometry.Fit`：暂停 2579.3×1080，修后播放 2579.1×1080（修前 1920×1080）。
- 绿色包 `LiteCut-v0.9.1-12201505-win-x64-green.zip` 99,428,647 B（94.8 MB）；安装程序 `LiteCut-v0.9.1-12201505-win-x64-setup.exe` 69,680,907 B（66.5 MB）；`dist\SHA256SUMS.txt` 已同步。
- 冷启动墙钟 1321 / 1116 / 1074 ms（max 1321，<2 s）；空闲 WorkingSet 163.4 MB / Private 127.8 MB（<300 MB）——15:07 按新命名重打包时用户已关闭 LiteCut，测量成功（首次打包时 PID 32200 在运行，脚本按检测跳过并警告）。**未测**：桌面安装版 GUI 复测等用户装 v0.9.1-12201505。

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
