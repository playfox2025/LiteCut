# 播放引擎重做计划（PR / Mercury 式：解码、像素、时钟、显示一次做对）

> 状态：**计划稿，未实施**（2026-12-31）。所在分支 `exp/gpu-proxy-encode`（自 main `b386854` / `Alpha_v0.9.2` 起）。
> 关联：GitHub #2（4K 首播顿挫、疑似音画不同步；导入耗时/代理已由 I-120 `Alpha_v0.9.2` 处理）、`docs\PREVIEW-PROXY-PLAN.md`（已实施）、`docs\SPEC.md` §3.5（播放状态机、时钟目标）。
> 完成后按测试版规矩发 `Alpha_v0.9.3`（prerelease，自动留最新 3 个测试版）交验收。

## 0. 一页结论

不做「先转码再看」的 GPU 代理，也不在旧 ffmpeg 管道上继续换阈值；把播放做成一套与导出完全分开的**原生播放引擎**：

- **解码**：Windows 自带的 Media Foundation + D3D11VA 硬件解码，解码出的 NV12 帧直接是显存里的 `ID3D11Texture2D`；失败退 MF 软件解码，再退旧的 ffmpeg 管道（仅兜底）。
- **像素/合成**：D3D11 做 NV12→RGB、色彩矩阵、缩放、每层的位移/缩放/旋转/透明度，按轨道顺序把 视频 / 图片 / 文字 全部合到一张 BGRA8 合成表面；文字层只在内容变化时由 WPF 栅格化成纹理并缓存。
- **显示**：合成表面经 D3D11 共享句柄 → D3D9Ex → WPF `D3DImage` 一次呈现；WPF 只画选框和手柄。不可用时退 `WriteableBitmap` 拷贝路径。UI 线程不碰解码、缩放、颜色转换、逐帧拷贝。
- **时钟**：有音频就是**音频设备时钟**做主（WASAPI 共享模式 + `IAudioClock`），视频按 PTS 追它；无音轨用 QPC 锚点。落后 > 100 ms 丢帧追新，没帧就保持上一合成帧、绝不推进假时间。
- **防顿挫**：停播/跳转落定后为播放头**预建会话**（解码器已开、第一帧已解、音频已预缓冲）；按下播放后**预卷 0.5 s**（8~16 帧）再启动时钟。首帧在起播前就在屏幕上。
- **让路**：播放期间代理转码、波形等后台任务挂起/降优先级，播放结束恢复；导出前暂停播放的现有规矩不变。
- **硬指标**：原画 4K60 顺播（不依赖代理）；预热命中起播 ≤150 ms、冷起播 ≤300 ms；全程音画差 ≤1 帧、10 分钟不漂移；跳转 ≤200 ms 恢复；空闲内存 <300 MB、包体 <300 MB 不涨。

**约束变更（只在本分支生效，验收通过后改 HANDOFF/SPEC）**：原「只调用外部 ffmpeg（不引入解码/编码库）」扩为——**播放链路允许调用 Windows 自带的 Media Foundation / Direct3D 11 / WASAPI**（系统组件，手写 P/Invoke/COM 互操作，不加 NuGet 包、不新增第三方 dll）；ffmpeg 仍负责导出、代理、音频混音解码、波形与兜底解码。

---

## 1. 现状：为什么旧路修不到底

当前链路（`Alpha_v0.9.2`）：

```
Play(playheadUs)
 ├─ PlaybackController：33 ms DispatcherTimer；elapsed = Math.Max(墙钟, waveOut 位置)   （PlaybackController.cs:141-165）
 ├─ AudioPlayer：每次 TryStart 起一个 ffmpeg -filter_complex 混音 → s16le 48k stereo pipe → waveOut 6×16KB（≈512 ms）   （AudioPlayer.cs:75-169）
 └─ MainWindow.EnsurePlaybackVideo → PlaybackVideoPump：起 ffmpeg -ss … scale → rawvideo bgra pipe
        读取线程按「帧号×间隔」Sleep 节拍 → BitmapSource.Create（CPU 拷贝）→ Dispatcher.BeginInvoke → PreviewSurface.SetMedia
        （PlaybackVideoPump.cs:71-103；MainWindow.xaml.cs:1406-1501；VideoPumpPolicy.cs:17-24；pump.Start(..., fps:30)）
 暂停/拖动：FrameService.ExtractAsync 每次另起 ffmpeg 抽 PNG → WPF BitmapSource；PreviewSurface 用 WPF DrawingContext 逐层 DrawImage/文字
```

每一条都是「能跑」级别的妥协，叠在一起就无法达标：

| 症状 | 直接原因 | 为什么补丁修不掉 |
|---|---|---|
| 4K 首播顿一下 | 按下播放才起 ffmpeg；`-ss` 要从关键帧回溯并解码到目标；读线程按 30fps 帧号节拍（`VideoPumpPolicy.Decide`），没有预卷 | 进程启动 + 关键帧回溯 + 首帧穿过 pipe 的时间，怎么调阈值都在 |
| 疑似音画不同步 | `Math.Max(墙钟, 音频位置)`：墙钟几乎永远更大，实际是**墙钟驱动播放头**；视频 pump 又按自己的 `Stopwatch` 起算，两者没有共同时间原点；`Starting` 只是等 30 ms（PlaybackController.cs:144） | 没有音频主时钟、没有 PTS、没有起播对齐点，改 `Math.Max` 也只是换一个错 |
| 解码帧路太长 | 解码 →（ffmpeg 内 scale 到固定 ≤1080p 画布）→ rawvideo BGRA 过匿名管道 → .NET 读满帧 → `BitmapSource.Create` 拷贝 → WPF 再位图缩放 | 4K60 BGRA 仅数据量就 ~2 GB/s；管道 + 两次 CPU 拷贝，GPU 白等 |
| 每次播放/换层重建解码器 | `EnsurePlaybackVideo` 每 33 ms 复查；尺寸/来源/剪辑变了就 `Stop` + `Start` 新 ffmpeg | 没有常驻会话；切层/切剪辑都重新付费 |
| 暂停与播放两套画面来源 | 暂停走 PNG 抽取、播放走 pump，二者尺寸口径不同（I-121「画面瞬间缩小」即此类） | 两套渲染器必然有口径差；要一个合成器 |
| 白白丢画质/帧率 | 原画也先缩到 ≤1920×1080 画布、固定 30 fps 出帧（`SourceCanvasSize`/`pump.Start(...,30)`） | 上限写死；而真实预览面板只有 ~1000 px 宽，缩放应在 GPU 按面板像素做 |

**GPU 重编码代理的实测（2026-12-29，本分支调研，同机、取素材前 60 s）**：

| 素材 | 目标 | x264（CPU） | NVENC（GPU） |
|---|---|---|---|
| 4K60 H.264 8-bit（Nanatsukaze） | 1080p30 | 28.6 s | 26.7 s（几乎白干，而且码率还大了近一倍） |
| 4K25 H.264 93.9 Mbps（C0135） | 1080p30 | 14.0 s | 9.2 s |
| 2580×1080@60 HEVC 8-bit（Replay） | 1920×804@60 | 22.0 s | 4.6 s（唯一大赢） |

重编码还有转码等待、磁盘占用、画质损失，且 PR 并不靠「先转码」来放原画。**结论：放弃把 GPU 重编码代理当解法**；分支名保留不改，方向改为 GPU 原生播放。I-120 的按需代理队列保留，作为弱机/高码率/不愿解码原画时的可选加速，不再是原画顺播的前置条件。

---

## 2. 目标与硬指标

### 2.1 体验目标

1. **原画顺播**：1920×1080 及以下预览画布不再固定上限，源 4K/60 直接解、GPU 缩放到预览面板物理像素；不要求先生成代理。
2. **起播即画面、即声音**：首帧在按下播放前已合成到屏幕（预热）；按 Play 后时钟直接走。
3. **音画锁定**：显示的都是「音频时钟此刻该显示的 PTS 帧」；不靠墙钟凑。
4. **跳转/拖动不崩不黑**：播放中 seek 保持 `playing`；暂停拖动 ≤15 fps 出草图帧，松开后落定到准确帧（预热就绪）。
5. **一个渲染器**：暂停、拖动、播放都用同一套 GPU 合成，不再出现两种尺寸口径。
6. **出错有路可退**：硬解不可用/不支持的格式自动换后端并在日志留原因；只有全部失败才进 `error` 卡片（SPEC §3.5）。

### 2.2 硬指标（验收用，全部要可量化、留证据）

| 编号 | 指标 | 门槛 |
|---|---|---|
| A1 | 预热命中起播（按 Play → 新画面呈现且音频出声） | ≤ 150 ms（目标值；冷起播 ≤ 300 ms，对应 SPEC §3.5 `starting` 窗口） |
| A2 | 首播无停顿 | 起播后前 3 s 内不出现 >100 ms 的帧间隔空洞 |
| A3 | 音画差（显示帧 PTS − 音频时钟，全片抽样/每帧统计） | 平均 \|Δ\| ≤ ½ 帧；最大 \|Δ\| ≤ 1 帧；连续播放 10 分钟漂移 ≤ 1 帧 |
| A4 | 丢帧率（预热完成后的稳态窗口，按 `SPEC.md:480` 口径记录） | 4K60 H.264、2580×1080@60 HEVC 原画各播 60 s：丢帧 < 0.5%，无 >100 ms 卡顿 |
| A5 | 播放中跳转 | 目标帧出现并续播 ≤ 200 ms（SPEC R5），状态仍为 playing |
| A6 | 主进程 CPU / GPU 开销 | 同一 4K60 素材：新引擎主进程 CPU 时间较旧路径下降 ≥ 50%；硬解路径无每帧 CPU 像素拷贝 |
| A7 | 内存/包体/启动 | 空闲 WorkingSet <300 MB（现有 177 MB 左右），包 <300 MB，冷启动 <2 s 不放宽；100 次跳转后内存/句柄无持续增长 |
| A8 | 兼容与回退 | 兼容矩阵内全部通过或明确走了哪级回退并记录原因；不崩溃、不静默黑屏 |

---

## 3. 总体架构

```
UI 线程（WPF Dispatcher）
  MainWindow / PlaybackController(对外接口保留)
     │ Play/Pause/Seek/配置改变
     ▼
PlaybackEngine（一个进程只有一个，持有 D3D11 设备、屏幕呈现器）
  └─ PlaybackSession（预热/播放/暂停共用；一次对应一个起点）
       ├─ PlaybackSnapshot（Core 纯逻辑：图层表、clip→source 映射、音频段）
       ├─ MasterClock：AudioClock(WASAPI) | QpcClock
       ├─ VideoLayerDecoder ×N（各自线程）：解码后端 + 有界帧队列（8~16）
       ├─ AudioPipe：ffmpeg 混音解码 → PCM 环（预卷 120~240 ms）→ WASAPI 输出
       └─ 渲染循环（CompositionTarget.Rendering / vsync 对齐）
            Scheduler：clock → 每层取 PTS 帧（丢过期/保持上一帧）
            GpuCompositor：VideoProcessor 转色+缩放+变换+合成 → 场景纹理（BGRA8）
            Presenter：D3D11 共享纹理 → D3D9Ex → PreviewSurface 的 D3DImage
```

### 3.1 `PlaybackSnapshot`（Core，纯逻辑）

- 从 `ProjectDocument` 在某一时刻编译：序列宽高/帧率、可见图层（轨道序 → z 序）、每个 clip 的 `TimelineIn..Out`、`SourceIn`、速度（A10 speed 暂保持现语义，不变速渲染）、变换/文字快照、素材路径与来源（原画/代理由 `PreviewSourceResolver` 决定，回退路径由它给出）、音频段（复用 `SequenceComposition.BuildAudioMix` 的输入计划）。
- `Clip→Source` 映射沿用 `SequenceComposition.SourcePosition` 口径，统一成 `TimelineUsToSourceUs(snapshot, layer, timelineUs)`；所有后端只消费 snapshot，不直接读 `ProjectDocument`，保证一次会话内口径稳定。
- 文档变更（编辑/撤销）→ 旧 snapshot 作废，新会话按当前播放头重建（播放中就同位置重起，保持 `playing`）。

### 3.2 `IVideoDecoder` 三个后端（详见 §5）

同一个接口（`Open` / `ReadNextFrame` / `Seek` / `Dispose`；帧带 `SourcePtsUs`、尺寸、色彩参数、`ID3D11Texture2D` 或回退字节缓冲）：

1. **MF 硬解（首选）**：Media Foundation `IMFSourceReader` + `IMFDXGIDeviceManager`，输出 NV12、帧留在显存（`IMFDXGIBuffer` → `ID3D11Texture2D` + subresource）。
2. **MF 软解**：同接口，系统内存样本（RGB32/NV12）→ 上传一次到 D3D11 纹理；适用于「容器/编码 MF 认，但本机无硬解 MFT」。
3. **ffmpeg 管道兜底**：把现有 `PlaybackVideoPump` 改造为按 PTS 出帧的后端（ffmpeg 仍可试 `-hwaccel auto` 但结果要 hwdownload，不寄予厚望）；仅当 MF 打不开该文件（如 MKV/WebM、无 VP9/AV1 扩展等）时使用。

后端选择逐文件尝试并缓存结果，记 `decode-backend={mf-dxva|mf-sw|ffmpeg} reason=…`。

### 3.3 时钟（详见 §4）

- **有音频**：`AudioClock`。WASAPI `IAudioClient`/`IAudioRenderClient` 输出 48 kHz 立体声 16-bit PCM（与现重建的混音一致），位置用 `IAudioClock::GetPosition` 采样 + QPC 在采样点间外推，单位微秒；时钟原点 = 音频设备真正开始出声的锚点。
- **无音频/全静音**：`QpcClock`，以第一帧呈现时刻为锚点。
- 所有时刻是 **session 时间** = `timelineUs − startUs`；显示帧的 `ptsSessionUs` 由解码帧的源 PTS 经 snapshot 映射而来，绝不用帧号推算。
- 播放头 `PositionUs` 只做 UI 展示（≤30 Hz 通知），真相始终是时钟。

### 3.4 会话预热（预建）与预卷

- 停播/跳转松开/打开工程后，防抖 150 ms 为播放头建 `PreparedSession`：开解码器、定位到目标、解出目标帧及后续 0.5 s 帧入队、启动音频解码并预填 120~240 ms PCM；此时把目标帧合成并呈现（暂停画面直接来自同一合成器）。
- 按 Play：若 `PreparedSession.StartUs == playheadUs` 且 snapshot 仍有效 → **直接启动时钟**（音频设备 Start；视频从队首按 PTS 追）。否则立即重建（冷起播目标 ≤300 ms，先把目标帧呈现出来再等时钟）。
- 预卷深度：视频 8~16 帧（默认 12，显示 0.5 s@24、0.2 s@60；可按显存预算自适应），音频 120 ms 起。
- 预卷只在此会话生命周期内保留；停播超时（如 30 s）或换工程/编辑释放解码器以省内存；同时只保留 1 个预热会话。
- 跳转：`Seek(newUs)` 丢弃队列，`Flush` 各解码器并 `SetCurrentPosition(sourceUs)`（音频重建 ffmpeg 进程/预缓冲），预卷后在同一时钟原点重启——`playing` 状态不中断；显示保持上一个合成帧直到新帧就绪。目标 A5 ≤200 ms。
- 拖动播放头：复用当前（或临时）会话的解码器做 scrub，节流 ≤15 fps，只解码到展示尺寸并合成；松开后按落点重新预热。旧的「每次抽 PNG 起 ffmpeg」只在兜底后端下保留。
- 暂停：停止时钟与音频设备输出（不销毁解码器/队列），保持当前呈现帧；再播走热启动，无需重建。应用失去焦点照常播放（SPEC §3.5）。

---

## 4. 调度器与音画同步（Core 纯逻辑可单测 + 引擎里的执行）

### 4.1 选帧规则（每层独立，合成时间相同）

```
now = clock.PositionUs           // session-relative µs
drain queue: 队首帧 ptsSessionUs + dur ≤ now  → 过期；若 now − pts > 100ms 则计 dropped 并丢弃（SPEC:480）
候选 = 队列里最大的 ptsSessionUs ≤ now + halfFrame 的帧（通常就是队首）
无候选且队列空/只有未来帧 → 保持上一次合成里该层的帧（成立即最后一帧），计 late（连续 late 才记）
该换帧时：用候选帧替换该层纹理；合成并 Present 一帧（即使只有一层变化）
```

- 正常 24/25/30/60 fps 素材：每帧显示时长 = 到下一帧 PTS 的间隔（首帧用流帧率/时长估）；VFR 直接按真实 PTS。
- 迟到阈值：`dropThresholdUs = 100_000`（SPEC 原文），另可按帧间隔微调并写日志；迟到但未超阈值且队列有更新的帧，直接取最新 ≤now 的那帧，不上屏旧帧。
- 只在需要时合成/呈现（新帧到达或时钟越过换帧点）；不空转 33 ms 重画同一张图。
- 速度策略：严格按时钟；丢帧只丢视频，绝不停音频时钟/不暂停解码线程（让队列由解码线程自行阻塞背压）。

### 4.2 音频为主时钟（必须改掉的两处旧逻辑）

- `PlaybackController.OnTick`：`Math.Max(clockUs, audioUs)` → 改为 `clock = audioUs`（有音频且设备运行）。音频欠载（环形缓冲空、设备停顿）时时钟**停住**而不是让墙钟继续跑，视频跟着停（保持上一帧），环形缓冲补满恢复——绝不出现「画面越跑越远」。
- 起点对齐：音频先预缓冲 120 ms+，`Start()` 调用时刻记 `t0`；`AudioClock.PositionUs = playedFrames/48000`（`IAudioClock::GetPosition` 含设备延迟修正），首帧在 `Start()` 前已经呈现为 0 时刻帧；视频选帧用同一 session 原点。这就是「预卷」消除首帧 A/V 错位的机制。
- 音频混音继续用 ffmpeg `SequenceComposition.BuildAudioMix`（多轨混音、clip volume、fade 已正确），但要**输出整段连续的 48 kHz 立体声 PCM（空隙补静音）**，让时钟跨剪辑/空隙不断；空隙画面黑场但时钟照走。
- 静音但仍有音频轨：设备照常输出静音流（时钟仍走）；完全无音频轨才用 QPC。
- 若 WASAPI 初始化失败：退回现有 waveOut（仍作主时钟）并记日志；仍失败则转 QPC + 视频无声（按 SPEC 是否进 error 沿用现行为，测试锁定）。

### 4.3 帧队列（背压）

- 每层一个有界 SPSC 队列（容量可配 8~16）。解码线程：`队列满 → 等空间（带取消/暂停）`；调度器消费后释放槽位。暂停/跳转/停止用 `CancellationToken` 立即唤醒等待者。
- 帧生命周期：从解码器拿到 `IMFSample`/纹理后引用计数持有，直到被新帧替换才释放/回池；纹理池按尺寸复用，避免每次分配。
- 队列目标：稳态至少 8 帧（≈0.13~0.5 s 视帧率），预卷阶段先填到 12 帧再启动时钟。

---

## 5. 解码后端（Media Foundation + D3D11VA）

### 5.1 MF 硬解路径

- 互操作手写（`src\LiteCut.App\Interop\MediaFoundation.cs` 等）：`MFStartup`；`MFCreateDXGIDeviceManager` → `ResetDevice(ID3D11Device)`；`MFCreateSourceReaderFromURL`；在 `IMFSourceReader` 属性上设置 D3D Manager；视频流 `SetCurrentMediaType` 为未压缩 NV12（`MFVideoFormat_NV12`），开启视频处理（SourceReader 的高级视频处理/VideoProcessor MFT）；循环 `ReadSample`，检查 `MF_SOURCE_READERF_*` 标志，每个 `IMFSample` 的时间戳即 PTS（100 ns → µs），产物为 `IMFDXGIBuffer` → `GetResource` 得 `ID3D11Texture2D` + subresource。
- 尺寸/旋转：解码输出原生（或 VP 直接输出到我们的预览画布尺寸，M0 实测哪种稳用哪种）；显示矩阵来自 `MediaProbe` 的 rotate 字段，统一在合成变换里应用（M3 前用测试片确认 MF 是否已自动应用旋转，避免转两次）。
- 色彩：NV12 → BGRA 用 `ID3D11VideoContext::VideoProcessorBlt`，显式设置输入色彩空间（BT.601/709/2020、limited/full range 由 MF 媒体类型或 ffprobe 给出）；HDR/10-bit 第一版不做，走 MF 软解/ffmpeg 兜底并记日志（列为已知限制）。
- `Seek`：`IMFSourceReader::Flush` + `SetCurrentPosition`（`GUID_NULL`/µs 位置），再用 `ReadSample` 解码丢弃到目标 PTS 以保证帧精确（精确 seek 路径，热点缓存）。
- 缓冲区/键帧策略：只按 PTS 消费，不假设 GOP 结构。

### 5.2 MF 软解路径

同 `IVideoDecoder`，不挂 D3D Manager / 或硬件 MFT 协商失败后 `MF_SOURCE_READER_DISABLE_DXVA` 类路径：系统内存样本（RGB32 最省事）→ `ID3D11DeviceContext::UpdateSubresource` 上纹理。用于「MF 能解但本机无硬解 MFT」的机器。要记录 `decode-backend=mf-sw`。

### 5.3 ffmpeg 管道兜底

- 仅当 MF `IMFSourceReader` 打不开/不支持该容器或编码（如 MKV/WebM、未装 AV1/VP9 扩展）时使用；接口抽象为按 PTS 出帧：给每帧打上 `起点源 PTS + 帧序/帧率` 的估计（VFR 不精确，日志注明 fallback）。
- 旧 `PlaybackVideoPump` 的进程管理与 `VideoPumpPolicy.BuildArgs` 保留给这一层；主路径不再起 ffmpeg 视频进程。
- 回退顺序：`MF 硬解 → MF 软解 → ffmpeg 管道 → Error（错误卡片，带日志入口）`；每一级切换只发生一次并缓存，不每次播放反复试探。

---

## 6. GPU 合成与呈现

### 6.1 设备与线程

- `D3D11Device`（`D3D11_CREATE_DEVICE_BGRA_SUPPORT`；用 `ID3D11VideoDevice` 的 VideoProcessor）由 `PlaybackEngine` 唯一持有；适配器与呈现用的 D3D9Ex 设备按 LUID 对齐（多显卡本本选同一颗；不同适配器共享句柄会失败 → 退 WriteableBitmap 呈现路径）。
- D3D11 立即上下文不是线程安全的：解码 MFT 使用自己的设备管理器线程；我们的合成只用渲染线程的上下文，跨线程调用加锁或各自 DeferredContext，规则写死在 `GpuDevice` 里。
- 设备丢失/锁屏/RDP 切换：`D3DImage.IsFrontBufferAvailableChanged` 重建呈现链，解码端 `ResetDevice`；失败则临时降级 WriteableBitmap（软件拷贝），恢复后升回。全部记日志。

### 6.2 每帧的合成管线（预览输出尺寸 = 面板物理像素等比适配，不超过序列分辨率；不再写死 1080p/30fps）

1. 清黑（或序列底色）到场景目标 RT（BGRA8，预乘 alpha），分辨率为预览画布 `renderW×renderH`（按面板 DIP × DPI 算，窗口缩放时重建 RT）。
2. 按层序（与 `SequenceComposition.VisualLayersAt` 相同顺序）绘制每个可见层：
   - **视频层**：解码 NV12 纹理 → `VideoProcessorBlt` 转 BGRA + 缩放到「该层未变换时的显示矩形」大小（或直接在合成着色器里做 YUV→RGB + 采样；M0/M2 先走 VideoProcessor 的成熟色彩路径）；再以 `TransformState`（X/Y/ScaleX/ScaleY/Rotation/Anchor/Opacity）为仿射矩阵用着色器贴到场景 RT（opacity 乘 alpha）。
   - **图片层**：现有 `LoadBitmap`（WPF BitmapSource，BGRA32）帧外只加载一次 → 上传纹理缓存 → 同一仿射绘制。
   - **文字层**：把 `PreviewSurface` 现有文字画法（字体/对齐/字距/行距/描边/背景/阴影）抽成 `TextLayerRasterizer`（WPF FormattedText/DrawingVisual → RenderTargetBitmap）输出 BGRA 位图，按 clip 文本状态哈希缓存纹理；状态没变就不重画。这样文字观感与现状一致，又只是 GPU 贴图。
3. 合成结果双/三缓冲场景 RT 池：一边画下一帧，一边把已完成帧交给呈现器；绝不在呈现器读取时覆盖。
4. Present：`D3DImage.Lock(); AddDirtyRect; SetBackBuffer(...); Unlock()` 在 UI 线程（句柄来自当前场景 RT 的共享纹理）；合成在渲染线程。
5. 预览画布外的留白用面板同色（保持现状），渲染分辨率只覆盖 stage 矩形。

### 6.3 呈现器 `D3DImagePresenter`

- D3D11 纹理带 `D3D11_RESOURCE_MISC_SHARED` → `IDXGIResource::GetSharedHandle` → D3D9Ex `CreateTexture` 打开共享句柄 → `GetSurfaceLevel` → `D3DImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, ptr)`。
- 已知限制/对策：WPF 软件渲染（如远程桌面禁用硬件渲染）时 D3DImage 可能不可用或慢 → 走 `WriteableBitmap`（staging 读回 → Write）；句柄跨适配器失败 → 同上回退；`IsFrontBufferAvailable` 变化 → 重建。
- 渲染循环用 `CompositionTarget.Rendering` 与显示器 vsync 对齐；每帧先读时钟，再决定是否有新候选帧（多数 vsync 不必重画）。禁止 UI 线程 `Thread.Sleep(1)` 定时器驱动画面。
- `PreviewSurface` 改造：媒体内容改由一个 `ImageSource`（D3DImage）绘制（`DrawImage` 保留原 stage Fit），选择框/手柄/文字编辑手柄等 WPF 叠加层不动；`TimeUs`/`SetMedia` 等旧接口先保留兼容层直到 M5 完成。

---

## 7. 音频引擎（保持 ffmpeg 混音，换输出与时钟）

- **解码/混音**：`SequenceComposition.BuildAudioMix` 继续生成 ffmpeg `-filter_complex`；新增「整段连续输出」：从 `startUs` 到序列尾，空隙补静音（anullsrc 或按段 pad），48 kHz、立体声、s16le pipe；仍由独立喂料线程读。
- **输出**：`WasapiAudioSink` — `IAudioClient` 共享模式（`AUDCLNT_SHAREMODE_SHARED`、`AUDCLNT_STREAMFLAGS_EVENTCALLBACK`），请求 48k/stereo/16-bit（引擎自动转换），事件线程按 10 ms 粒度从 PCM 环取数据给 `IAudioRenderClient`；预缓冲 120 ms 起（可调到 240 ms），欠载补静音并标记 stall。
- **时钟**：`IAudioClock::GetPosition`（played frames）+ QPC 外推 → `PositionUs`；`Play()` 前设备不启动（位置 0），`Start()` 后从 0 累计；暂停 `IAudioClient::Stop()` 保留已写缓冲的位置（恢复从暂停点续，或按工程惯例重建会话——M4 选定一种并测）。
- **事件**：首帧出声时刻、时钟重置、欠载 stall 记日志并可被调度器查询（stall → 视频等）。
- **失败回退**：WASAPI 不可用 → waveOut（现 `AudioPlayer` 保留为备胎，仍当主时钟）；都失败 → QPC + 无声，按 SPEC 现有 error 语义处理。
- 静音/音量/渐变继续由 `BuildAudioMix` 的 volume 滤镜负责，引擎不重生混音。

---

## 8. 与其它子系统的协调

| 子系统 | 现在 | 新引擎 |
|---|---|---|
| 代理队列 `ProxyGenerationQueue` | 播放时暂停/挂起 ffmpeg（`NtSuspendProcess`）、停止后续跑 | 引擎发出 `PlaybackActiveChanged` → 立即挂起/恢复（已有路径复用，验证播放期间不抢 GPU 解码/磁盘） |
| 波形/缩略图/其它后台 | 无统一调度 | 同一信号降低优先级或暂停；播放结束恢复 |
| 导出 | 导出开始自动暂停播放 | 不变；导出与播放不共用解码实例 |
| 拖拽时间轴/预览 | `RequestPreview` → 每次 ffmpeg 抽 PNG → `FrameService` | 引擎预览（scrub/prepared session）出同一合成器帧；旧 `FrameService` 仅兜底后端保留 |
| 属性面板/拖动预览手柄 | WPF 实时重绘 | 变换层参数变 → snapshot 失效/层缓存重画；手柄仍是 WPF 覆盖层 |
| 多图层文字/图片/变换 | WPF `PreviewSurface.OnRender` | §6 的 `GpuCompositor`（M5）；M3 先只接视频层 |
| 日志 | `playback-start/stop`、`video-pump-start` 等 | 新增 `playback-engine-*`、`playback-stats`（每 10 s 汇总 presented/dropped/late/av-lag/clock/backend）、`playback-seek`、`decode-fallback`；旧事件在兜底后端保留 |

---

## 9. 代码落点

新增（Core，纯逻辑、可被现有 `tests\LiteCut.Tests` 直接引用）：

- `src\LiteCut.Core\Playback\PlaybackSnapshot.cs`（图层/映射/音频段）
- `src\LiteCut.Core\Playback\PlaybackClock.cs`（`IClock`、`QpcClock` 数学部分、`AudioClockMath`）
- `src\LiteCut.Core\Playback\FrameQueuePolicy.cs`（有界队列、过期/丢弃判定，纯逻辑）
- `src\LiteCut.Core\Playback\PlaybackScheduler.cs`（now→每层选帧、丢帧、late 计数）

新增（App，Windows 互操作与引擎）：

- `src\LiteCut.App\Interop\MediaFoundation.cs` / `D3D11.cs` / `Dxgi.cs` / `D3D9.cs` / `Wasapi.cs`（手写 COM/P/Invoke，无 NuGet）
- `src\LiteCut.App\Playback\Engine\PlaybackEngine.cs`（对外门面：Configure/Prepare/Play/Pause/Seek/Stop/Dispose，事件）
- `src\LiteCut.App\Playback\Engine\PlaybackSession.cs`
- `src\LiteCut.App\Playback\Engine\IVideoDecoder.cs`、`VideoFrame.cs`（纹理句柄/ PTS/色彩/引用计数）
- `src\LiteCut.App\Playback\Engine\MfVideoDecoder.cs`、`FfmpegPipeVideoDecoder.cs`（旧泵改造成按 PTS 出帧）
- `src\LiteCut.App\Playback\Engine\AudioPipe.cs`、`WasapiAudioSink.cs`、`WaveOutFallback.cs`
- `src\LiteCut.App\Playback\Engine\GpuDevice.cs`、`GpuCompositor.cs`、`LayerTextureCache.cs`、`TextLayerRasterizer.cs`、`D3DImagePresenter.cs`、`WriteableBitmapPresenter.cs`

修改：

- `src\LiteCut.App\Playback\PlaybackController.cs`（变薄：状态机+事件，委托 Engine；对外 `PositionUs/StateChanged/AudioError/...` 兼容）
- `src\LiteCut.App\MainWindow.xaml.cs`（`EnsurePlaybackVideo/StartPlaybackVideo/StopPlaybackVideo` → Engine 调用；`OnPlaybackPosition`；预热触发点；proxy 队列让路）
- `src\LiteCut.App\Preview\PreviewSurface.cs`（接入 D3DImage 画面源；保留手柄/选择框；旧 OnRender 媒体绘制改到合成器）
- `src\LiteCut.Core\Media\SequenceComposition.cs`（BuildAudioMix 连续输出/补静音；映射函数；`VisualLayersAt` 供 snapshot）
- `src\LiteCut.Core\Media\VideoPumpPolicy.cs`（仅兜底后端保留；注释改为 fallback）
- 测试：`tests\LiteCut.Tests\PlaybackTests.cs` 等改写并新增纯逻辑测试；可选 `tools\PlaybackBench\` 无窗口基准（不一定是 slnx 成员）

退役/保留：`PlaybackVideoPump` 作 `FfmpegPipeVideoDecoder` 的内部进程管理保留；`FrameService.ExtractAsync` 仅兜底/导出缩略图用；`ProxyDialog.xaml/.cs` 等无关项不动。`LiteCut.Core` 目标框架仍是 `net10.0`（新增纯逻辑不引入 WPF）；`LiteCut.App` 仍 `net10.0-windows`，**不加任何 PackageReference**。

---

## 10. 分阶段实施（同一引擎的组成部分，按依赖顺序；不设「先凑合版」）

> 每阶段都要求：`dotnet build LiteCut.slnx -c Release` 0 警告 + 全量测试通过（旧测试不得删/降标准；确需改语义的用例重写并写明理由）。新引擎在分支上推进，旧 `PlaybackController` 路径作为开关兜底，默认切到新引擎在 M3 完成时。

**M0 — 最大风险先验证（技术验证 spike）**
- 手写最小互操作：MF 启动 → `IMFSourceReader` + D3D manager → 从 4K HEVC 2580×1080@60 与 4K60 H.264 各读 200 帧 NV12 `ID3D11Texture2D`，量：是否硬解、首帧耗时、稳态读帧 fps、队列深度 12 时是否稳定。
- 最小 WPF 窗口：D3D11 → 共享句柄 → D3D9Ex → `D3DImage` 显示能拿到的一帧（含设备丢失重建）；再量 `VideoProcessorBlt` NV12→BGRA 的耗时与颜色正确性。
- 出口：两条素材至少一条跑通硬解+呈现，另一条给出原因（回退路径）；记录数字进 `.out\evidence\playback-engine\m0.md`。若 MF 硬解在任一目标上不可行，立刻在计划里改选（例如改自管 D3D11VA + ffmpeg 共享库），但先拿数据再改。

**M1 — 纯逻辑层 + 单测（Core）**
- `PlaybackSnapshot`、`PlaybackScheduler`、`FrameQueuePolicy`、时钟数学：假时钟 + 合成帧，覆盖：正常 24/25/30/60、VFR PTS 跳变、迟到 <100 ms 保持/≤100 ms 丢帧、无帧 late、空隙黑场、无音频 QPC、音频 stall 停走、seek 后重置、预卷就绪判断、场景边界（首帧晚于 0、PTS 乱序/重复）。
- 出口：新增单测全绿；现有 118 例全绿。

**M2 — 解码后端与会话（无窗口）**
- `MfVideoDecoder`（硬/软）、`FfmpegPipeVideoDecoder`（PTS 版）、纹理池、`PlaybackSession` 的读帧/队列/seek/取消；`tools\PlaybackBench` 控制台：以真实时钟跑 60 s，输出 JSON：`p50/p95/p99 decode-to-queue`、`dropped`、`late`、`stall`、`seek ms`、后端。
- 出口：4K60 H.264 与 2580×1080@60 HEVC 原画（1180p 以下预览画布）稳态丢帧 <0.5%、seek ≤200 ms；无句柄/纹理泄漏（循环 100 次 seek 资源平稳）。

**M3 — 接入 App（先单视频层，端到端）**
- `GpuDevice` + `VideoProcessor` 单层合成 → `D3DImagePresenter` → `PreviewSurface`；`PlaybackEngine`/`PlaybackSession` 接管 `Play()`/`Pause()`/`Seek()`；预热触发、预卷、起播对齐；`PlaybackController` 门面保留兼容；开发开关 `LITECUT_PLAYBACK_ENGINE=legacy|native`（native 默认）。
- 出口：真机窗口播放 4K60 H.264 与 2580×1080@60 HEVC 原画不靠代理（可先用 .tmp 测试片/用户素材；GUI 手测若 CUA 不可用，用应用内日志数字 + 真实窗口冒烟脚本，最终仍要用户肉眼验收）；首播不顿（日志 `playback-ready` 首帧就绪时刻）、暂停/续播不重建；旧路径兜底开关可用。

**M4 — 音频主时钟**
- `AudioPipe` 连续 PCM、`WasapiAudioSink`（含 event 线程、`IAudioClock` 时钟）、`AudioClock` 接进调度与 `PlaybackController`；欠载 stall；暂停/续播；seek 重建；无音轨 QPC；WASAPI 失败退 waveOut。
- 出口：A3 达标（10 分钟漂移 ≤1 帧、抽帧 PTS−clock 统计 max ≤1 帧）；空隙静音、静音轨/无音轨/44.1k 源、丢失设备等用例通过。

**M5 — 全图层 GPU 合成与统一预览**
- `GpuCompositor` 接 视频层（含缩放/旋转/透明度/多视频层）+ 图片层 + 文字层（`TextLayerRasterizer` 缓存）；`PreviewSurface` 只画 D3DImage + 选择/手柄叠加；暂停/拖动/播放同源；窗口缩放重设 RT；`WriteableBitmapPresenter` 回退。
- 出口：与旧预览逐项对照清单全过（几何、变换、文字样式、多图层、空隙黑场、离线提示、选框位置、HiDPI）；所有旧功能截图对照留证。

**M6 — 体验收尾与交付**
- scrub 引擎化、预热点（拖动/选择后）、后台任务让路（代理/波形/优先级）、设备丢失/多显卡/旋转/VFR/10-bit 回退、统计日志与 `playback-stats`；
- 全量回归：构建 0 警告、全测试通过、打包（绿色包+安装程序+冷启动/内存实测）、文档（SPEC §3.5 / HANDOFF §3.4 & §5 / issues I-122 / VERIFY / REPORT / CHANGELOG / README 如涉及）、`Alpha_v0.9.3` 测试版（prerelease）交验收；验收通过后再合入 main。

---

## 11. 测试与证据矩阵

**纯逻辑单测（Core，进 `LiteCut.Tests`）**：调度选帧（各帧率/VFR/B 帧乱序 PTS/重复 PTS）、丢帧阈值 100 ms 边界、late 保持、预卷填充、seek 代际（旧请求结果丢弃）、音频时钟数学（采样计数/QPC 外推/欠载 stall）、snapshot 映射（clip in/out、空隙、多层）、QPC 路径、无音频。每条都要有「失败会红」的确定性输入。

**无窗口基准（PlaybackBench）**：素材表与度量写 JSON/CSV 至 `.out\evidence\playback-engine\`：
- H.264 4K60 8-bit（Nanatsukaze 前 60 s）、H.264 4K25 93.9 Mbps（C0135）、HEVC 2580×1080@60（Replay 255 s 前 60 s）、1080p30 普通 H.264、10-bit HDR HEVC（预期回退）、无音轨片段、MKV/WebM（预期 ffmpeg 兜底）、带旋转元数据片段。
- 指标：起播首帧 ms、预卷帧数、p95 解码入队 ms、presented/dropped/late、AV 差（帧 PTS vs 时钟）avg/max、seek ms、主进程 CPU、GPU 显存峰值、内存/句柄（100 次 seek 前后）、后端与回退原因。

**真机应用验收（对用户可复现的步骤）**：
1. 打开 4K60 原画（不切代理，默认原画）→ 空格播放：看是否立即有画面/声音、无起播停顿；连续播 ≥60 s；日志 `playback-stats` 判定 A1–A4。
2. 播放中拖动播放头 5 次 → 每次 ≤200 ms 续播（A5），状态不弹回 stopped；暂停后停 10 s 再播 → 仍热启动。
3. 多层：V2 视频 + V1 视频 + 图片 + 文字 + 留白空隙 → 对照旧版截图/导出，几何与文字无回归；拖动变换手柄再播 → 位置一致。
4. 兼容/回退：无硬解（禁用/驱动不支持的机器或文件）→ `decode-backend=mf-sw`/`ffmpeg` 日志，不崩溃；离线素材按既有错误卡片。
5. 后台：代理生成中按播放 → 代理暂停（I-120 行为保持）；导出自动暂停播放。
6. 资源：任务管理器/日志核对空闲内存、播放内存、GPU 显存、CPU 对比旧路径；包体/冷启动不退化。

---

## 12. 风险与回退（先想好，不临时慌）

| 风险 | 表现 | 对策 |
|---|---|---|
| MF 硬解在部分机器/编码不可用 | 协商失败、花屏、色不对 | M0 先验证；硬解→MF 软解→ffmpeg 兜底三级；逐文件缓存结果并记原因；验收覆盖「硬解被禁用」的人工开关（测试用环境变量） |
| MF 容器/编码覆盖不如 ffmpeg | MKV/WebM/AV1/VP9/ProRes 等打不开 | 直接走 ffmpeg 兜底后端（同调度器/时钟/合成），不阻塞主路径 |
| HEVC/AV1 需要系统扩展 | 无解码 MFT | 硬件 MFT 通常由显卡驱动提供；无则软解兜底并提示装扩展/用代理（可选） |
| 手写 COM 互操作 vtable 错位/引用计数错 | 崩溃、泄漏、随机失败 | 集中 `Interop\`；按官方 vtable 顺序逐条声明；M0 小验证台逐 API 验证；`Marshal.ReleaseComObject` 规则与泄漏检测（100 次 seek/开关） |
| D3DImage/D3D9Ex 共享链在部分环境不稳 | 黑屏、`IsFrontBufferAvailable=false` | 按适配器 LUID 对齐；监听 front buffer 事件重建；失败退 `WriteableBitmap` 软件呈现（慢但可用）；软件渲染（RDP）不崩 |
| 多视频层/4K 纹理占显存 | 卡顿/OOM | 队列容量按画布尺寸与显存预算自适应（1080p NV12 队列 12 帧约 37 MB/层）；解码输出可先缩到预览画布；释放不用的层/会话；上限可配并记日志 |
| 色彩矩阵/range 错 | 偏灰/偏黑/过饱和 | 显式设 VideoProcessor 输入色彩空间；用已知色条素材与 ffmpeg 输出逐像素对比测试；HDR 第一版走兜底并写限制作 |
| 定时精度/帧节奏 | 24p 在 60 Hz 重复不均、轻微抖 | 用 vsync 回调+高精度 QPC；按 PTS 不是帧号；display 上测帧间隔分布（p99） |
| 音频设备切换/被占用/独占失败 | 无声或打不开 | 共享模式优先；失败退 waveOut 再退 QPC 无声；沿用/明确 error 语义并写测试 |
| 暂停/跳转与解码线程死锁 | 界面卡、无法退出 | 所有等待带 `CancellationToken`；停止顺序固定（先取消调度→清队列→停后端→等线程）；压测 100 次快速操作 |
| 大改回归旧功能 | 预览手柄/文字/多轨坏 | M3 前旧路径开关保留；M5 做逐项对照清单；旧测试全量保留（语义改的只重写不删） |

---

## 13. 决策记录与规范变更

| # | 决定 | 理由 |
|---|---|---|
| D1 | 解码用系统 Media Foundation + D3D11VA（手写互操作），不引入 ffmpeg 动态库、不加 NuGet | 系统自带不增包体，帧可直接留在显存；ffmpeg 当兜底与导出保持 GPL 合规 |
| D2 | 预览画布 = 面板物理像素等比适配（≤序列分辨率），跟随源帧率；废弃固定 1080p 上限与 30 fps 节拍 | 面板只有 ~1000 px 宽，4K 在 GPU 上缩到位最省；60 fps 素材该显示 60 |
| D3 | 全图层由 D3D11 合成到一个 RT 再呈现（文字/图片仅做缓存纹理），WPF 只画 UI 叠加 | 一次呈现、一个口径、暂停/播放/拖动同源；文字观感沿用 WPF 栅格化避免重写字体渲染 |
| D4 | 音频仍由 ffmpeg `BuildAudioMix` 混音，输出改用 WASAPI 共享模式；主时钟是音频设备位置，无音频才 QPC | 混音/增益/淡入淡出已被验证正确；时钟/延迟问题在输出与调度侧 |
| D5 | 回退三层：MF 硬解 → MF 软解 → ffmpeg 管道；呈现回退：D3DImage → WriteableBitmap；各层只切换一次并缓存原因 | 兼容性兜底不阻塞主路径；问题可诊断 |
| D6 | 本分支改约束：播放允许 OS 自带组件（MF/D3D11/WASAPI），**仍无第三方依赖/无 NuGet**；验收通过后更新 HANDOFF §3.4、§5 与 SPEC §3.5 的「480p/BGRA/30fps 上限」表述 | 旧约束是 ffmpeg 管道时代定的，PR 式引擎必须合法使用 GPU/OS 能力；写明变更免得接手的人撞规矩 |

## 14. 非目标 / 暂不做

- 导出链路不动（继续 ffmpeg 13 个预设）；GPU 硬件编码导出不在本计划。
- 变速渲染（A10 Speed≠1）、光流补帧、HDR/10-bit 全流程、色彩管理（LUT/示波器）、色彩分级不新增；HDR/10-bit 先按兼容兜底。
- 代理功能不推翻（I-120 保留）；「卡顿提示条/来源角标」等 I-120 可选项另议。
- Android/手机版不涉及；`v1.0.0` 仍等手机版。
- 不引入播放列表/字幕轨等新功能。

## 15. 一句话给验收

**要的是打开 4K60 原画按空格就直接顺播、声音和嘴型对得上、怎么拖都不卡死；不是先转一分钟代理。** 本计划按 PR 的播放引擎思路把「解码在显存里、像素在 GPU 上、时间听音频的、按下播放前一切已就绪」做进去；做完在 `Alpha_v0.9.3` 测试版交你验收。

## 16. M0 验证结果（2026-12-31）

证据：`.out\evidence\playback-engine\m0.md` + `m0\*.json` + `m0\nanatsukaze-presented.png`；验证台 `.tmp\spike\MfSpike`（不进库）。

- **MF 硬解跑通**（RTX 3060 Ti / Win10 22621）：4K60 H.264（Nanatsukaze）与 2580×1080@60 HEVC（Replay）均协商到 NV12，输出 `IMFDXGIBuffer` 纹理（NV12：3840×2160 arraySize 14 / 2592×1088 arraySize 1）。
- 200 帧同步读基准：首帧 47.4 / 27.9 ms；读帧 p50 0.48 / 0.51 ms；读帧 p95 1.11 / 0.78 ms；稳态读+blt 7.15 / 2.09 ms；纯读吞吐 1665 / 1867 fps。
- **D3D11 VideoProcessor → 共享纹理 → D3D9Ex → D3DImage 跑通**，WPF 窗口截图可见解码画面；回读 PNG 颜色/方向正确（黑底 + 水印，未做逐像素色差对比）。
- 关键坑（已写进 m0.md）：属性 GUID 必须用官方值（D3D manager 流程）；`ID3D10Multithread::SetMultithreadProtected` 是 vtable 槽 5（误调槽 4 会挂死/`Map E_OUTOFMEMORY`）；**`VideoProcessorBlt` 是异步的，EVENT query 不代表像素可见，需 staging Map 这类阻塞读做同步点（首帧约 58–62 ms）**；NV12 纹理是编码对齐尺寸（2592×1088）。
- 未验证（按计划留到后续）：设备丢失重建、MF 软解/回退、队列深度 12、多线程背压、100 次 seek 泄漏、逐像素色差。
- 结论：维持 D1（MF + D3D11 手写互操作）不改赛道；进入 M1。


## 17. M1 验证结果（2026-12-31）

- 纯逻辑层落地（src\LiteCut.Core\Playback\PlaybackSnapshot.cs / PlaybackClock.cs / FrameQueuePolicy.cs / PlaybackScheduler.cs）：播放快照（轨道层级、半开区间边界、静音/离线、原画/代理路径、音频混音计划、素材源位置映射与 SequenceComposition.SourcePosition 同口径）、QPC 时钟锚点/暂停/续播/拖动、音频时钟帧↔微秒换算与 QPC 外推封顶、帧队列过期/100 ms 迟到阈值/候选选择（≤ now+半帧中最大 PTS、重复 PTS 取靠后）/有界 FIFO 背压、调度器（30/24/60 fps 逐帧出帧、只在换帧时要求上屏、迟到按连续段计一次、多图层独立、预卷就绪、Reset）。
- 新增 	ests\LiteCut.Tests\PlaybackEngineTests.cs 9 例并注册进 	ests\LiteCut.Tests\Program.cs；旧用例一例未改。
- 构建 dotnet build LiteCut.slnx -c Release：0 警告 0 错误；全量测试 dotnet run --project tests\LiteCut.Tests -c Release：127/127 通过（原 118 + 新 9），用时 5.4 s。
- 结论：进入 M2（MfVideoDecoder 硬/软、FfmpegPipeVideoDecoder PTS 版、纹理池、PlaybackSession、	ools\PlaybackBench）。

## 18. M2 验证结果（2026-12-31）

证据：`.out\evidence\playback-engine\m2.md` + `m2\m2-bench.jsonl`（23 行原始基准）；代码：`src\LiteCut.App\Playback\Engine\`（GpuDevice / VideoFrame / IVideoDecoder / MfVideoDecoder 硬+软 / FfmpegPipeVideoDecoder / PlaybackSession，16 处边界修复见 git 记录）与 `tools\PlaybackBench`。

**逐条对照出口**

- 4K60 H.264（Nanatsukaze 60 s，`mf-hw`）：decoded 3600 / presented 3600 / droppedPolicy 0 / superseded 0 / stallCount 0 / maxGap 20.4 ms；firstFrame 108.8 ms，bufferReady 102.0 ms；lag p50 −6.3 ms（QPC 时钟，抖动 ±0.4 ms）。**稳态丢帧通过。**
- 2580×1080@60 HEVC（Replay 60 s，`mf-hw`）：decoded 3600 / presented 3599 / droppedPolicy 0 / superseded 1；stallCount 1，stallTotal 17.1 ms，maxGap 33.7 ms；firstFrame 213.6 ms。**稳态丢帧通过。**
- 资源（100 次随机 seek，`mf-hw`，目标 ∈ [0,29] s）：资源采样 `0|504|57.6 → 1|734|495.5 → 10|736|500.2 → 40|742|504.9 → 60|728|507.6 → 100|720|505.0`（序号|句柄|私有 MB）。第一次 seek 后一次性预热到位，其后持平并略降；另跑 200 次落点相同（726 / 506.6 MB）。**不构成随 seek 次数增长的泄漏。** 4K60 硬解常驻内存基线约 500 MB（NV12 纹理数组 14 切片等），按计划「停播超时释放会话」回收。
- 回退链：`mf-hw` → `mf-sw`（4K60 63.1 fps，1.05× 实时，余量小）→ `ffmpeg-pipe`（4K 直出 15.5 fps = 0.26×，只能兜底；720p 25 fps 源 191.5 fps / 7.66× 流畅，PTS 从 `showinfo` 解析并验证 `-ss` 后从 0 计）。`c0135` 4K25 硬解 94.9 fps（3.8×）。
- **seek ≤200 ms：未通过。** nana 4K60 H.264（IDR 每 5 s）：p50 ≈ 0.86–0.94 s，p95 ≈ 1.57–2.02 s，max 1.66–2.39 s，min 74 ms（目标靠近关键帧）；100/200/20 次三组均完成（3 s 超时阈值，仅首跑 100 次有 2 次超时）。分解（`nana-seek20-diag`）：Flush 3–12 ms、SetCurrentPosition 1–3 ms，**其余全是「从关键帧丢读解码到目标」**（约 5.3–6 ms/帧，与解码吞吐 181 fps 吻合；平均 150 帧 → 0.86 s）。这是源 GOP 长度 × 解码吞吐的物理下限，不是 API 用法问题。
- 结论：**M2 主体通过（解码/会话调度/回退/资源），seek 精确帧延迟一项不达标**；不把 A5 记作通过。对策在 M3 接通呈现后做：两段式定位（先秒出关键帧预览 ≤200 ms，再替换准确帧）+ 连续 scrub 不 Flush 的向前丢读；A5 口径建议改为「首响应 ≤200 ms 且准确帧落定 ≤ GOP 帧数/解码吞吐 + 约 120 ms」，等真机验收一起定。未因该条停摆：M3 合成器与 App 接入不依赖 seek 延迟口径，先行推进。

## 19. M3 验证结果（2027-01-01）

证据：`.out\evidence\playback-engine\m3.md` + `m3\*.csv|txt|png`；真机窗口验证脚本与截屏在 `.tmp\m3-verify\`（不入库）。代码：`D3DImagePresenter.cs`、`GpuCompositor.cs`、`PlaybackController.cs`（AttachNative / StartOrResumeNative / OnEngineFrame / FailNative / NativeSummary）、`PlaybackSession.cs`（PrimaryClip / FramePresented）、`PreviewSurface.cs`（SetMedia 泛化为 ImageSource）、`MainWindow.xaml.cs`（UseNativePreview 接线）、`PlaybackBench`（`--trace` / `content` / `grabprobe` 诊断）。

- **M3 出口逐条**：4K60 H.264（nana 原画 13.15 s，mf-hw）：decoded 802 / presented 785 / dropped 0 / superseded 3；firstFrame 104.4 ms，bufferReady 99.7 ms；trace PTS 严格单调 0→13.2 s；稳态帧间隔中位 16.86 ms，仅起播热身 1 次 63.5 ms 间隔。2580×1080@60 HEVC（replay 原画 13.24 s，mf-hw）：decoded 805 / presented 798 / dropped 0 / superseded 0 / stalls 0 / maxGap 20.7 ms；firstFrame 78.8 ms，bufferReady 73.0 ms。**通过。**
- **呈现正确性**：屏幕 117 Hz 逐帧采样与 trace 帧 PTS 对齐（中位误差 11 ms，87.8% 帧 <0.1 s；高纹理段匹配分 p50 0.964）。**通过。**
- **途中找到并修掉的真 bug（用户报告「预览一卡一卡、每 0.5 s 往回抽 0.3 s」的根因）**：`MfVideoDecoder.ReadRaw` 取到 `IMFDXGIBuffer` 后立刻 `Release(sample/buf/dxgiBuf)`，只留纹理指针给 `VideoFrame`；MF 的 DXGI 采样分配器于是把该采样当空闲回收，后续解码复写仍在 12 帧队列里 / 正在显示的纹理切片 → 屏幕上旧帧倒跳。修法：`VideoFrame` 持 `Hold`（IMFDXGIBuffer）+ `HoldSample`（IMFSample）到 `Dispose`；`MfVideoDecoder.ReadRaw` 把两个引用随帧移交。修后暴露的第二坑：持帧后 seek 死锁（解码线程持 `_codecGate` 卡在 `ReadSample` 等空闲采样，tick 线程 `ApplySeek` 等 `_codecGate`）→ `PlaybackSession` 加 `_seeking` 标志，`ApplySeek` 先释放各层队列与 `Shown` 帧再取 `_codecGate`，`Dispose` 先释放队列再 join。修后 `--mode seek --seeks 3` 不再卡死（延迟同 M2 水平，A5 仍未达标）。
- **未变项**：音频仍为旧 waveOut 喂流（M4 换 WASAPI 主时钟）；暂停/脱机/图片/文字/多轨预览仍走旧 WPF 路径（M5 统一）；A5 seek 延迟口径与两段式定位留待后续（同 §18 结论）。`LITECUT_PLAYBACK_ENGINE=legacy` 旧路径兜底可用；`LITECUT_TRACE_PRESENT=<csv>` 为诊断开关（仅排查用）。
- **构建/测试**：App Release 0 警告 0 错误；`dotnet run --project tests\LiteCut.Tests\LiteCut.Tests.csproj -c Release --no-build` 127/127 通过。
- 结论：**M3 通过（单视频层端到端）**；下一步 M4（AudioPipe / WasapiAudioSink / 音频主时钟）。

## 20. M4 验证结果（2027-01-01）

证据：`.out\evidence\playback-engine\m4.md` + `m4\*.jsonl|csv|txt`。代码：`src\LiteCut.App\Playback\Engine\AudioPipe.cs`、`WasapiAudio.cs`（WasapiAudioSink + WasapiAudioClock）、`PlaybackClock.cs`（`ISessionClock`）、`PlaybackSession.cs`（注入 `ISessionClock` / 按层半帧容差 / `LastPresentLagUs`）、`SequenceComposition.cs`（`padSilence` / `HasAudioContent`）、`PlaybackController.cs`（音频接线）、`PlaybackBench`（`--mode audio`）。

- **WASAPI 主时钟打通**：`--mode audio` nana 12 s（audio5）：`clockKind=wasapi`、48 kHz/2ch/float、buffer 1056 帧、IAudioClock 频率 384000；clock 到 12 s 后 Ended；presented 917 / decoded 926 / stalls 2 / maxGap 28.2 ms；seek 重建后 `underrunFrames=2496`（仅 Prime 窗口）、`seekErrorUs=945`、`seekAppliedMs=649`、`sessionCount=2`；暂停保持 3.2 ms、续播跳变 0。踩坑：① IAudioClock 位置单位是 `GetFrequency()` 计数（本机 384000），不是采样帧；② seek 必须连 AudioPipe 一起重建，否则旧流错位（audio4 欠载 161952 帧）。
- **A3 音画差（通过）**：nana audio5 `lagAbsP50 6.4 / P99 8.3 / Max 8.3 ms`（≤½ 帧 = 8.33 ms）；真机窗口 nana 4K60 m4b：`clock=wasapi audio=mix underrunFrames=0 decoded=781 presented=769 dropped=0 superseded=1 firstFrameMs=80.7 bufferMs=60.4 stalls=2 maxGap 73.7 ms`，逐帧 trace 769 行 `|lag|` 均值 6.45 ms、p99 8.29、max 8.333 ms、pos 单调、PTS 严格递增。另一次 13.2 s（m4）：decoded 806 / presented 796 / underrun 0 / clock=wasapi。
- **10 分钟（600 s）**：`drift-silence-600s` Ended、presented 36001、underrun 1920（0.04 s）、clock 600.000 s；全程 `|lag|` p50 6.3 / P99 8.3 / max 11.4 ms（< 1 帧），**音画差无累积漂移（通过）**。备注：本机媒体时钟（WASAPI 设备位置）相对 QPC 墙钟 600 s 少走 ≈0.48 s（0.08%；约 8 次 30–50 ms 整机调度卡顿，当时用户正播 B 站视频；clock/wall 斜率 0.999229），不是 A-V 脱锁；但采样断档时 `maxExtrapolationUs=60 ms` 的外推会先超前再回退 ~30 ms，待收紧到 ~1 个采样周期后复测。
- **边界**：44.1 kHz 源（AAC 44.1k 静音 → aresample 48k）：`clockKind=wasapi`、Ended、lag max 16.7 ms（30 fps ½ 帧）、seekErr 278 µs，通过；无音轨（`--mode session`，QPC 时钟）presented 240、dropped 0、superseded 0，通过。**空隙静音、静音轨、丢失设备未做专门用例（未计通过）**。
- **构建/测试**：App、PlaybackBench Release 0 警告 0 错误；127/127 通过（未新增单测）。
- 结论：**M4 主体通过（WASAPI 音频主时钟接入，A3 音画差达标）**；未验证的空隙静音/静音轨/丢失设备与 `maxExtrapolationUs` 收紧待收尾或 M5 处理；下一步 M5（全图层 GPU 合成与统一预览）。

## 21. M5 验证结果（2027-01-01）

证据：`.out\evidence\playback-engine\m5.md` + `m5\*.png|csv`。代码（新）：`Playback\Engine\PlaybackScene.cs`、`SceneContentBuilder.cs`、`SceneCompositor.cs`、`Interop\D3D11Draw.cs`；（改）`D3DImagePresenter.cs`（`Present(PlaybackScene, SceneCompositor)`）、`PlaybackSession.cs`（`ScenePresented` / `EmitScene` / 内容指纹去重 / `LITECUT_PB_DIAG` 诊断）、`PlaybackController.cs`（`SceneCompositor` + `OnEngineScene` + `NativeSummary` 加 `sceneBlits/sceneLayers/sceneSyncMs`）、`PreviewSurface.cs`（`SceneImage`）、`MainWindow.xaml.cs`（原生播放时 Surface 只铺场景图；暂停回旧逐层静帧）。

- **全图层 GPU 场景合成落地**：一次 Render 把全部可见层（多视频层经各层 D3D11 VideoProcessor 输出到离屏纹理；图片/文字在 UI 线程预渲染成 Pbgra32 纹理）经自写 HLSL（vs_4_0/ps_4_0，预乘 alpha src-over，线性采样）叠到一张 BGRA8 输出纹理，带 `LayerGeometry.LayerMatrix` 的缩放/旋转/不透明度；只对内容指纹变化（clip 集合/帧引用）时触发，`Map(READ)` 同步写签名。**真机对照通过**：`m3-multi.lcproj`（V1 4K 视频全屏、V2 第二路 4K 视频 scale0.42 rotate−4° opacity0.9、V3 PNG scale0.24、V4 文字）在原生播放下 4 层同帧正确呈现（`sceneBlits=1071 sceneLayers=4284`，=4×；multi4/5/6 同为 4×），与 `LITECUT_PLAYBACK_ENGINE=legacy` 旧 WPF 路径同屏对照截图一致（几何/缩放/旋转/半透明/文字位置）。单视频层 `nana-scene1`：sceneBlits 794 / sceneLayers 794，trace sig 186.89→188.05。
- **构建/测试**：App Release 0 警告 0 错误；127/127 通过。
- **未闭环（不计通过）**：暂停/拖动仍走旧 WPF 静帧路径（M6 scrub 引擎化）；WriteableBitmap 回退未做（失败仍 FailNative→旧帧泵）；空隙黑场/离线提示/选框位置/HiDPI 未专门对照；多图层 5 次运行中 1 次（multi2）出现 ~10 s 起播停顿，未复现。
- 结论：**M5 主体通过（播放态全图层 GPU 合成）；统一预览与 scrub 收尾归 M6**。


## 22. M6 进行中（2027-01-01，部分）

证据：`.out\evidence\playback-engine\m6.md` + `m6\*.png|txt`。代码（改）：`PlaybackController.cs`（`HasPausedScene` / `SeekPausedStill`）、`MainWindow.xaml.cs`（暂停后保留场景合成帧；`RequestPreview(us, allowPausedScene)` 在播放头变化时优先 `SeekPausedStill`）。

- **暂停同源（通过）**：`m3-multi` 原生播放 → 暂停：画面保留最后一张四层场景合成帧（`sceneBlits=605 sceneLayers=2420`，1.4×4），时间码 00:00:10:05，状态栏不显示「播放中」，未回旧逐层静帧。
- **暂停态 scrub 引擎化（主体通过、落定慢）**：暂停后点时间轴标尺到 15.9 s → 引擎 `ps-seek target=10899841`（同会话，不新建解码器/音频），时间码立刻到 00:00:15:26；画面在 2.5 s 时仍是旧帧，4.7 s 时换成目标帧（两路 4K 丢读解码）。落定 2.5–4.7 s 偏慢（同 M2 seek 延迟问题）。
- **未做（不计通过）**：预热点、后台任务让路、设备丢失/多显卡/旋转/VFR/10-bit 回退、`playback-stats`、`WriteableBitmap` 回退、空隙/离线/选框/HiDPI 专用对照、打包与 `Alpha_v0.9.3` 发布。
- **未解异常**：多图层偶发长缓冲（multi2 ~10 s；本次第一跑 4.3 s 仍在缓冲时暂停 → 日志出现又一次 `playback-start` 而非 `playback-stop`，第二跑正常 1.4 s 缓冲）——未复现/未定位。
- 结论：**M6 进行中，未完成；M0–M5 主体已交，M6 收尾项与测试版发布未做。**

- 2027-01-01 22:03 `playback-stats` 落地：`PlaybackController.UpdateFromEngine` 在 Playing 时每 10 s 写一条 `playback-stats`（pos、lagUs、summary 与 native summary 同格式：backend/clock/audio/underrun/decoded/presented/dropped/superseded/peak/firstFrameMs/bufferMs/stalls/maxGapMs/sceneBlits/sceneLayers/presented9/err）。真机 nana 13 s 验证：22:03:17.895 输出一条 `playback-stats pos=9995784 lagUs=-8076 presented=600 dropped=0`，停止时 `native summary ... presented=792 dropped=0 stalls=2 maxGapMs=55.0 sceneBlits=792`；测试 127/127，App 0 警告。证据 `.out/evidence/playback-engine/m6/applog-playback-stats.log`。

## §23 2027-01-01 Alpha_v0.9.3 测试版（M6 部分 + 打包发布）

- 本测试版为 `exp/gpu-proxy-encode` 的检查点版本：M0–M5 主体通过、M6 仅部分（暂停同源、暂停态 scrub、`playback-stats`）。**不宣称 M6 全过、不宣称 A5（seek ≤200 ms）达成。**
- 构建 0 警告；全量测试 127/127。
- 打包：`dist\LiteCut-Alpha_v0.9.3-win-x64-green.zip` 99,498,055 B，SHA256 `7d9dc80d39afda4988139c2aa3f6002908560d547870ef1b8fad1b47b7427720`；`dist\LiteCut-Alpha_v0.9.3-win-x64-setup.exe` 69,746,304 B，SHA256 `05fbc5fb31ac6b56031f16b96aac1526f968d0f9eddb619be15fdb80dadd9cfe`。
- 实测：冷启动 2212 / 1738 / 1751 ms（`-MeasureOnly` 复测 2183 / 1794 / 1740 ms）→ 最大 > 2 s SPEC，**未达标、待查**（startup-phases：window-ctor ≈ 792–825 ms，show ≈ 1702–1705 ms）；空闲 WorkingSet 205.2 MB / Private 192.0 MB（< 300 MB）。
- 遗留：A5 seek 落定慢；多图层偶发长缓冲未定位；预热点、后台让路、设备丢失/多显卡/旋转/VFR/10-bit 回退、WriteableBitmap 回退、专用对照用例未做。

## §24 2027-01-01 M6 兼容/回退矩阵（22:18–22:23）

- 素材（`.tmp\m6-compat\`，ffmpeg 8.0.1 生成 testsrc2 片段）：base8.mp4（1280x720@30 H.264 yuv420p + AAC）、rot90.mp4（base8 流拷贝 + displaymatrix 90°）、vfr.mp4（前 3 s 60 fps + 后 3 s 15 fps）、tenbit.mp4（HEVC Main 10 yuv420p10le 640x360@30，5 s）、base.mkv（H.264 进 MKV）。
- 命令：`PlaybackBench.exe --file <clip> --mode session --seconds 4 --out .out\evidence\playback-engine\m6\compat\<name>.jsonl --label <name>`；回退用例加 `--decoder mf-sw|ffmpeg`。证据：`.out\evidence\playback-engine\m6\compat\README.md` + `*.jsonl`。
- 结果：base8（mf-hw，首帧 135.7 ms，120/120 呈现，dropped 0）；rot90（mf-hw，coded 仍 1280x720，120/120）；vfr（mf-hw，195 帧/4 s，stallCount=14/maxGapMs=68.4 是 15 fps 段按 30 fps 序列阈值的噪声）；tenbit（mf-hw，输出 NV12 8-bit，119/120，1 次首帧 superseded）；base.mkv（mf-hw 直接打开，未走 ffmpeg）；mf-sw（首帧 123.7 ms，90/90）；ffmpeg-pipe（首帧 409.1 ms，90/90）。
- 结论：VFR 按真实 PTS 选帧（195 帧/4 s）；MKV 在本机 Win11 上 MF 可直开；10-bit 非 HDR HEVC 被 MF 降成 NV12 8-bit 播放（**HDR 色调映射未做，日志无告警 → 已知限制**）；**旋转元数据未检测/未应用 → 预览方向错误，M6 遗留（MediaProbe 有 RotateRx 但未接线，MediaInfo 无 Rotation 字段，MfVideoDecoder 不读 MF_MT_VIDEO_ROTATION）**；mf-sw 与 ffmpeg-pipe 回退可用。


## §25 2027-01-01 M6 旋转元数据支持（22:29–22:36，代码已提交、未重新打包）

- 代码：`MediaProbe` 解析 ffmpeg `displaymatrix: rotation of X degrees` → `MediaInfo.RotationDeg`；`Asset.RotationDeg`（JSON 持久化）；导入时 `MainWindow` 写 `RotationDeg = probe?.RotationDeg ?? 0`；`PlaybackSnapshot` 克隆到 `PlaybackClip.RotationDeg`；`PlaybackSession.RebuildLayersLocked` 设 `Layer.RotationCwDegrees = SourceRotationCw(clip, dec)`（`IsProxy` 或 `ffmpeg-pipe` → 0，仅 MF 路径补旋转；`NormalizeRotationCw`：displaymatrix 正角=逆时针校正 → 顺时针角 = (360 − round(R/90)·90 mod 360)；`-180` → 180）；`PlaybackScene.SceneLayer.RotationCwDegrees`；`SceneCompositor`：rot=1/3 时 `Fit(seq, fh, fw)` 长宽互换，纹理按未旋转方向 `lw=swap?bh:bw, lh=swap?bw:bh`，顶点 uv 用 `us[(ci−rot+4)&3]` / `vs[(ci−rot+4)&3]`。
- 验证素材：`.tmp\m6-compat\rot90.mp4`（base8 流拷贝 + displaymatrix 90）、`rot180.mp4`（`-display_rotation 180` → ffmpeg 显示 −180）；工程 `.tmp\m6-compat\rot90.lcproj` / `rot180.lcproj`（序列 1280x720@30，asset.rotationDeg 90/180）。`verify-nana-native.ps1` 抓帧 `m6-rot90-native` / `m6-rot180-native`：日志 backend=mf-hw clock=wasapi audio=mix underrun 0 err=""，sceneBlits 158 / 128。during.png：rot90 → 竖向内容居中（186×322 px 画幅），与 ffmpeg autorotate 参考 `auto.png`（720×1280，与 `-noautorotate -vf transpose=cclock` 逐像素同）灰度相关 0.9515（顺时针 cw 参考 −0.9469）；rot180 → 与 `auto180.png` 相关 0.9601（对 auto 0.0087）。
- 构建 0 警告 0 错误；测试 127/127。
- 未覆盖：MF_MT_VIDEO_ROTATION 写入型文件（只按 displaymatrix）；旧帧泵对旋转素材的适配（代理由 ffmpeg autorotate 生成，已是正向，不走旋转）。


## §26 2027-01-01 M6 呈现回退 WriteableBitmap + 前缓冲切换（22:38–22:45）

- 新 `src\LiteCut.App\Playback\Engine\IScenePresenter.cs`（Image / PresentVariant / PresentedFrames / EnsureSizeOnUi / Present×2 / Dispose），`D3DImagePresenter` 实现之（Image 属性类型改 ImageSource），新增 `FrontBufferAvailableChanged` 事件（`D3DImage.IsFrontBufferAvailableChanged` → 恢复时锁内重新 SetBackBuffer + 标脏 → 抛事件）。
- 新 `WriteableBitmapPresenter.cs`：同一 D3D11 合成路径（输出纹理 RT|SRV 不共享 + 整幅 STAGING + 签名小 staging）→ Present 内 `CopyResource(staging, tex)` → `Map(READ)` 逐行 Marshal.Copy 到 `_pending` → BeginInvoke(Render) 在 UI 线程交换到 `_writing` 后 `WriteableBitmap(Bgra32).WritePixels`。尺寸变化时重建 WriteableBitmap（控制器 `NativeImage` 每次读 `_presenter.Image`，MainWindow 的 EnsurePlaybackVideo 会拿到新对象）。
- `PlaybackController`：`_presenter` 改 IScenePresenter；AttachNative 里先建 GpuDevice/Compositor/SceneCompositor 与 WriteableBitmapPresenter；`LITECUT_PRESENT=wbm` 强制软件呈现（日志 native-presenter-forced）；`new D3DImagePresenter` 抛异常 → 日志 native-presenter-fallback（to=writeable-bitmap, reason=d3dimage: …）并直接用软呈现（不再整条引擎失败退旧帧泵）；`OnFrontBufferAvailableChanged`：false→切软（native-presenter-switch），true→切回 D3D；ReleaseNativeObjects 释放两个呈现器。`NativeSummary` 的 presentVariant 走 PresentVariant。
- 实测（`verify-nana-native.ps1` + `LITECUT_PRESENT=wbm`）：m6-wbm-nana（4K nana，5 s）：native-presenter-forced → native-engine-attached present=WriteableBitmap；playback-stop … presented=310 sceneBlits=310 presented9=310 err=""；during.png 预览正常显示动漫画面。m6-wbm-multi（4 图层场景）：presented 443 / sceneBlits 329 / sceneLayers 1316、underrun 0、err=""；during.png 与 D3DImage 多图层画面一致（旋转内层视频 + 图片 + 文字 + 透明度）。
- 构建 0 警告 0 错误；测试 127/127。
- 未验证：锁屏/RDP 实际前缓冲不可用场景（只能按 WPF 事件语义实现，未在真机触发）；D3D11 设备丢失重建（ResetDevice）未做；软呈现性能未测（计划只要求回退可用）。
## §27 2027-01-01 M6 预热点（预热会话）+ 热起播 + 逐帧步进修复（23:01–23:15）

- 目标（§3.4）：停播/播放头变化/打开工程后，防抖 150 ms 为播放头预建原生会话（解码器 + 12 帧预卷 + 音频预缓冲 + 目标帧场景呈现），但不启动时钟；按 Play 命中「暂停且同位置」→ 直接启动时钟（热起播 ≤150 ms）。
- 代码：`PlaybackController.StartOrResumeNative(fromUs, endUs, autoPlay=true)`；新增 `Prepare(long fromUs)`（已在目标位置/缓冲中不打断；暂停态且位置不同 → 同会话 `existing.Seek`；否则以 autoPlay=false 启动后 `eng.Seek(0)` 让会话缓冲并出暂停画面）；`PlaybackController` 在 Buffering 时按下播放改为判定 `_snapshot.FromUs + existing.RequestedTargetUs`（本次追的 seek 目标）与按下的位置一致 → `existing.Play()` 接上意图，不再重建冷缓冲（此前会新建 AudioPipe/引擎再等 1.1 s）。`PlaybackSession` 新增 `RequestedTargetUs`（锁内读 `_seekTargetUs`）。`PlaybackSession.Step`：暂停/预热点后清 `_lastPresentedTicks`（不再把暂停间隔、seek 等待算进 `stalls/maxGapMs`）。
- `MainWindow`：`_preheatTimer`（DispatcherTimer 150 ms，`Tick → OnPreheatTimerTick → _playback.Prepare(Timeline.PlayheadUs)`）；触发点 `QueuePreheat()`：打开工程、`OnSessionChanged`（非活动时）、`Timeline.PlayheadChanged`（非活动时）、`TogglePlayback` 停播分支；`_session.Changed += OnDocumentChanged`（非活动时 `_playback.Stop()`，快照作废后由后续 QueuePreheat 重建）；`StepFrames` 改用 `FrameRate.UsToFrameRounded`。
- Bug 修复：逐帧步进卡在第 1 帧 —— `FrameToUs(1)=33333` 截断，`UsToFrame(33333)` 截断回 0（连续 NextFrame 永远 target=33333）。`src\LiteCut.Core\Time\Timecode.cs` 新增 `UsToFrameRounded(long us)`（四舍五入），`CoreTests` 两条断言（33333→1，66666→2）。
- 验证（App Release 0 警告 0 错误；测试 127/127）：
  - 预热点冷准备：`m6-preheat-nana3`（4K nana，`.tmp\m3-verify\verify-nana-native.ps1`）：`native-engine-prepare fromUs=0 endUs=30000000 reuse=False` → `ps-seek target=0`；空闲预热点已呈现目标帧（during 前 before 阶段），无时钟启动。
  - 热起播：`playback-start fromUs=0` 33.598 → `ps-resume clock=0` → `pc-state from=Starting mapped=Playing engine=Playing pos=12300` 33.638 → **40 ms**（含日志开销；先前同轮 42 ms）。`playback-stop atUs=5520426`：`backend=mf-hw clock=wasapi audio=mix underrunFrames=0 decoded=343 presented=333 dropped=0 superseded=0 firstFrameMs=180.7 bufferMs=168.8 stalls=0 maxGapMs=19.6 sceneBlits=333 sceneLayers=333 presented9=333 err=`。
  - 逐帧步进（纯 UIA Invoke，`.tmp\m3-verify\verify-preheat-scrub-uia.ps1`）：60 次 `NextFrameButton` → 6 次合并 `ps-seek`（33333 / 66666 / 233333 / 533333 / 1100000 / 2000000），预览跟到 2.0 s。
  - scrub 后按 Play（`m6-preheat-scrub-uia3`）：`playback-start fromUs=2000000` 34.272 → `ps-resume clock=2000000` → `pc-state mapped=Playing` 34.307 → **35 ms**，全程没有 `native-engine-start` 重建；`playback-stop atUs=3450744`：decoded=108 presented=90 dropped=0 superseded=0 underrunFrames=0 stalls=1 maxGapMs=32.1 sceneBlits=90 err=（32 ms 为恢复后时钟基线建立时的一次小间隔）。
  - `m6-preheat-nana1`（修复统计前）曾报 `stalls=1 maxGapMs=4816.6`（预热点停顿被算作 stall），修复后不再出现。
- 未做/遗留：**停播 30 s 超时释放预热会话**（§3.4）未实现；预热点「编辑后立即重预热」只靠 `OnDocumentChanged → Stop() → QueuePreheat` 路径；多图层偶发长缓冲仍未定位（本轮 uia2 中 scrubbing 后立即按 Play 曾落回 1.1 s 冷缓冲，已由 Buffering 复用修复覆盖该形态）。
## §28 2027-01-01 M6 停播 30 s 释放预热会话 + 后台任务让路（23:20–23:30）

- **停播超时释放（§3.4）**：`PlaybackController.ReleaseIdle()`（非活动且有引擎时 `DisposeEngine()`：解码器/帧队列/音频预缓冲/时钟；保留 GPU 设备与呈现器；返回是否释放）；`MainWindow._preheatIdleTimer`（30 s DispatcherTimer），`OnPreheatTimerTick` 成功 Prepare（`HasPausedScene`）后启动；`QueuePreheat` 与 `OnPlaybackState`（活动时）停表；到时 `ReleaseIdle()` → 日志 `native-preheat-released afterMs=30000` → `RequestPreview(Timeline.PlayheadUs)` 回旧逐层静帧路径（`RefreshPreviewAsync` → `ClearNativeMedia` 清 SceneImage）。下次按 Play 从原位置重建原生会话（`native-engine-start`）。
- **波形构建让路**：`EnsureWaveformsAsync` 加 `_waveformsRunning/_waveformsDirty` 防重入（运行中再调用置 dirty，末尾再跑一轮）；每素材前 `while (_playback.IsActive) await Task.Delay(200)`；构建用 `CancellationTokenSource`（`_waveformCts`），`OnPlaybackState` 活动时 `_waveformCts?.Cancel()`；`WaveformCache.BuildAsync` 取消后杀 ffmpeg 子进程并返回空（不可区分取消），调用方据 `cts.IsCancellationRequested || _playback.IsActive` 判为被播放打断 → 日志 `waveform-yielded` → 等停播后重试同一素材；`OnPlaybackState` 的 Stopped 分支 `_ = EnsureWaveformsAsync()` 续跑。停播后重建缓存成功。代理转码让路沿用现有 `UpdateProxyQueuePause()`（`_proxyQueue.Paused = _playback.IsActive`，`ProxyService` 以 `pauseRequested` 挂起/恢复 ffmpeg 子进程）。
- **验证**（App Release 0 警告 0 错误；测试 127/127）：
  - `m6-preheat-idle1`：打开 m3-nana → `native-engine-prepare fromUs=0 endUs=30000000 reuse=False` 23:23:58.114 → `native-preheat-released afterMs=30000 atUs=0` 23:24:28.149（≈30034 ms，无播放）。
  - `m6-preheat-idle-replay1`：释放后 UIA 按 Play → `native-engine-start fromUs=0 endUs=30000000 hw=true layers=1 queue=12 prebuffer=8 clock=wasapi audio=mix` 23:28:24.047 → `playback-start` → `playback-stop atUs=2969769`：`decoded=189 presented=176 dropped=0 superseded=1 underrunFrames=0 sceneBlits=177 sceneLayers=177 err=`（重建可用，无残留状态问题）。
  - `m6-waveform-yield1`：删 `Config\cache\waveforms\ast_nana.wfp` 后打开 m3-nana → `playback-start` 23:26:58.445 → `waveform-yielded asset=ast_nana` 23:26:58.488（43 ms 后取消构建）→ 23:27:01.436 `playback-stop` → 缓存重建 `ast_nana.wfp` 97,640 B（停播后续跑完成）。
  - 截图：本轮用户在使用桌面，`t01/t02` 的 CopyFromScreen 抓到壁纸（不作视觉证据）；结论基于日志与缓存文件。
- 遗留：设备丢失/多显卡专门用例、空隙/离线/选框/HiDPI 专用对照、seek 落定慢（A5）、多图层偶发长缓冲、冷启动 ≈2.2 s 仍未闭环。

## §29 2027-01-01 M6 出口指标 A6：调度线程去自旋（主进程 CPU 较旧路径降 53%+）

- 实测（`.out\evidence\playback-engine\m6\cpu-a6.txt`，脚本 `.tmp\m3-verify\measure-cpu.ps1`，单核=100% 口径，Play 后计 15 s 的 `Process.TotalProcessorTime` 增量 / 墙钟）：同一 4K60 H.264 `Nanatsukaze - 七ツ風.mp4` 原画（`m3-nana.lcproj`）——legacy 旧路径 主进程 97.7% / 99.0%（两次）、子进程 ffmpeg 209.5% / 224.1%；native 修复前主进程 129.6%（不达标）；修复后主进程 46.5% / 45.0%（较旧路径下降 ≈53–54% ✓ A6）、子进程 0.3–0.4%、总进程树 ≈45–46%（旧 ≈307–323%，降幅 ≈85%）。暂停态 10 s：修复前 125.6% → 修复后 3.2%。
- 根因：`src\LiteCut.App\Playback\Engine\PlaybackSession.cs` `TickLoop` 4 ms 一步，用 `Thread.Sleep(0)` + `Thread.SpinWait(400)` 忙等 → 即使暂停也吃满一个核（与解码/时钟无关）。
- 修复：`PlaybackSession` 增加 `CreateWaitableTimerExW(CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)` 高精度可等待定时器；`TickLoop` 用 `SetWaitableTimer` + `WaitForSingleObject` 阻塞等到下一步（`_tickTimer == IntPtr.Zero` 时回退旧自旋）；`Dispose` 里 `CloseHandle`。步进窗口仍 4 ms，唤醒精度不变。
- 修复后验证（App Release 0 警告 0 错误；测试 127/127；证据在 `.out\evidence\playback-engine\m6\`）：
  - `m6-timer-nana`（GUI 连播 13 s，trace 815 帧，`timer-nana-trace.csv` / `timer-nana-applog.txt` / `timer-nana-during.png`）：present_lag |us| p50 6.11 ms、p99 8.11 ms、max 8.33 ms（≤½ 帧）；frame_session 单调无回退无重复；14 个 subresource；呈现间隔中位 15.6 ms（60 fps 内容）；firstFrameMs 216.1、BufferReadyMs 206.8、stalls 1、maxGapMs 48.8、dropped 0、superseded 0、underrunFrames 0、presented 815 = sceneBlits 815。
  - `m6-timer-multi`（4 层场景 5.0→13 s，录 8 s）：presented 1020、sceneBlits 1010、sceneLayers 4040、dropped 0、superseded 0、stalls 2、maxGapMs 36.6、underrunFrames 0；firstFrameMs 2340.5（双视频冷起播慢，旧遗留，本轮未动）。
- 未测：A6 的 GPU 侧利用率未采数（只报 CPU）。Alpha_v0.9.4 测试版（c255dea）构建于本修复之前；本修复未发布。

## §30 2027-01-02 M5/A5 两段式定位：关键帧预览先行（00:00–00:06）

- 目标（A5 / 两段式定位）：seek 后不等精确帧，先把定位落在的关键帧作为预览上屏；精确帧落定（settle）仍照常测量。此前 `MfVideoDecoder.Seek()` 在 tick 线程里同步从关键帧丢读到目标，一次 seek 的落定要 0.9–4.7 s。
- 改动：
  - `src\LiteCut.App\Playback\Engine\MfVideoDecoder.cs` `Seek()`：只做 `Flush` + `SetCurrentPosition` 后立即返回（毫秒级），移除同步丢帧循环与 `_pending`；`LastSeek*` 字段仍重置。
  - `PlaybackSession.DecodeLoop`：早于目标的帧（`sessionUs < _bufferTargetUs − layer.FrameDurUs/2`）改由解码线程边解边处理——若 `State==Buffering && !_seeking && layer.Shown==null`，第一帧（关键帧）设为 `layer.Shown`（设 SessionPtsUs/DurationUs）并在锁外 `EmitScene(_bufferTargetUs)` 上屏，同时记 `_seekPreviewMs`（`_seekPreviewPending` 清 false）；其余只丢并统计 `_seekDroppedFrames/_seekDropMs/_seekFirstDropPtsUs`。之后照常入队 8 帧 → `IsBuffered` → `TickAt` 用精确候选帧换掉预览帧（`layer.Shown?.Dispose()`）。
  - `PlaybackSession.Seek()` 置 `_seekPreviewPending=true`（Ended→Play 分支清 false）；`TickAt` 的 `_seekLatencyPending` 分支：若 `_seekPreviewPending` 仍为 true（无关键帧预览可显，如目标恰在关键帧上），把落定耗时补记入 `_seekPreviewMs`。新增 `SeekPreviewMs` 属性。
  - `LastSeekDiagnostics` 追加 `drop=<帧>:<ms> firstDropPts=`（session 侧统计；decoder 自带 drop 字段保留但现为 0）。
  - `tools\PlaybackBench\Program.cs` `RunSeek`：记录 `seekPreview` 分布（`seekPreviewP50Ms/P95Ms/P99Ms/MaxMs/MinMs`、`seekPreviewRecorded`）与诊断串 `pre=`；控制台同时打印 `previewP50/P95`。
- 验证（App 与 Bench Release 构建 0 警告 0 错误；测试 127/127）：
  - `PlaybackBench --mode seek --file 4K nana --seconds 30 --seeks 20 --decoder mf-hw`（证据 `.out\evidence\playback-engine\m6\two-stage-seek.jsonl`）：20/20 落定；**首响应 seekPreview p50 66.4 ms / p95 94.2 ms / max 119.9 ms**（≤200 ms ✓）；落定 seek p50 1222.8 / p95 1975.6 / max 2238.6 ms（与改动前 `seekprobe1` p50 1227.7 持平；仍慢于 M2 的 ~850–940 ms，非本次改动引入）；诊断：关键帧预览 13–120 ms 上屏，丢帧 29–273 帧 / 251–1855 ms。
  - GUI 冒烟 `m6-two-stage-nana`（`.tmp\m3-verify\verify-nana-native.ps1`，4K nana 5 s）：`native-engine-prepare` → `playback-start` → `playback-stop atUs=5393612`：`decoded=334 presented=325 dropped=0 superseded=0 firstFrameMs=140.3 bufferMs=134.4 stalls=0 maxGapMs=20.8 sceneBlits=325 sceneLayers=325 err=`（applog → `.out\evidence\playback-engine\m6\two-stage-applog.txt`）。
  - 未做：多图层 seek 的逐层预览对齐目测（各层关键帧可能不同步）、scrub 节流、精确落定延迟的进一步优化（仍为后续）。


## §31 2027-01-02 暂停态 scrub 节流 + 多图层长缓冲定位（MF 样本池耗尽）与修复（00:12–00:36）

- **scrub 节流（计划 §3.4 ≤15 fps）**：`src\LiteCut.App\MainWindow.xaml.cs` 加 `ScrubIntervalMs=67`、`_scrubTimer`、`_lastScrubSeekMs`、`RequestScrubPreview(long us)`、`OnScrubTimerTick`；`Timeline.PlayheadChanged`：播放中仍直接 `Seek`+预览；暂停态改走 `RequestScrubPreview`——首次移动立即发，间隔内的多次移动只记下最新位置由定时器补发，松手后的最后一次即准确落定（单点定位无额外延迟）。
  - 实测 `m6-scrub-throttle1`（m3-nana，4K60 原画）：拖动 1.278 s（17:31.293→17:32.571）内引擎 `ps-seek` 17 次 = **13.3 次/s（≤15 ✓）**，target 1.133→18.6 s；`scrub-drag-mid.png` 拖动中预览已跟随（00:00:09:25），`scrub-after-settle.png` 落在 00:00:18:17（末次 target 18599814）。
- **多图层长缓冲根因（定位）**：`verify-paused-seek.ps1`（m3-multi：V1/V2 两个 4K60 视频 + 图片 + 文本，playhead 5.0 s）反复 `native-engine-failed where=buffering-watchdog`（prepare 后 4 s 仍 Buffering，按 Play 后约 40 ms 触发回退）。加 `LITECUT_PB_DIAG` 诊断（`PlaybackSession`：`ps-buffering` 每 0.5 s 打各层 `key:dec|nodec:Frames:EOS|Shown`、`ps-read-begin/end` 带 `arr/sub`、`ps-emit-begin/end`；`PlaybackController`：`scene-begin/scene-presented`）后确认：
  - M3 为修「回抽」在 `VideoFrame` 长持 `IMFSample`+`IMFDXGIBuffer`；MF 硬解输出采样池有限（4K60 H.264，ArraySize=14），缓冲/暂停期单个解码器实际只能被攥住 **8–10 个采样**，下一次 `ReadSample` 会一直阻塞等空闲输出采样（实测 2.4 s / 3.6 s / 5.0 s，直到看门狗 `FailNative` 释放才返回）。默认 `queueDepth 12 / prebuffer 8` 或 `qd8`：V1 dec=8（或 10）、V2 dec=7+Shown=1 时 V2 的读阻塞，解码线程卡在 `_codecGate` 内 → Buffering 永不完成。
  - 附带事实：`SetCurrentPosition` 后 MF 仍从关键帧开始吐帧（V2 sourceIn=3.04 s 的剪辑返回 pts 5.0 s，map 到 timeline 1.96 s < target 5 s → 丢 182 帧后才到目标），属两段式定位的预期路径。
- **修复**（`src\LiteCut.App\Playback\PlaybackController.cs`）：默认 **`queueDepth 6 / prebufferFrames 4`**（env `LITECUT_QUEUE_DEPTH` / `LITECUT_PREBUFFER` 保留用于诊断覆盖）；`native-engine-start` 日志改打 `eng.QueueDepth / eng.PrebufferFrames` 实际值（此前字面量 12/8）；看门狗改为**进度感知**：`eng.DecodedFrames + eng.SeekDroppedFrames + eng.PresentedFrames` 有变化就重置 `_nativeStateSinceTicks`（`_nativeProgressSeen`），4 s 内完全无进展才回退。`PlaybackSession` 新增 `SeekDroppedFrames` 属性，`_seekDroppedFrames` 改 `Interlocked.Increment`。
- **验证**（App Release 0 警告 0 错误；测试 127/127；证据 `.out\evidence\playback-engine\m6\`）：
  - `m6-multi-q6-fix1`（默认值，不设 env）：`native-engine-prepare fromUs=5000000` 00:32:00.827 → 4.5 s 后按 Play `playback-start`（无 watchdog 失败）；`playback-stop atUs=9397686`：`decoded=546 presented=534 dropped=0 superseded=0 underrunFrames=0 peak=1.000 firstFrameMs=1632.0 bufferMs=1626.5 stalls=1 maxGapMs=32.7 sceneBlits=531 sceneLayers=2123 sceneSyncMs=0.34 presented9=531 err=`（`multi-q6-applog.txt`）。随后暂停并点击时间轴 x=700 定位 → `multi-q6-after-seek.png`：四层场景在 00:00:15:26 正确合成（两路 4K60 视频+图片+文本）；2.2 s 后复拍与它字节相同（落定后画面稳定）。
  - `m6-q6-nana`（单层 4K60 nana，8 s + trace）：`playback-stop atUs=8385348` `decoded=510 presented=504 dropped=0 superseded=0 firstFrameMs=196.6 bufferMs=188.5 stalls=2 maxGapMs=39.8 sceneBlits=504 err=`；trace 504 帧（`q6-nana-trace.csv`）：frame_session 严格单调、无重复；|pos−frame| p50 4.78 ms / p99 7.19 / max 12.77 ms（≤1 帧 ✓）；14 个 subresource。
  - 对照 `m6-multi-qd6`（env qd6/pb4）与本次默认值结果一致（stalls=1 maxGapMs=33.8）；诊断日志仅在 `LITECUT_PB_DIAG` 时生效。
- 遗留：精确 seek 落定仍 1.2–2.2 s（A5 落定慢）、长 GOP 冷缓冲 ~1.5–2 s（关键帧预览已先显）；以上修复未重新打包发布（`Alpha_v0.9.4` 仍是 c255dea 的构建）。

## §32 2027-01-02 用户口径更正：两版发行，硬指标是「软件启动时间」

- 用户原话（00:39）：要求更改：基于目前的情况，后续考虑制作两版，一版精简版要求仍为200ms内启动，一版完整版要求改为1s内启动。
- 追问确认（00:50）：① 「启动」指的是**软件本身的启动时间**（打开程序），不是跳转后的关键帧首画面、准确帧落定或续播；用户表示「我哪怕我最开始的启动要求（200ms）也是要求软件的启动时间，转后关键帧首画面和准确帧落定并续播我从来没要求过」；② 最低线 = 「日常使用基本感觉不出卡顿」；③ 「两版」= **两个独立构建/发行版本**（精简版 Lite / 完整版 Full）。
- 口径落地：
  - **精简版（Lite）**：软件启动 ≤ 200 ms。
  - **完整版（Full）**：软件启动 ≤ 1 s。
  - **日常播放流畅（最低线）**：顺播无可感知卡顿（沿用既有指标：PTS−时钟在 ±½ 帧内、无倒跳/重复、丢帧 0、无欠载）。
  - 本计划此前自定的 A5「跳转 ≤200 ms 恢复」**不是用户要求**，降级为诊断指标，不再当硬验收/不达标项报；两段式定位、scrub 节流、预热点等已做的工作保留（体验有益）。
- 现状对照（`Alpha_v0.9.4` 绿色包实测，2027-01-01）：冷启动 1829 / 1445 / 1514 ms（window-ctor ≈0.8 s、show ≈1.7 s），空闲 WorkingSet 204.7 MB → 完整版 ≤1 s **尚未达标**；精简版 ≤200 ms 离现状差一个数量级，需先明确「启动」的终点（窗口出现/可交互/首帧画面）与精简版范围再设计（本轮只记口径，不动启动实现）。
  - ⚠ **口径注（2027-01-02 11:28）**：这组 1829/1445/1514 ms 是 `make-package.ps1` 的「进程启动→`MainWindowHandle` 非 0 且标题非空（20 ms 轮询）」＝**主窗出现**，**不等于**用户 01:02 定的「可交互（能立即点击）」；可交互时间至今未实测。下文「→主窗口可见」是 `IsWindowVisible` 口径，同样不是可交互。
- 待用户确认：① 启动的计时终点（进程启动 → 主窗口首帧可见？可交互？）；② 冷启动/热启动是否分别设限；③ 精简版砍掉哪些功能（例如不加载完整 UI / 仅播放器？）。
- **启动现状实测（2027-01-02 00:57，本分支 dev 构建 `src\LiteCut.App\bin\Release\net10.0-windows\LiteCut.exe`；脚本 `.tmp\m3-verify\measure-startup.ps1`；结果 `startup-measure-current.json`）**：
  - 进程启动 → 主窗口可见：**1669 / 1452 / 1685 ms**（另 2 次带插桩 1854 / 1716）；App 自测 `startup ms`（Show 返回时）1509 / 1366 / 1534 ms。
  - `startup-phases`：paths+log 36–41 ms、prefs 到 108（≈70 ms）、i18n→134（≈26）、skins→155（≈21）、theme→161（≈6）、window-ctor→762（≈600）、show→1509（≈747）。
  - 构造内插桩细分：`InitializeComponent` ≈500–550 ms（占 ctor ≈90%）；UpdateSourceCombo+BuildTextAlignCombo ≈20–23；NewDocument ≈2–3；BindSession ≈20–26；ctor 合计 544–598 ms。`window-loaded` 在 ctor 后 ≈400 ms 触发（Show 期间），Show 返回前又 ≈400 ms。
  - 结论：完整版 ≤1 s 要砍 ~0.5–0.7 s，主战场是 MainWindow 的 `InitializeComponent`（≈0.5 s）与 Show/首次布局渲染（≈0.8 s）；进程启动→ctor 前已 ≈0.23 s，**精简版 ≤200 ms 在现有 WPF 主窗形态下不可行**，需另立轻量入口/原生壳形态（待用户定口径与范围）。（插桩代码已还原，工作区干净。）
- **用户已确认口径（2027-01-02 01:02 ask_user_question）**：① 计时终点 = **可交互（能立即点击）**；② **冷热启动同一指标都必须达标**（Lite ≤200 ms、Full ≤1 s）；③ 精简版 = **轻量剪辑：保留核心剪辑功能**。
- **框架下界实测（2027-01-02 01:03–01:08，`dotnet new wpf/winforms` 空模板 + self-contained + `PublishReadyToRun=true`，脚本同上；lab 在 `.tmp\startup-lab\`）**：
  - 空 **WPF** 窗口（WpfLab，无任何业务代码/资源）：进程→可见 **1011 / 925 / 853 ms**。
  - 空 **WinForms** 窗口（WfLab）：**573 / 210 / 232 ms**（第 1 次 573 为冷/首次，后两次 210–232）。
  - 本应用强制 `LITECUT_STARTUP_SHELL=1`（保留全部启动准备工作 + 一个空 WPF `Window` 代替 MainWindow）：**1032 / 950 / 883 ms**（phases 例：theme=168 → show=930）——与空 WPF 模板同量级。
  - 只给应用本体开 ReadyToRun（`.tmp\publish-r2r`）：**1765 / 1454 / 1462 ms** vs 发布基线 1875 / 1368 / 1412 ms，无显著变化；框架程序集大小与 runtime pack 相同（已自带 R2R 镜像）。
  - **结论**：WPF 本身的空窗启动就 ≈0.85–1.0 s（冷启动更慢）→ 完整版「冷/热都可交互 ≤1 s」在 WPF 上几乎不可能；精简版「冷/热 ≤200 ms」在 WPF 下完全不可能，.NET WinForms 也仅为热启动 210–232 ms、冷 573 ms，**达不到 200 ms（冷）**。要继续满足 200 ms/1 s，只有改技术栈（如精简版做原生 Win32/其它无框架壳；完整版也需放弃 WPF 或放宽指标）或放宽指标。待用户决策：放宽阈值 / 换原生技术栈（需 C++ 工具链，本机未见 MSVC/vswhere）/ 重新定义指标。

## §33 2027-01-02 4K 级多层播放：每层并行解码 + 同源帧镜像（修 5 层卡死）

- 背景：用户明确的 4K 级场景 = 3440×1440@60 主屏 5 分钟 + 1080p@60 手部 PiP 5 分钟，至少扛住 4K60；另做 5 层极端压测。夹具、测量脚本、逐次结果与日志在 `.out\evidence\playback-engine\nle-perf-2027-01-02\`（原稿 `.tmp\nle-perf\`，不入库）。
- 夹具（ffmpeg NVENC 从 `X:\WXYmusic\PIKASONIC_ナナツカゼ\Nanatsukaze - 七ツ風.mp4` 循环生成；真实 4K60 源；用户成片 HEVC 2580×1080@60 4:15 `E:\False folder\游戏截图\Replay 2026-12-19 14-55-17.mp4`）：
  - `target_2layer`：3440×1440@60 5:00，V1 main 3440×1440@60 全屏 + V2 hand 1080p60 PiP（x3150 y1260，scale 0.24，muted），A1 main 音频。
  - `stress_4layer`（240s）：main + hand + nana×2（同源同时间映射，两个 0.28 缩放 PiP）+ main 音频。
  - `stress_5layer`（240s）：main + hand + nana×3（v5/v4/v3，同源同映射，最顶层 v5 0.24/opacity .85、v4/v3 0.28）+ main 音频。
  - `replay_2580x1080`（255.06s，V1 full）、`nana_4k60_single`（3840×2160@60，30s，V1 full）。
- 第一轮（单解码线程）基线：4 层约 superseded 14、stalls 12（12s）；5 层 presented 约 50–90 帧/12s，dropped 约 2500–2750，基本 0.8s 后不再出新场景。`LITECUT_PB_DIAG` 读统计：同步 `ReadFrame` 逐层串行（4K60 nana ~6.8ms/帧 + main ~3.8ms + hand），5 层每轮解码 >16.7ms；单解码线程不是被 15ms 睡眠卡住，而是被阻塞式读取卡住。
- 解码能力实测（PlaybackBench）：单路 4K60 nana ≈147fps、main ≈261fps；5 进程并发 nana×3 约 44–47fps + main 50fps + hand 88fps ⇒ 聚合约 280fps，低于 5 路所需 300fps；4 进程并发 nana×2 55.9 + main 59 + hand 102.7 ≈ 273fps，高于 4 层所需 240fps。故 4 层可行、5 层不同源超硬件聚合上限。
- 改法 A：`PlaybackSession` 每视频图层一条解码线程（`Layer.Worker/Wake/Stop`，`DecodeLayer`；删 `DecodeLoop`）。`_sceneEmitGate` 串行 TickAt/EmitScene（暂停/缓冲期间各 worker 的预览上屏）、`_gpuSoftwareGate` 串行预览上屏与软解上传（硬解 `mf-hw` 读取不占此锁）。seek 时先同时 Stop + 唤醒并 join 全部旧 worker，再重建；有消费即 `WakeAllDecoders`。`Dispose` 也先 Stop 再 join 后释放。
- 改法 B（关键）：**同源帧镜像**。`DecodeGroupKey = (AssetPath, StartUs, EndUs, SourceInUs, Speed, FpsNum, FpsDen)` 完全相同的可见图层只由轨道序最前的 leader 解码；follower 置 `Decoder=null、MirrorOf=leader`，`TickAtCore` 中 leader 换帧时把同一个 `candidate` 指针赋给 follower 的 `Shown`（借用不持有、不 Dispose），`_presented` 按层累计，`_layers` 按 TrackIndex 降序保持上层在前。Rebuild/ApplySeek/Dispose 只在 owner（`MirrorOf is null`）时 Dispose `Shown`，follower 的旋转元数据取 leader。5 层实际只解码 3 路（nana / main / hand）。混合解码保留为 ≥5 个**不同组**时的后备（按组数而非可见层数触发；本次 3 组，不触发）。
- 验证（Release 构建 0 警告 0 错误；测试 127/127；A1 有真实音频，`audio=mix peak≈1.0 underrunFrames=0 audioError=""`）：
  - 12s（预热 5s；`pb-mirror-*`）：target2 firstFrame 203.8ms，sceneBlits 731，presented 1462，dropped 0，superseded 0，stalls 2，maxGap 39.3ms，cpuAvg 117.9%，gpuAvg 18.8%，ws 409.4MB；stress4 firstFrame 282.4，sceneBlits 760，presented 2880，dropped/superseded 0/0，stalls 2，maxGap 35.9ms，cpu 92.5%，gpu 21.5%，ws 544.4MB；stress5 firstFrame 287.1，sceneBlits 740，presented 3595，dropped/superseded 0/0，stalls 2，maxGap 40.4ms，cpu 108%，gpu 22.9%，ws 544MB；replay firstFrame 189.6，sceneBlits 730，presented 730，dropped/superseded 0/0，stalls 1，maxGap 32.6ms。
  - 60s（`pb-mirror-*-60s`）：stress5 firstFrame 314.8，sceneBlits 3886（≈60/s），presented 18060，decoded 10854，dropped/superseded 0/0，stalls 1，maxGap 33.1ms，underrun 0，cpuAvg 89.6%，gpuAvg 25.5%，ws 520.2MB；`playback-stats` 10–50s `lagUs` −6.5～−8.2ms（无累积漂移）。target2：sceneBlits 3601，presented 7202，dropped/superseded 0/0，stalls 1，maxGap 31.2ms，lagUs −4.2～−6.2ms。replay：sceneBlits 3604，presented 3604，dropped/superseded 0/0，stalls 2，maxGap 38.6ms，lagUs −4.9～−8.2ms。
  - 结论：5 层（实际 3 路不同源解码）在 3060 Ti 上稳定 60fps 上屏、零丢帧、零欠载；启动阶段偶发 1 次 33ms 级间隔在 60s 长跑中不增长。目标场景（main 3440×1440 + hand PiP）首帧 133–204ms、60fps 稳定。
- 限制：帧镜像仅适用于素材文件/入点/起止/速度/帧率完全相同的映射；若真实工程把同一 4K 素材以不同入点或速度用作多个 PiP，则仍按多路不同源，受 NVDEC 聚合解码能力上限约束。5 路不同源 4K60 超出上限，目前只有混合解码后备（实测约 30fps/层，不到 60），还未做其他降级策略。未改导出路径；未重新打包发布。

## §34 2027-01-02 导入素材箱：后台并行探测 + 去掉导入后的 UI 停顿

- 场景：选中/传入 4 个本地 4K60 H.264 文件（每个 4:20，带真实 AAC 音轨），点「否（仅入箱）」后测「到 4 个 `import-asset` 齐全」的耗时，以及 UI 响应。脚本 `.tmp\nle-perf\measure_multi_import.ps1`；UI 响应用独立 `UiWatch` 线程（`ThreadPriority.Highest`，每 4ms 向主窗 `SendMessageTimeout(WM_NULL)`），分别记录点击→入表完成、导入期间、导入后的最大间隔；>40ms 记入 `uiLongGaps`。多文件命令行触发的 `#32770` 确认框需用 Win32 `EnumWindows` 查找（PS7 的 UIA RootElement 不列出该 owned 对话框）。
- 改前（`d8f275b`，`ImportFiles` 在 UI 线程逐个同步 `MediaProbe.Probe`；同脚本同口径）：`multi-sync-base-watch-1/2` chooseToImports **948.3 / 971.2ms**，uiMaxGapDuringImport 80 / 142ms，uiMaxGapPostImport 106 / 203ms；导入期间 60–142ms 间隔多次。4 次探测约 162 / 333 / 305ms 串行占用 UI 与等待时间。
- 改动：
  - `MainWindow.ImportFiles` → `ImportFilesAsync`：用 `ConcurrentQueue<ImportCandidate>` + 最多 `ImportProbeParallelism = 4` 个 `LongRunning` worker 并行做 `FileInfo`/`MediaProbe.Probe`；探测结束回 UI 线程按原顺序构建 Asset、落表、打日志、序列适配、后台波形/代理队列；探测期间 `_project` 被替换则以 `import-discarded` 丢弃这批；所有入口（`ImportDialog`/`ImportFromShell`/`ImportToTimelineAsync`/`ImportDroppedFilesAsync`/`Window_Drop`/`AddFilesAsync`）改为 async 链。`MediaProbe` 无共享可变状态（静态只读 Regex），可并行读。
  - 干净版异步探测首次测得 choose 约 307.9–340.8ms、导入期间 15–24ms（`multi-async-4x4k-e/f`、`multi-audio-nowaveform`），但导入后 0.8–1.5s 出现 145–338ms 停顿。逐项排除：关波形仍有 145ms 停顿（`multi-audio-nowaveform`）→ 缩略图；关缩略图只剩 41–51ms 脉冲（`multi-audio-nothumbs`）→ 波形；`multi-audio-nothumbs-nowave` 导入后 19ms 无长停顿。对照 `multi-async-4x4k-noaudio`（4 个无音轨副本）仅 26ms，也支持波形归因。
  - 缩放图根因：`AssetRow.EnsureThumbnail` 在 `Task.Run` 中对 4 个素材并发起 4 个 ffmpeg（每个解 4K 一帧）；4 个进程 + 波形 ffmpeg 在 12 核上抢占，UI 出现长间隔。修法：`AssetRow` 加静态 `SemaphoreSlim ThumbGate(1,1)`，一次只抽一个缩略图；`MediaProbe.ExtractThumbnail` 调 `RunBinary(..., belowNormal: true)`，启动后把 ffmpeg `PriorityClass` 设 `BelowNormal`（不影响 Probe）。
  - 波形根因：`EnsureWaveformsAsync` 在 UI 线程调 `WaveformCache.LoadOrBuildAsync`，其同步前缀 `Process.Start`（及缓存检查）每次在 UI 上卡约 41–51ms；`Timeline.SetWaveform` 本身 setMs≤0.2ms。修法：`await Task.Run(() => WaveformCache.LoadOrBuildAsync(...))`，进程启动/管道读取全在后台线程，完成后回 UI 写 `_waveforms` + `InvalidateVisual`。
- 修复后（`multi-async-fixed-1/2`，3s 观察窗）：chooseToImports **335.1 / 302.3ms**；uiMaxGapDuringImport **23 / 21ms**；uiMaxGapPostImport **27 / 25ms**，无 >40ms 长停顿；4/4 入表，`import-asset` 间隔 <10ms。Release 构建 0 警告 0 错误，测试 127/127（4.5s）。
- 限制：只测本地 4K 文件入箱及入箱后缩略图/波形后台补齐；未改「直接上时间线」后的预览路径；未改导出、未重新打包发布。4 个音频文件的波形/缩略图仍在后台约 1.5–2.5s 补齐，但不再卡 UI；此前 NAS（X: SMB）上一次 6.6s「插入」偶发在冷/热/清缓存重测均未复现（`ins-nana-x2/x3/x4-coldframes/xfresh` 126.8–253.7ms），按外部存储瞬时抖动记录，不当作代码缺陷。
- 证据：`.out\evidence\playback-engine\nle-perf-2027-01-02\import\`（对照与最终 run 的 result.json/applog.txt）；脚本 `.tmp\nle-perf\measure_multi_import.ps1`（副本已进证据目录）。

## §35 2027-01-02 导出验证：目标双层工程（3440×1440@60 + 1080p PiP + 真实音轨）

- 夹具：`.tmp\nle-perf\fixtures\export_target2_8s.lcproj`（`target_2layer` 截短为 8s；V2 `hand` 置 `x=3000,y=1260,scaleX=scaleY=0.24`；V1 `main` 全屏；A1 音频 clip 引用 `main` 的真实 AAC 音轨）。
- 方式：`.tmp\nle-perf\measure_export.ps1` 启动 Release exe 打开工程 → UIA 在后台 job 里 Invoke `ExportButton`（`ShowDialog` 会阻塞调用线程）→ 等导出窗口出现 → `OutputPathBox.SetValue` → Invoke `StartButton` → 轮询 `StartButton.IsEnabled` 直到恢复，读 `ProgressText/ErrorText` 与 app 日志。注意主窗口顶层 class 是 `HwndWrapper[LiteCut;;…]`（不是 `Window`），PowerShell `Start-Job` 传句柄要传 `Int64` 再在 job 里转 `IntPtr`。
- 结果（`export-target2-8s`，ok=true）：点击开始→可再次点击 **27,576.6ms**（x264 medium 实际编码吞吐约 17.4fps，约 0.29× 实时）；输出 `target2_8s.mp4` 11,824,754 B。`ffmpeg -i`：8.00s，H.264 High yuv420p bt709 **3440×1440@60**，AAC LC **48kHz stereo** ~195kb/s，总码率 11,824kb/s；`ffmpeg -i out -map 0:v:0 -f null -` 解码 **480 帧**（60×8，无缺帧）；app 日志有 `export-done`，`errorText` 为空。
  - 几何：按 `LayerGeometry` 口径 `Fit(3440×1440, 1920×1080)=2560×1440` 居中（本地边界 x 440–3000），再以 anchor(0.5,0.5) 围绕 (3000,1260) 缩放 0.24 ⇒ 手部可见矩形 **x 2693–3307, y 1087–1433（614×346）**；导出帧 1.0s 该区域与手部源帧等比缩放后 **MAE 3.195、相关系数 0.9892**；主画面区域 MAE 1.394（编码差）；与预览共用同一几何公式（`src\LiteCut.App\Preview\LayerGeometry.cs:9-24`），导出未偏位/未漏层。@1s 帧见证据 `target2_8s_frame_1s.png`（手部小窗完整在画布内）。
  - 音画同步：导出音轨（AAC→PCM 48k mono）与 main 源音轨同法解码后做互相关，最佳偏移 **+239 采样 ≈ 4.98ms**（导出音频相对源约滞后 5ms，远小于 1 帧 16.67ms），波形归一相关 **0.9974**；RMS 导出 0.1474 / 源 0.1414（alimiter/apad 正常差），8.00s 共 384000 采样、无静音/无截断。
- 限制：只验证 8s 截短工程（整段 5min 按同吞吐预计约 17–18min，未跑完）；默认档是 libx264 medium 软编，不是硬件编码；本次未改导出代码、未改播放代码、未重新打包发布。
- 证据：`.out\evidence\playback-engine\nle-perf-2027-01-02\export\`（`result.json`、`applog.txt`、`verify_export.json`、`verify_export.py`、`measure_export.ps1`、`export_target2_8s.lcproj`、`target2_8s_frame_1s.png`、`target2_8s.mp4`）。

## §36 2027-01-02 顺序播放跨段、偏好迁移、帧率显示与导出进度条修复

- 顺序播放跨剪辑黑屏（用户实测：4K 主片段播完接下一段时画面卡黑、时间线却继续走）：
  - 根因：`PlaybackSession` 只在 seek 时 `RebuildLayersLocked`，顺序播放越过剪辑 `EndUs` 后图层仍对应旧剪辑，`EmitScene` 找不到新剪辑的帧。
  - 修法：新增 `LayersCoverTimeline(timelineUs)` 对比各视频轨在当前位置的剪辑与 `_layers`；不一致时由 tick 线程 `RebindAtBoundary` → `StartLayerRebind(target, pendingSeek:false)`（从 `ApplySeek` 抽出复用）：先暂停时钟、同时唤醒并 join 旧 worker、释放队列/Shown、按当前位置重建并启动新 worker，预缓冲完成后由 `Step` 的 Buffering 分支从目标位置重启时钟。`_sceneEmitGate` 只护状态/清帧，join 在锁外，避免旧 worker 卡在 `EmitScene`。
  - 夹具 `.tmp\nle-perf\fixtures\boundary_2clip_4k.lcproj`（`.tmp\nle-perf\make_boundary.py` 生成）：3440×1440@60；V1 0–7s 为 1080p hand，7–14s 为 4K main；A1 两段真实音轨；V2 空。
  - 实测 `pb-boundary-2`（10s，3s 预热，片长 14s）：`ok=true`；`ps-boundary {"tl":7003311,"target":7003311}`；`ps-play bufferReadyMs=35.77`；`pc-state Playing→Starting→Playing`；边界前最后 emit 6,975,288@16:16:16.574 → 边界后首个 7,004,440@.631（约 57ms 重缓冲），随后到 10,010,369…10,076,307 连续；`firstFrameMs=109.7 bufferMs=26.3 decoded=612 presented=606 dropped=0 superseded=0 stalls=3 maxGapMs=41.6 underrun=0 peak=0.9245 audio=mix`；`atUs=10,074,095`，`audioPosUs=10,079,439`；wsMax 397.2MB；CPU 平均 63.2%；GPU 平均 17.5%。`pb-boundary-1` 用 20s 测 14s 片：播到片尾 840 帧正常收尾（收尾后 underrun 3936 是音频追着已结束的时钟，不是播放中欠载）。
  - 限制：跨段有约 36–57ms 的主动重缓冲停顿（计入 `stalls`，不丢帧、不黑屏、不累积漂移）；只测了单视频轨跨段（1080p→4K），多视频轨同时换组的顺序播放未专门测。
- 预览来源被旧偏好自动切代理（用户设置里明明是原画，日志却出现 720p `proxy-enqueue`）：
  - 根因：`Preferences` v1 的旧字段 `PreviewQuality`（高/中/低，只是旧预览抽帧画质）在迁移时被映射成 1080p/720p/540p 代理预设；升级后 `Version=1` 的 `previewSource:"720p"` 每次加载都保留。
  - 修法：`Preferences.Load` 对 `Version < 2` 的落盘文件把 `PreviewSource` 重置为 `original` 一次，`Normalize` 把 `Version` 升到 2；旧 `PreviewQuality` 的 high/medium/low 一律迁回原画；v2 用户手选代理后保存保持。代理只会在用户手动选预设后入队，播放时仍按原行为让路/挂起。
- 导出帧率显示 `60000/1000` → `60`：`ExportSettings.FpsText` 用 GCD 约分，整数帧率不带 `/1000`，30000/1001 这类真分数保持；输入框回填与导出参数不变。
- 导出进度条（用户实测：长时间停在 100%、“已完成”与实际不符、收尾文案与数字来回闪）：
  - 根因：ffmpeg `-progress` 同时输出 `out_time_us=` 与遗留命名的 `out_time_ms=`，**两者单位都是微秒**；`ExportService.ParseProgress` 把 `out_time_ms` 再 ×1000，out_time 放大 1000 倍（8s 片编码约 8ms、467s 片约 0.47s 后 fraction 就 ≥1）。旧窗口在 100% 停住；新加 Finalizing 后同一进度块先报真实小数再被 out_time_ms 误报“收尾”，于是数字↔收尾文案来回闪。
  - 修法：`ParseProgress` 对 `out_time_ms` 不再 ×1000（单测固定）；`ExportProgress` 增 `Finalizing`；ffmpeg 仍运行时进度封顶 99%，最后一帧编码完（out_time 到片尾）只显示“正在完成收尾…”，进程成功退出才由窗口置 100% + “已导出：路径”；失败时进度条归零、进度区显示“导出失败 — 详情见下方”，下方 `ErrorText` 保留日志路径；取消也归零。ffmpeg stdout/stderr 以 UTF-8 读取，日志里的中文路径/中文输出不再乱码。ETA：前 2% 显示“正在估算剩余时间…”，之后对总耗时估计做指数平滑（每 ≥400ms 更新，0.75 旧 + 0.25 新），避免早期几帧从几分钟跳到几十秒。三语新增 `export.estimating`、`export.finalizing`、`export.failedState`。
  - 实测正常导出 `export-v3-progress-8s-b`（8s 截短目标双层工程，界面真实点击）：`ok=true`，点击到完成 28.0s；46 个进度采样中 44 个数字进度从 2% 单调升到 99%（无回退、无收尾/数字交替；2%→5%→7%→10%…→83%→99%→已导出），`finalizeSeenMs=null`（本片最后一块 out_time 未到 1.0，99%→已导出只隔 125ms）；输出 11,824,754B，仍为 8.00s / H.264 High 3440×1440@60 + AAC 48kHz stereo，480 帧；`errorText` 空。
  - 实测失败态 `export-v3-fail-locked`（测试脚本独占锁住输出文件）：约 0.2s 后进度区显示“导出失败 — 详情见下方”，进度条归零；`ErrorText` 指向日志；日志 stderr 含 `Error opening output ... Permission denied`，中文路径正常；该 run 的 `ok=false` 是预期（脚本按成功态判定）。
  - 限制：只复测 8s 截短；5min 长导出未在本轮重跑；ETA 为平滑后的估算，片尾仍可能高估 1–2s；99% 到 100% 的收尾时长取决于 faststart 重写索引耗时。
- 构建 Release 0 警告 0 错误；全量测试 **130/130**（4.6s，新增进度解析单测；偏好迁移与帧率显示单测已并入）。测试包 `Alpha_v0.9.6` 见 CHANGELOG / HANDOFF。
- 证据：`.out\evidence\playback-engine\nle-perf-2027-01-02\fixes-2027-01-02\`（`pb-boundary-2`、`export-v3-progress-8s-b`、`export-v3-fail-locked` 的 `result.json`、`applog.txt`；失败导出日志；`make_boundary.py`、`boundary_2clip_4k.lcproj`、`measure_export.ps1`、`measure_playback.ps1`；`v3_progress_8s.mp4`）。

## §37 2027-01-02 暂停态跳时间轴后音画不同步（小修 `Alpha_v0.9.6-01021644`）

- 用户反馈：v0.9.6 测试中「跳时间轴直接音画不同步」。
- 根因：暂停/预热态拖时间轴走 `MainWindow.RequestScrubPreview` → `RequestPreview(us, allowPausedScene:true)` → `PlaybackController.SeekPausedStill(us)` → `PlaybackSession.Seek(us - Snapshot.FromUs)`；视频图层与时钟位置按新位置跳转，但 `AudioPipe` 的 ffmpeg 混音仍是按旧会话起点 `fromUs` 生成的顺序流，`WasapiAudioSink` 恢复时直接继续从旧管道读，`WasapiAudioClock.Resume()` 也不重置 sink/管道。`QueuePreheat` 150ms 后的 `Prepare` 与按播放后的 `StartOrResumeNative` 又都因位置相同而复用旧会话，导致播放时画面在新位置、声音仍从旧起点开始。播放中跳转走 `Play(us)` 会重建会话，所以此前的 130 条测试与播放 bench 都没有覆盖到这条复用路径。
- 修法（`src\LiteCut.App\Playback\PlaybackController.cs`）：
  - 新增 `_nativePausedAudioStale`；`SeekPausedStill` 记录跳前位置，`eng.Seek` 成功后若位移 ≥ 1ms 置位。
  - `StartOrResumeNative` 的「Paused 同位置」「Buffering 同目标」复用条件都要求 `!_nativePausedAudioStale`；不满足则 `DisposeEngine` 并按 `fromUs` 重建 `PlaybackSnapshot`、`AudioPipe`、`WasapiAudioClock`、解码器与会话。
  - `Prepare` 仅在未 stale 时允许 Buffering/同位置早退，否则同样按目标位置重建，使暂停等待 150ms 后的预热引擎本身已带正确音频管道。
  - 新建引擎与 `DisposeEngine` 清除 stale 标记；播放中 `Seek(us)` / `Play(us)` 的既有重建行为不变。
- 排查用音频抓包（`src\LiteCut.App\Playback\Engine\WasapiAudio.cs`）：`WasapiAudioSink` 读取环境变量 `LITECUT_AUDIO_TAP`，在 Prime/Pump 把 PCM 写入设备缓冲的同时追加写入 s16le 文件；未设置环境变量时不创建文件、零开销，仅用于验证，不改变播放路径。
- 验证（`.tmp\nle-perf\measure_seek_sync.ps1`：打开 `export_target2_8s.lcproj`（实际 14s：0–7s hand 1080p，7–14s main 3440×1440@60，A1 两段真实音轨）→ 预热 → 点 End 再按 PrevFrameButton 60 次到 13,000,000us → 等 1.8s → Play 2.5s）：
  - 改前 `seek-bug-prefix-1` / `seek-bug-tap-prefix-1`（对照组）：点 End 后进入暂停预览，播放日志 `playback-start fromUs=13000000`，但整个日志只有一次 `native-engine-start fromUs=0 endUs=14000000`，没有重建引擎或音频命令。
  - 改后 `seek-fix-1` / `seek-fix-tap-1`：跳后日志出现 `native-engine-start fromUs=13000000 endUs=14000000`，新的音频命令为 `-ss 6 -t 1 -i main_...mp4`（时间线 13–14s 对应 main 源 6–7s），随后 `playback-start fromUs=13000000`。
  - PCM 互相关（48kHz 单声道，0.25–0.5s 窗，2ms 步长，滞后单位 sample，取最大）：改前 tap（RMS 0.0191）对旧起点参考 `hand_0-1s` **0.9982 @ -240**，对正确位置 `main_13-14s` 仅 0.4346；改后 tap（RMS 0.144）对 `main_13-14s` **0.982 @ -240**，对 `hand_0-1s` 0.4664。RMS 0.144/0.0191 分别与参考 0.137/0.0169 吻合；-240 样本≈5ms 为同源抽取的固定延迟，远小于 1 帧 16.67ms。
  - 跨段回归 `pb-boundary-after-seekfix`（boundary_2clip_4k，播 10s）：`ok=true firstFrameMs=218.4 bufferMs=33.6 decoded=601 presented=595 dropped=0 superseded=0 stalls=3 maxGapMs=40.7 underrun=0 audio=mix`，无黑屏/漂移。
- 构建 Release 0 警告 0 错误；全量测试 **130/130**（4.7s）。未升版本号（按用户口径这是 bugfix）：仍基于 `Alpha_v0.9.6`，加小修复尾缀 `Alpha_v0.9.6-01021644`（01-02 16:44）；`AssemblyVersion`/`FileVersion` 保持 `0.9.6.0`。
- 证据：`.out\evidence\playback-engine\nle-perf-2027-01-02\seek-sync-2027-01-02\`（`seek-bug-prefix-1`、`seek-fix-1`、`seek-bug-tap-prefix-1`、`seek-fix-tap-1`、`pb-boundary-after-seekfix` 的 `result.json`/`applog.txt`、tap.raw 与参考 raw、`measure_seek_sync.ps1`、`measure_playback.ps1`）。

---

## §38 2027-01-02（Alpha_v0.9.7）：1080p 上叠未对齐 4K 素材，切入 4K 时约 0.5 s 卡顿

- **用户验收复现**：用户把 4K 素材叠在 1080p 主轨上方、两者时间没完全对齐，从 1080p 播到 4K 机位时约有 0.5 s 卡顿。新建夹具 `.tmp\nle-perf\fixtures\overlay_misaligned_pip_4k.lcproj`（V1 `hand_1920x1080_60` 0–20 s；V2 本地复制的 `nana_local` 3840×2160@60 在 4–10 s 以小窗叠加、源入点 6 s；A1 真音轨；序列 3440×1440@60）。
- **基线证据** `overlay-base-pip`（`LITECUT_PB_DIAG=1`，默认队列 6/预缓冲 4）：`firstFrameMs=171.9 bufferMs=13.0 decoded=1195 presented=1165 dropped=0 superseded=2 stalls=5 maxGapMs=139.7 underrun=0`。日志在 `tl=4,000,901us` 到达 V2 入点后先 `ps-buffering` 再 `ps-play bufferReadyMs=473.09`（播放状态 `Playing→Starting→Buffering→Playing`）；10 s 处退场的重绑 `bufferReadyMs=13.02`。根因是旧策略在每次图层集合变化时调用 `StartLayerRebind`：停掉全部活跃层与时钟、join 旧 worker，再对 4K 新层打开/定位解码器；nana 本地 H.264 GOP 为 5 s、60 fps，入点 6 s 位于 GOP 后 1 s，新解码器要解并丢弃前面 60 帧才能产出目标帧。实测抢占/等待约 0.35–0.45 s，加上预缓冲就表现为 0.5 s 卡住。
- **走过并否决的方案**：①仅把调度线程不阻塞的异步预取（仍与活跃层并发抢 NVDEC）→ `overlay-fix2-pip` `stalls=10 maxGapMs=77.3`，`ps-read-slow` 显示 V2 首读 22–112 ms、V1 也被拖到 41 ms；②按每帧 33 ms 限速追帧、提前 3.8 s 窗口，但播放中打开新 4K 硬解会话仍会拖住当前层（`overlay-fix5-pip` `stalls=5 maxGapMs=76.5`；晚入点夹具 `overlay-fix5-late` `stalls=15 maxGapMs=133.1`）；③预取改用 MF 软件解码让出 NVDEC → `overlay-fix4-pip` `stalls=122 maxGapMs=224.8 cpu≈329%`，软件解码本身跟不上 4K60，放弃。结论：**新 4K 解码会话必须在暂停/预热期就建好**，播放中只做已就绪层的接入。
- **最终实现**（`src\LiteCut.App\Playback\Engine\PlaybackSession.cs`，+487 行）：
  - 新增 `_prefetchLayers`、`_prefetchBoundaryUs`、`Layer.BufferTargetUs/IsPrefetch`；`MaybeSchedulePrefetch` 在 `Pause`/Tick 中计算下一剪辑边界：暂停/预热期前瞻 30 s（`PrefetchPausedHorizonUs=30_000_000`），播放中提前 3.8 s（`PrefetchLeadUs=3_800_000`）。
  - 解码器创建/定位放到独立预取线程（`_prefetchSetupThread` + `_prefetchSetupGen` 代际取消，Dispose 会 join）；预取层不进调度与合成，在追到入点前按 `PrefetchPaceMs=33` 限速（约 30 fps），给活跃层让出硬件解码时间；其帧进独立队列但到点前不入调度。
  - 到达边界时 `TryActivateBoundaryLocked` 把就绪的预取层**增量转为活跃层**，只替换消失/新增的层；未换的层继续在自己的 worker 上解码，时钟不停。`PlaybackScheduler.ResetLayer` 清理换层键的上一帧状态并重置 `_lastPresentedTicks`，避免把边界误计成停顿；预取未就绪/失败则回退原 `StartLayerRebind`（保证不黑屏）。
  - 全量 seek 仍走 `ApplySeek→StartLayerRebind`（旧约定不变）；`CancelPrefetch`、`StartLayerRebind`、`Dispose` 统一收尾预取 worker/解码器/唤醒句柄。
- **验证**（隔离实例/副屏，用户正在运行的实例 PID 34440 未受影响）：
  - 最终版 `overlay-fix6-pip`：`ok=true firstFrameMs=182.9 bufferMs=176.9 decoded=1211 presented=1195 dropped=0 superseded=0 stalls=1 maxGapMs=43.8 underrun=0 sceneLayers=1205 sceneBlits=845 wsMax=538.6MB cpuAvg=106.5% gpuAvg=23.2% gpuMemMax=3061MB`；唯一 stall 是启动首帧，4 s/10 s 边界不再有 70–140 ms 大缺口。`overlay-fix6-late`（V2 12–18 s 入点，真正在稳态播放中预取）同样通过，边界前后 `ps-activate` 增量接入，无大缺口。
  - 回归（`reg-*`，均 `ok=true underrun=0 dropped=0 superseded=0`）：`reg-boundary`（1080p→4K 顺序跨段）`firstFrame=153.3 buffer=146.7 decoded=608 presented=602 stalls=2 maxGap=46.8ms`；`reg-boundary-diag` 边界前 17:38:10.945→.969 连帧间隔 24 ms，`ps-prefetch`→`ps-activate`，无 `ps-read-slow`；`reg-overlay-full`（全屏 4K 叠层机位切换）`130.8/120.9ms decoded=969 presented=963 stalls=1 maxGap=42.6ms`；`reg-stress5`（3×4K+主轨+手部小窗镜像）`264.2/247.6 decoded=1488 presented=2450 stalls=0 maxGap=21.0ms gpuMemMax=3323MB`；`reg-target2`（4K 主 + 1080p 小窗）`170.8/157.7 decoded=984 presented=972 stalls=1 maxGap=31.6ms`；`reg-replay`（2580×1080@60 HEVC 实拍）`300.0/292.2 decoded=607 presented=601 stalls=0 maxGap=20.3ms`。
  - Release 构建 0 警告 0 错误；全量测试 **133/133**（5.4 s）。
- **限制**：暂停/预热期只预取暂停点之后 30 s 内最近的边界；更远边界会在靠近时于播放中准备，仍可能出现一次解码器建立引起的短卡顿（典型 40–80 ms）。5 路**不同源** 4K60 的总解码吞吐仍受 NVDEC 上限（约 280 fps），不在本轮解决范围。
- 证据：`.out\evidence\playback-engine\nle-perf-2027-01-02\v097-2027-01-02\`（`runs\overlay-*`、`runs\reg-*` 的 `result.json`/`applog.txt`、`make_overlay_fixture.py`、`measure_playback.ps1` 与夹具）。

## §39 2027-01-02（Alpha_v0.9.7）：GPU 导出配置（编码器选择、硬件解码、持久化）与隔离验收

- **新增** `src\LiteCut.Core\Export\ExportHardware.cs`：`ExportEncoderOption` + `Probe`/`Resolve`/`IsAvailable`。打开导出窗口时并行探测 `h264_nvenc`、`hevc_nvenc`、`h264_qsv`、`hevc_qsv`、`h264_amf`、`hevc_amf`（各起一次本机 ffmpeg 做微型编码，结果缓存）；`libx264`/`libx265` 恒可用，`auto` 永远可用并映射到当前最佳可用项（本机 RTX 3060 Ti → `h264_nvenc`），不可用项在 UI 里禁用/回退。
- **设置**（`ExportSettings` / `Preferences`，随导出窗口写入 `.tmp\publish\Config\preferences.json`）：`exportEncoder`（默认 `auto`，Normalize 非法值回退）与 `exportHardwareDecode`（默认 `true`）；旧偏好文件缺字段时按默认加载。`ExportWindow.xaml(.cs)` 增加编码器下拉、硬件解码勾选框、可用性/回退说明行；`PresetHint` 实时显示最终编码器（如 `容器 MP4 · 编码 h264_nvenc`），三语 `Strings.*.json` 补齐键；`-hwaccel auto` 会插到对应 `-i` 前。
- **参数映射**（`ExportPlanner`）：NVENC（H.264/HEVC）`-preset p5 -tune hq -rc vbr -cq <Crf> -b:v 0`，HEVC 加 `-tag:v hvc1`；QSV `-global_quality <Crf>`；AMF `-rc cqp -qp_i/-qp_p <Crf>`；CPU H.264 维持原 `libx264` 参数，HEVC 用 `libx265 -preset medium -tag:v hvc1`；VP9 预设不被硬件覆盖。加速开关关闭时不加 `-hwaccel`。滤镜、合成、文字栅格化仍走 CPU，本轮只加速解码与编码。
- **测试**：`tests\LiteCut.Tests\ExportTests.cs` 新增 3 条（各 GPU 编码器参数与 `-hwaccel` 位置/开关、真实本机 ffmpeg 探测与回退、偏好持久化/非法值归一化）并更新 6 条旧断言（`auto` 在 3060 Ti 上解析为 `h264_nvenc`）；首次 132/133 后正确修正两条断言（`-hwaccel` 位置受音频输入干扰、AMF 用自身预设 CRF），最终 **133/133（5.4 s）**；Release 构建 0 警告 0 错误（3.32 s）。
- **实测**（全部走副屏隔离实例：`LITECUT_INSTANCE_SUFFIX=nleperf`、`LITECUT_WINDOW_X=-1920`、窗口 1500×880，不抢焦点、不杀用户正在运行的 `LiteCut.exe` PID 34440；使用 `measure_export_nle.ps1` 与 `measure_playback.ps1`）：
  - `export-nvenc-8s-b`（auto→h264_nvenc，导出窗口提示 `容器 MP4 · 编码 h264_nvenc`）：`ok=true exportClickToDoneMs≈16195`、`errorText` 空、进度 30 个采样单调平滑，输出 25,736,724 B；ffprobe 复核 8.00 s / 3440×1440@60 / H.264 Main `avc1` yuv420p bt709 25,526 kb/s + AAC 48 kHz stereo 195 kb/s，编码器 tag `h264_nvenc`；解码 0 错误。单独抽帧查看 `export_nvenc_frame_1s.png`：右下角 PiP 完整、主画面正常。
  - `export-hevc-nvenc-8s`（手动偏好 `hevc_nvenc` + 硬解开）：15,717 ms、提示 `hevc_nvenc`、错误空，输出 20,526,824 B；ffprobe：HEVC Main `hvc1` yuv420p 3440×1440@60 20,316 kb/s + AAC 48 kHz stereo，tag `hevc_nvenc`，解码 0 错误。另用 lavfi 1 s 小样本验证真实 `-c:v hevc_nvenc ... -tag:v hvc1 -movflags +faststart`。
  - `export-cpu-x264-8s-b`（手动 `libx264` + 硬解关）：35,966 ms、提示 `libx264`、输出 11,824,754 B。相对 CPU 基线约 **2.2×**（16.2 s vs 36.0 s，同 8 s / 3440×1440@60 项目）。
  - 首次 `export-cpu-x264-8s` 因自动化偶发抓到无标题瞬态窗口报 `export controls not found`（脚本已加标题匹配加入 `Export|导出` 后重跑通过）；失败结果保留在证据里。
- **隔离支持**：`src\LiteCut.App\App.xaml.cs` 仅在测试环境变量存在时把单实例 Mutex/管道名加后缀（`LITECUT_INSTANCE_SUFFIX`），并按 `LITECUT_WINDOW_X/Y/W/H` 放置窗口；正常启动默认行为不变。
- **证据**：`.out\evidence\playback-engine\nle-perf-2027-01-02\v097-2027-01-02\`（`runs\export-*` 的 `result.json`/`applog.txt`、`measure_export_nle.ps1`、`export-out\export_hevc_nvenc_8s.mp4`、`export-out\export_nvenc_frame_1s.png`、`export-out\test_hevc_nvenc.mp4`）。
