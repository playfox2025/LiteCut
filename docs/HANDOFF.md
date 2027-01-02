# LiteCut 交接文档（维护与持续更新）

> 更新：2027-01-02（见 §7「启动指标 / 两版方向等用户重新决定」交接） · 交接给下一个会话。旧版流水账（含 Alpha 各版本详细变更、设计决策与坑）已归档到 [docs/archive/HANDOFF-2026-12-19.md](archive/HANDOFF-2026-12-19.md)；本文只放「现在是什么状态、怎么维护、接下来做什么」。

> 追加（2027-01-02 17:50，测试版 **`Alpha_v0.9.7`**，未合 main、未发 Release/tag）：按用户验收反馈修 4K 叠层切入卡顿并新增 GPU 导出配置。①**播放**（`PlaybackSession.cs` +487）：根因是层集合变化就 `StartLayerRebind` 停全层/时钟并新建 4K 解码器，nana 5 s GOP、入点 6 s 要丢解 60 帧，基线 `overlay-base-pip` 跨入 4K 边界 `bufferReadyMs=473.1ms`、`stalls=5 maxGap=139.7ms`；现暂停/预热期预取 30 s 内最近边界的解码器（异步 setup 线程，预取层 33 ms/帧让路），播放中提前 3.8 s，边界到点用 `TryActivateBoundaryLocked` 增量接入（`PlaybackScheduler.ResetLayer`），未就绪回退重绑。最终 `overlay-fix6-pip`：`stalls=1 maxGap=43.8ms`（只剩启动首帧）；`reg-boundary/boundary-diag/overlay-full/replay/target2/stress5` 全部 `ok=true dropped=0 superseded=0 underrun=0`，边界连帧 24 ms，普通 20–32 ms。②**导出 GPU 配置**：新增 `ExportHardware.cs`（并行探测 NVENC/QSV/AMF 六种 H.264/HEVC 编码器，CPU 恒可用，auto 选最佳，不可用禁用/回退）；`ExportSettings`/`Preferences` 存 `exportEncoder` 与 `exportHardwareDecode`（默认 auto/true，非法归一）；`ExportWindow` 加编码器下拉、硬件解码勾选、实时提示最终编码器；`ExportPlanner` 按编码器映射参数（NVENC p5/hq/vbr/cq/b:v 0、hvc1；QSV global_quality；AMF cqp；libx265 medium；VP9 不覆盖；`-hwaccel auto` 置于对应 `-i` 前），滤镜/合成仍 CPU。实测 8 s 3440×1440@60：`export-nvenc-8s-b` 16.2 s（h264_nvenc，25.7 MB）、`export-hevc-nvenc-8s` 15.7 s（hevc_nvenc，20.5 MB，ffprobe hvc1/hevc_nvenc）、`export-cpu-x264-8s-b` 36.0 s（libx264），约 2.2×；抽帧看过 PiP 正常。③`App.xaml.cs` 仅在 `LITECUT_INSTANCE_SUFFIX`/`LITECUT_WINDOW_*` 环境变量存在时隔离单实例/管道与窗口位置，全部实测在副屏跑，未动用户正在运行的实例。构建 Release 0 警告 0 错误；全量测试 **133/133**（5.4 s，新增 3 条 GPU 导出测试并更新 6 条旧断言）。本版版本号按用户要求 +1：`Alpha_v0.9.7` / `0.9.7-alpha` / Assembly & File 0.9.7.0。测试包：绿色包 `dist\LiteCut-Alpha_v0.9.7-win-x64-green.zip` **99,522,746 B** SHA256 `d9bbf2dd8e92c8ec05b73fe4a85f249abef487dcb369aff6f8052595cfa2d02c`（270 条目、含 exe/ffmpeg、不含 Config）；安装包 `dist\LiteCut-Alpha_v0.9.7-win-x64-setup.exe` **69,772,904 B** SHA256 `da088d24d7e8cd17f817f0a2ef679e47e98102759ace9aa5f48e9d88ab2ed531`；`dist\SHA256SUMS.txt` 顶部加新两行。证据 `.out\evidence\playback-engine\nle-perf-2027-01-02\v097-2027-01-02\`，细节 `docs\PLAYBACK-ENGINE-PLAN.md` §38/§39。原 v0.9.6 记录保留在下方。

> 追加（2027-01-02 16:44，**小修复，不升版本号**）：`Alpha_v0.9.6-01021644`（**未合 main、未发 Release/tag**，只在 `exp/gpu-proxy-encode`）：修用户验收反馈「跳时间轴直接音画不同步」。根因：暂停/预热态 `SeekPausedStill`/`PlaybackSession.Seek` 只跳视频层与时钟，`AudioPipe` 仍从旧会话起点顺序出声；`Prepare` 与 `StartOrResumeNative` 同位置复用又阻止重建。修法：`PlaybackController` 加 `_nativePausedAudioStale`，暂停跳转位移 ≥1ms 置位；复用/`Prepare` 早退都要求未 stale，否则按 `fromUs` 重建会话、快照、`AudioPipe` 与时钟；新会话/`DisposeEngine` 清零。另在 `WasapiAudioSink` 加 `LITECUT_AUDIO_TAP` 抓包（未设零开销）。验证：改前录音 RMS 0.0191，与 `hand_0-1s` 相关 0.9982、与正确 `main_13-14s` 仅 0.4346；改后 RMS 0.144，与 `main_13-14s` 相关 **0.982**、与旧起点 0.4664，最佳滞后 -240 样本≈5ms（<1 帧 16.67ms）。跨段回归 `pb-boundary-after-seekfix`：firstFrameMs 218.4、bufferMs 33.6、decoded 601/presented 595、dropped 0/superseded 0、stalls 3/maxGap 40.7ms、underrun 0。构建 Release 0 警告 0 错误；全量测试 **130/130**（4.7s）。小修复包：绿色包 `dist\LiteCut-Alpha_v0.9.6-01021644-win-x64-green.zip` **99,511,976 B** SHA256 `d8e3dfb0c5109b7ae76dca16ab259c49624cd07d1d6d069db7b028aa4966de34`；安装包 `dist\LiteCut-Alpha_v0.9.6-01021644-win-x64-setup.exe` **69,759,962 B** SHA256 `b1f55eb292341ab547290a4af2ef4ce5bc9bbad68f70da2d8f800419ca08eb73`；未跑冷启动/空闲内存测量。证据 `.out\evidence\playback-engine\nle-perf-2027-01-02\seek-sync-2027-01-02\`，细节 `docs\PLAYBACK-ENGINE-PLAN.md` §37。原 v0.9.6 记录保留在下方。

> 追加（2027-01-02 16:30）：**按用户对 `Alpha_v0.9.5` 的验收反馈修复并出测试包 `Alpha_v0.9.6`**（未合 main、未发 Release/tag，只在 `exp/gpu-proxy-encode`）：①顺序播放跨剪辑黑屏：`PlaybackSession` 加 `LayersCoverTimeline` + `RebindAtBoundary`（复用 `StartLayerRebind`），`pb-boundary-2`（0–7s 1080p → 7–14s 4K，播 10s）边界 `tl=7,003,311us`、重缓冲约 36ms，`presented=606 decoded=612 dropped=0 superseded=0 stalls=3 underrun=0 audio=mix`；②`Preferences` v1 误把旧抽帧画质迁成代理 720p/1080p 的，加载时一次性重置为 `original` 升 v2，之后手选保持；③导出帧率显示约分 `60000/1000→60`（30000/1001 保持）；④导出进度条：ffmpeg `out_time_ms` 实为微秒却 ×1000，导致约 0.5s 后 100%/文案闪烁；现两者按微秒，运行中封顶 99%+收尾提示、成功退出才 100%，失败归零+“导出失败 — 详情见下方”，ffmpeg stdout/stderr 改用 UTF-8 修日志乱码，ETA 前 2% 显示“正在估算…”之后对总耗时估计做指数平滑。`export-v3-progress-8s-b`：44 个数字采样从 2% 单调到 99%（无回退/无收尾交替），28.0s，输出仍 8.00s / 3440×1440@60 / H.264 High + AAC 48k stereo / 480 帧，11,824,754B；`export-v3-fail-locked` 约 0.2s 正确显示失败态与日志路径、日志中文路径正常。构建 0 警告 0 错误，全量测试 **130/130**（4.6s）。测试包：绿色包 `dist\LiteCut-Alpha_v0.9.6-win-x64-green.zip` **99,511,650 B** SHA256 `47c8a0cf5d069318bf0fb1308ed7f715578d50c88b19126545759ab40ed7a31c`；安装包 `dist\LiteCut-Alpha_v0.9.6-win-x64-setup.exe` **69,767,316 B** SHA256 `e46048c71b99128c8c4e940f84c4764b6e3954a1c9b871418cd11b99773f0fee`；为不弹窗未跑冷启动/空闲内存测量。证据 `.out\evidence\playback-engine\nle-perf-2027-01-02\fixes-2027-01-02\`；细节 `docs\PLAYBACK-ENGINE-PLAN.md` §36。原 v0.9.5 记录保留在下方。

> 追加（2027-01-02 15:40）：按用户要求先出测试包 **`Alpha_v0.9.5`**（**未发 Release、未打 tag、未合并 main**，只打在 `exp/gpu-proxy-encode`）：绿色包 `dist\LiteCut-Alpha_v0.9.5-win-x64-green.zip` 99,510,270 B，SHA256 `1f21771f8e872cf101c0d56da9011e5ce663b2a298c32fd273680fb7723f5706`；安装包 `dist\LiteCut-Alpha_v0.9.5-win-x64-setup.exe` 69,768,939 B，SHA256 `45eaed397c70f99af4fb162e9a1cab9f4af739e3c921f2f65917c4385c58db16`。内容 = `5e04caf`（含 `d8f275b` 多层播放、`8b14868` 导入提速、`5e04caf` 导出验证文档）+ 版本号 0.9.5；构建 0 警告、测试 127/127。为不弹窗打扰，未跑 `make-package.ps1` 的冷启动/空闲内存测量。等用户验收通过后再决定合并 main / 发 Release。

> 追加（2027-01-02 15:35，本分支未发布）：**导出验证（目标 2 层 3440×1440@60 + 1080p PiP + 真实音轨）通过**。8s 截短工程经真实 UI（`ExportWindow`→`ExportService`）导出：H.264 High 3440×1440@60 + AAC 48k stereo，8.00s / **480 帧**；PiP 区域（x 2693–3307, y 1087–1433）与按 `LayerGeometry` 同公式缩放的手部源帧相关系数 0.9892、MAE 3.195，主画面 MAE 1.394；导出音频与源音频互相关最佳偏移 **+239 采样 ≈4.98ms**（NCC 0.9974）；点击开始→完成 **27.58s**（x264 medium 约 17.4fps），输出 11.82MB，`export-done` 日志无错。未改代码、未重新打包；证据 `.out\evidence\playback-engine\nle-perf-2027-01-02\export\`，细节 `docs\PLAYBACK-ENGINE-PLAN.md` §35。

> 追加（2027-01-02 15:25，本分支未发布）：**导入素材箱提速 + 去导入后 UI 停顿**。`MainWindow.ImportFilesAsync` 改为最多 4 个后台 worker 并行探测（每批探测完回 UI 落表，工程切换则丢弃），所有导入入口改 async 链；`AssetRow` 缩略图抽取串行 + ffmpeg `BelowNormal`；`EnsureWaveformsAsync` 把波形构建整体丢进 `Task.Run`（原先 `Process.Start` 在 UI 线程，每次卡 41–51ms）。同一 `UiWatch` 口径下 4 个本地 4K60 文件入箱：基线 choose 948/971ms、导入期最大间隔 80/142ms；修复后 302–335ms、导入期 21–23ms、导入后 25–27ms（无 >40ms 长停顿）。构建 0 警告，测试 127/127。证据 `.out\evidence\playback-engine\nle-perf-2027-01-02\import\`；细节 `docs\PLAYBACK-ENGINE-PLAN.md` §34。未改导出、未重新打包发布。

> 追加（2027-01-02 15:12，本分支未发布）：**4K 级多层播放修复**。`PlaybackSession` 改为每视频层一条解码线程（旧单线程 `DecodeLoop` 被同步 `ReadFrame` 串行卡死），加同源同时间映射帧镜像共享（`DecodeGroupKey` 相同者只解一路，follower 借用 leader 帧）。实测（Release 0 警告、测试 127/127、夹具 A1 有真实音轨 `audio=mix underrun=0`）：5 层 60s `sceneBlits=3886 presented=18060 dropped/superseded=0/0 stalls=1 maxGap=33.1ms`，`lagUs` −6.5～−8.2ms 无漂移；目标 2 层（3440×1440@60 main + 1080p60 PiP）首帧 133–204ms、60s `sceneBlits=3601 dropped 0`；用户成片 2580×1080@60 60s 同样 0 丢帧。证据 `.out\evidence\playback-engine\nle-perf-2027-01-02\`，细节 `docs\PLAYBACK-ENGINE-PLAN.md` §33；夹具/测量脚本在 `.tmp\nle-perf\`（不入库）。

> 追加（2027-01-01 23:55）：已发布测试版 **`Alpha_v0.9.4`**（tag/Release），含 Alpha_v0.9.3 之后 5 个提交：旋转元数据、WriteableBitmap 呈现回退、预热会话/热起播、30 s 空闲释放+波形让路、兼容矩阵。构建 0 警告、测试 127/127；冷启动 1829/1445/1514 ms、WS 204.7 MB；见下方 `Alpha_v0.9.4` 条。`Alpha_v0.9.3` 包仍为旧提交 fb4e203。

> 追加（2027-01-02 00:05）：发布后一个性能提交 `a4963c1`（exp/gpu-proxy-encode 远端 HEAD）：`PlaybackSession.TickLoop` 去忙等（改高精度可等待定时器）→ 主进程 CPU 129.6%→45.0–46.5%（单核口径），较 legacy 97.7–99% 降 ≈53–54%（A6 ✓）；暂停态 125.6%→3.2%。测试 127/127；GUI 复核 `m6-timer-nana`（815 帧，lag p50 6.11 / p99 8.11 / max 8.33 ms）与 `m6-timer-multi`（4 层 1010 帧）。未重新打包，`Alpha_v0.9.4` 产物仍是 c255dea 构建；细节见 `docs\PLAYBACK-ENGINE-PLAN.md` §29。

> 追加（2027-01-02 00:06）：A5 两段式定位落地：`MfVideoDecoder.Seek` 只 Flush+SetCurrentPosition；`PlaybackSession.DecodeLoop` 缓冲阶段先用关键帧预览上屏（`EmitScene(_bufferTargetUs)`），精确帧落定仍走原队列换帧。`PlaybackSession.SeekPreviewMs`（bench `seekPreview*` 字段）。实测 20 次 seek：首响应 p50 66.4 / p95 94.2 / max 119.9 ms（≤200 ms ✓），落定 p50 1222.8 ms（与改动前持平，仍慢）。构建 0 警告、测试 127/127；GUI 冒烟 `m6-two-stage-nana` 正常。未重新打包，`Alpha_v0.9.4` 仍是 c255dea；细节见 `docs\PLAYBACK-ENGINE-PLAN.md` §30。

> 追加（2027-01-02 00:36）：M6 暂停态 scrub 节流（≤15 fps，实测 13.3 次/s，拖动中跟随、松手落定；`MainWindow.cs` `RequestScrubPreview`）；多图层长缓冲根因＝MF 硬解采样池被长持的 IMFSample/IMFDXGIBuffer 耗尽（缓冲/暂停期单解码器仅能攥 8–10 个采样，`ReadSample` 阻塞），修法：`PlaybackController` 默认 `queueDepth 6 / prebuffer 4` + 进度感知看门狗（`DecodedFrames+SeekDroppedFrames+PresentedFrames` 变化即重置）。实测 `m6-multi-q6-fix1`（四层场景 15:26 暂停定位正确、无 watchdog 失败）、`m6-q6-nana`（504 帧 lag max 12.77 ms）与 `m6-scrub-throttle1`；测试 127/127。未重新打包；细节见 `docs\PLAYBACK-ENGINE-PLAN.md` §31。

> 追加（2027-01-02 00:52）：**验收口径更正（用户）**：此前计划里的「启动 ≤200 ms」从头就是指**软件启动时间**，不是跳转后的关键帧首画面/准确帧落定；用户从未要求过跳转 200 ms 指标，最低线是「日常使用基本感觉不出卡顿」。后续做**两个独立构建/发行版本**：精简版 软件启动 ≤200 ms；完整版 软件启动 ≤1 s。A5 跳转指标降级为诊断量；现状冷启动 1829/1445/1514 ms（`Alpha_v0.9.4`）→ 完整版 ≤1 s 未达标，精简版 ≤200 ms 需另设计，待定启动计时终点与精简范围；详见 `docs\PLAYBACK-ENGINE-PLAN.md` §32。

## 0. 一句话

LiteCut 是用 C# / .NET 10 / WPF 写的轻量 PR 风格视频剪辑软件（只调用外部 ffmpeg，随包 GPLv3 构建）。**最新是测试版 `Alpha_v0.9.4`（2027-01-01，分支 `exp/gpu-proxy-encode` 播放引擎重做 M0–M6 补全，详见 `docs\PLAYBACK-ENGINE-PLAN.md` §19–§28 与 §1 表下的 `Alpha_v0.9.4` 条）；上一个测试版 `Alpha_v0.9.2`（2026-12-28）：预览代理体验改造（I-120 / GitHub #2）——预览来源统一为「原画（默认）｜代理预设」、设置页照皮肤/语言即点即用、快捷栏同步、鼠标拖动排序、后台按需单并发生成且播放时让路、跳过无意义转码、代理文件名带规格、失败回退原画；自动化 118/118、真 ffmpeg 端到端与打包实测通过，桌面 GUI 手测未做（等用户验收）**。上一个稳定小修 `v0.9.1-12201505`（I-121 播放画面瞬间缩小）；`v0.9.1` 修 GitHub #3 播放音频截断（I-119）；`v0.9.0` 已真机验收并公开发布。用户定的版本规则：**v1.0.0 等 Android 手机版出来再发**，当前继续 0.x 迭代；**小修复不再升版本号**，沿用原版本号加 `-MMDDHHMM`（月日时分）尾缀，如 `v0.9.1-12201505`，只有功能/较大改动才升 x.y.z；**测试版（试验性功能 / 改底层结构先测）= `Alpha_` + 对应正式版版本号**（本次 `Alpha_v0.9.2`），GitHub Release 标 `prerelease:true`，留存只留最新 3 个测试版（稳定版全留）。Android 是独立工作区 `I:\software\LiteCut-Android`，交给另一个会话（见其 `docs\ANDROID-DEV-PROMPT.md`），不在本仓库。

## 1. 当前状态（截至 2027-01-01 Alpha_v0.9.3 测试版发布后）

| 项 | 值 |
|---|---|
| 版本 | `Alpha_v0.9.4`（2027-01-01，测试版；AppInfo.Version / csproj InformationalVersion = `Alpha_v0.9.4`，csproj Version = `0.9.4-alpha`、AssemblyVersion/FileVersion = `0.9.4.0`；make-package.ps1 / make-installer.ps1 / installer.nsi 默认值一致；`scripts\installer.nsi` 必须保持 UTF-8 BOM） |
| 仓库 | https://github.com/playfox2025/LiteCut （公开） |
| main | 以 `git log` 为准；Alpha_v0.9.2 提交 `7a8c43e`（完整 7a8c43e9d94a675020a73b1c6b2fe7fd96f81d2d，远端与本地一致），此前 34adec4（Alpha 命名规则）、d8fd3ba（测试版留存）、6634b0b（设计稿）、700d93d（v0.9.1-12201505 交接）；工作区干净 |
| tag | `Alpha_v0.9.4` → c255dea（REST annotated tag 28eb904d0a7574ccc0320daf0c0a43af8beb45e4）；`Alpha_v0.9.3` → fb4e203；`Alpha_v0.9.2` → 7a8c43e（tag 对象 fb09c58）；旧 tag `v0.9.1-12201505` → 70dfadf、`v0.9.1` → 1d14e35、`v0.9.0` → f032c57，勿移动 |
| Release | 测试版（`prerelease:true`）[Alpha_v0.9.4](https://github.com/playfox2025/LiteCut/releases/tag/Alpha_v0.9.4)，id=506617171；附件 id：green 984472641 / setup 984474001 / SHA256SUMS 984475640（digest 与本地一致）；当前测试版 Release 共 3 个：Alpha_v0.9.2（501021514）、Alpha_v0.9.3（506540100）、Alpha_v0.9.4（506617171）（留存上限 3 个） |
| 产物 | `dist\LiteCut-Alpha_v0.9.4-win-x64-green.zip` 99,501,468 B / 94.9 MB，SHA256 `292655575a509f271b7787c5ff55d8c644ca191c49c2261f0f4a86e6e8b12707`<br>`dist\LiteCut-Alpha_v0.9.4-win-x64-setup.exe` 69,749,577 B / 66.5 MB，SHA256 `4069a8ddc927be97550d122d0bfc01f511fb7de51db43dd2b98d35e3912cbbc0`<br>`dist\SHA256SUMS.txt`（210 B，条目与上两行一致） |
| 质量 | 构建 0 警告；全量测试 **127/127** 通过（~5.9 s；含真实 ffmpeg 导出/代理/波形、撤销、PR 编辑内核、序列合成、i18n 三语、皮肤 8 套、AppPaths、M3–M6 播放核心测试） |
| 实测 | Alpha_v0.9.4 打包脚本（2027-01-01）：冷启动墙钟 1829 / 1445 / 1514 ms（max 1829，<2 s ✓）；空闲 WorkingSet 204.7 MB / Private 188.4 MB（<300 MB ✓）；publish exe/dll FileVersion 0.9.4.0、ProductVersion `Alpha_v0.9.4+…` |
| 用户机器上已安装的测试副本 | `C:\Users\Administrator\Desktop\新建文件夹`（用户上次自行更新到 v0.9.1-12201505 之前的 v0.9.1；本会话未动用户安装）；`Alpha_v0.9.2` 尚未安装到用户机上，等用户确认/自行下载验收 |
| README | 中英双语产品介绍（中文在前）+ 主界面截图 `docs\images\main-window.png`（2026-12-19 用安装版 v0.9.0 打开「演示工程」实拍：素材箱、预览、文字属性、多轨时间轴）。README 定位是介绍，不是进度表 |

- **Alpha_v0.9.3（2027-01-01，测试版，分支 `exp/gpu-proxy-encode`）**：播放引擎重做 M0–M6 部分达成（MF 硬解 → D3D11 VideoProcessor → D3D9Ex 共享面 → D3DImage；WASAPI 音频主时钟 + ffmpeg PCM；D3D11 场景合成；暂停同源 + 暂停态 scrub + `playback-stats`），修 4K 预览回抽（IMFDXGIBuffer/IMFSample 过早释放）与 seek 死锁。测试 127/127；构建 0 警告。打包：green 99,498,055 B / setup 69,746,304 B（SHA256 见 dist\SHA256SUMS.txt）；冷启动 2212/1738/1751 ms（复测 2183/1794/1740 ms）**未达 2 s**；空闲 WS 205.2 MB / Private 192.0 MB。**未达成**：seek 精确帧落定慢；预热点、后台让路、设备丢失/多显卡/旋转/VFR/10-bit 回退、WriteableBitmap 回退、专用对照。Release `Alpha_v0.9.3`（prerelease）tag 打在 `exp/gpu-proxy-encode`；`main` 未合入。

- **Alpha_v0.9.4（2027-01-01，测试版，分支 exp/gpu-proxy-encode）**：M6 补全——旋转元数据（displaymatrix → RotationDeg；rot90/rot180 对照 ffmpeg autorotate 通过，相关 0.95/0.96）、WriteableBitmap 呈现回退（D3DImage 失败/前缓冲不可用自动切换；LITECUT_PRESENT=wbm 可强制）、预热会话（热起播 40/42 ms、scrub 后 35 ms 复用 in-flight seek、逐帧 60 步只剩 6 次合并 seek）、30 s 空闲释放预热会话并回旧静帧、波形构建播放时取消/停播后续跑、兼容矩阵（VFR/MKV/10-bit/mf-sw/ffmpeg）。测试 127/127；构建 0 警告。打包 green 99,501,468 B / setup 69,749,577 B；冷启动 1829/1445/1514 ms（达标 <2 s）；WS 204.7 MB / Private 188.4 MB；Release `Alpha_v0.9.4`（prerelease，id 506617171，target exp/gpu-proxy-encode），main 未合入。**仍未达成**：seek 精确帧 ≤200 ms（0.9–4.7 s）、多图层偶发长缓冲未定位、设备丢失/多显卡/HDR 色调映射/空隙/离线/选框/HiDPI 专用对照、锁屏/RDP 前缓冲未真机验。

已解决并留证的关键项（详见 `issues.md`、`docs\VERIFY.md`）：

- **I-70 / I-71**：播放只有声音预览卡住（泵用 `-re` 首帧太慢）、图片预览不显示（`SequenceComposition.VideoAt` 过滤掉了 Image）→ 已修并真机验。
- **v0.2.1 / v0.2.0**：多图层预览、文字剪辑（T 新建，属性面板/预览手柄拖动缩放旋转）、图片层、纵向滚动条、导出文字层 PNG 叠加、非 16:9 / 21:9 适配、撤销事务化、插入/覆盖粘贴、波纹删除等（历史细节见归档 HANDOFF 与 REPORT）。
- **Alpha_v0.1.x–v0.2.1a**：音量 ±100 dB（0.5 dB 步进）、NSIS 安装程序、预览代理预设、自绘标题栏窗口、6 套双色皮肤 + dark-pro/light、zh-TC、轨道头垃圾桶与目标灯、便携数据目录（exe 旁 Config/lang/skins）、工具栏图标等。
- **v0.9.0（阶段 A/B/C）**：PR 编辑模型剩余 A 级项 A7 轨道目标、A9 空隙导航、A6 逐帧波纹修剪、A5 Q/W/E、A3 Roll、A4 Slip/Slide、A10 Speed 预留字段；I-103 英文皮肤名；I-104 图标缓存（清缓存后资源管理器大/超大图标显示新设计，I-104 关闭）；I-113 安装程序误打包 `publish\Config` 导致变 94 MB 的修复；发布工程化（fixtures 迁 `tests\fixtures\`、NuGet.config 去掉本地 feed、LICENSE MIT + THIRD-PARTY-NOTICES + BUILD + CHANGELOG + .gitignore/.gitattributes + SHA256SUMS）。
- **v0.9.0 真机验收补修**：I-115 选中剪辑时目标轨跟随、I-116 `Timeline.StatusMessage` 未订阅导致轨道头点击提示不显示、I-117 加载时轨道显示序归一化（V2 在 V1 上、A1 最上…）。
- **T18 已真机通过**：A7 全项（轨道头设目标、蓝条、`Ctrl+9/0`、插入粘贴落 V2）、A6 出点/入点（`Ctrl+←/→`、`Ctrl+Shift+→`、`Ctrl+Alt+Shift+→/←`）、Q 正向、W、E、Delete、空隙导航（Shift+; / Ctrl+Shift+;）、Slip（Ctrl+Alt+←/→）、Slide（Alt+←/→）、Roll（Alt+拖相接交界 +22px）；安装（setup `/S /D=…` exit 0）、安装文件 hash 与 publish 一致、快捷方式、卸载项、冷启动。
- **v0.9.1（I-119 / GitHub #3，2026-12-20）**：播放中音频突然截断无声。根因 `AudioPlayer.Feed` 峰值统计 `Math.Abs((short)…)` 在 PCM `short.MinValue`(-32768) 抛 `OverflowException` 被 `catch {}` 静默吞掉 → 喂料线程退出；新增 `PcmLevels.PeakSample/PeakLevel`（int 提升、封顶 1.0），`catch (Exception ex)` 记录 `audio-feeder-failed` 并写进 `LastError`，槽位等待 >2 s 记 `audio-feeder-stalled`；回归测试 +1（总数 113）。真 `AudioPlayer` 复现台 `.tmp\repro-real`：修前 4K 从 0 播到 2.816 s 停；修后 4K 20.21 s、MP3 从 17 s 起播 6.21 s、MP3 跨 13.54 s 命中点 20.04 s。桌面安装版 GUI 手测**未做**（安装副本仍是 v0.9.0，等用户）。GitHub：#3 已评论并关闭（completed）；#1 与 #2 重复已评论关闭（not_planned）；#2 保持打开（导入/代理性能、4K 首播顿挫/疑似音画不同步未修，见下）。
- **v0.9.1-12201505（I-121，2026-12-20）**：用户反馈「按下播放后 2580×1080 画面瞬间缩小」。根因：暂停静帧走 `FrameService.ExtractAsync`（不补边，位图 2.389:1）；播放帧走 `VideoPumpPolicy.BuildArgs`（固定 1280×720 画布 + `pad=` 补成 16:9）；`PreviewSurface` 按位图 `PixelWidth/PixelHeight` 调 `LayerGeometry.Fit` → 暂停 2579×1080、播放 1920×1080（且 16:9 位图里实际内容只有 1280×536）。新增 `VideoPumpPolicy.FitFrameSize(width, height, contentWidth, contentHeight)` 按素材比例适配画布上限并取偶（2580×1080 → 中 1280×536 / 高 1920×804 / 低 854×356；竖屏 1080×1920 → 404×720；16:9 不变；未知退回上限），`MainWindow.EnsurePlaybackVideo` 改用之；`BuildArgs` 的 scale/pad 不变。回归测试 +1（总数 114）。真 ffmpeg 取帧：旧 1280×720 内容行 92..627、新 1280×536 铺满；真 `PlaybackVideoPump` 冒烟 520 ms 内 8 帧 1280×536 无 stderr；`LayerGeometry.Fit` 修后 2579.1×1080 = 暂停 2579.3×1080。`make-package.ps1` 加运行中实例检测（跳过测量并警告）。冷启动 1321/1116/1074 ms（max 1321）；空闲 WorkingSet 163.4 MB / Private 127.8 MB（15:07 按新命名重打包时用户已关闭 LiteCut，测量成功）。**命名**：本是小修复，原拟 v0.9.2；用户当日定为「小修复不升版本号、原版本号加 -MMDDHHMM 尾缀」，故重命名 v0.9.1-12201505（12-20 15:05）并重打包，v0.9.2 的 tag/release 已撤回。桌面 GUI 复测待用户装 v0.9.1-12201505。

- **Alpha_v0.9.2（I-120 / GitHub #2 预览代理体验改造，2026-12-28 测试版）**：预览来源统一为「原画（默认）｜某代理预设」——删除快捷栏「预览画质（自动/高/中/低）」与设置里的旧表单；`Preferences.PreviewSource`（`original` 默认）+ `ProxyPresets` 列表即顺序；旧 `preview.quality` 一次性迁移（auto→原画，high/medium/low→1080p/720p/540p）。新 `PreviewSourceResolver`/`ProxyPolicy.NeedsProxy`（h264+yuv420p 且尺寸帧率不超预设→直放原画跳过转码；非 h264/非 8-bit 白名单像素格式/超尺寸/超帧率→需代理）。`ProxyService` 代理文件名带规格 `{assetId}-{w}x{h}@{fps}.mp4`，旧规格不被复用；`CleanupUnused` 清理未使用；`TranscodeAsync` 支持低优先级 + `NtSuspendProcess/NtResumeProcess` 暂停。设置页照语言/皮肤 ListBox：原画固定第一、点选即生效、新建/复制/改名/改规格/删除即时保存并广播 `App.PreviewSettingsChanged`，**鼠标拖动排序**（`Alt+↑/↓` 兜底）、打开文件夹、清理占用；主窗 `SourceCombo` = 原画 + 预设名，事件到达即时重建下拉/刷新预览/同步队列。新增 `src\LiteCut.App\Media\ProxyQueue.cs`（`ProxyGenerationQueue` 单并发后台）：导入不再同步转码/不锁主窗；只有当前来源为代理且素材 `NeedsBuild` 才入队，按剪辑离播放头由近到远；播放时挂起、停止后续跑、可取消、状态栏提示、成功写 `Asset.Proxies[presetId]`+`MarkDirty` 并立即换源刷新、失败回退原画。停播帧/播放泵都按解析来源与画布尺寸（代理规格按源比例偶数适配，原画上限 1920×1080 适配）；`VideoPumpPolicy.BuildArgs` 去掉 `pad=` 改等比 `scale`（I-121 的 `FitFrameSize` 保留）；`MediaProbe` 像素格式正则修复（两组括号 h264 行也认出 `yuv420p`），`MediaTests` 加断言；`PreviewSourceTests` 4 例（含真实 ffmpeg 端到端 2580×1080 → 1280×536 h264 yuv420p 代理，722 ms）；三语言 387 键同步。**未做**：GUI 手测（本会话 Computer Use 取用该应用超时未授权 `APP_ACCESS_TIMED_OUT`）、安装/卸载、#2 的 4K 原画首播顿挫与音频主时钟/PTS 调度、设计稿标可取舍的卡顿提示条与来源角标；`ProxyDialog.xaml/.cs` 文件保留但已无引用。产物 `dist\LiteCut-Alpha_v0.9.2-win-x64-green.zip` 99,445,474 B / `dist\LiteCut-Alpha_v0.9.2-win-x64-setup.exe` 69,716,168 B / `dist\SHA256SUMS.txt` 322 B（hash 见上表）；冷启动 1154/953/939 ms；空闲 WS 177.3 MB / Private 133.6 MB；发布为 prerelease，按测试版留存规矩只留最新 3 版。

## 2. 开发环境与常用命令

- Windows 11 x64；**.NET SDK 10（10.0.404）**；PowerShell 7；.NET 项目**没有 PackageReference**（不用 Node/Python）。
- 随包 ffmpeg：`tools\ffmpeg\ffmpeg.exe`（ffmpeg 8.0.1 GPLv3，约 99 MB，**不进 git**，见 `.gitignore`）；干净克隆后从 Release 附件或本机备份补回，连同 `COPYING.GPLv3`、`NOTICE-FFMPEG.txt`；缺 ffmpeg 时真编码用例会失败。
- NSIS：`makensis.exe` 在 `.tmp\tools\nsis\Bin\makensis.exe`（3.05，不进仓库；可用 `-Nsis` 指定）。**`installer.nsi` 与 `.nlf` 必须 UTF-8 BOM**，否则报 `Bad text encoding: installer.nsi:1`。
- 数据/日志：打包版数据在 exe 旁 `Config\`（logs/cache/temp/proxies/preferences），语言包 `lang\`（zh-CN/zh-TC/en-US），皮肤 `skins\`（8 套 JSON）；都可在发布后直接改文件覆盖（同 id 覆盖内置）。

```powershell
cd I:\software\LiteCut
dotnet build LiteCut.slnx -c Release                       # 构建（0 警告）
dotnet run --project tests\LiteCut.Tests -c Release        # 全量测试（自写 mini runner，不要加 --nologo！会被当过滤词）
pwsh -NoProfile -File scripts\make-package.ps1            # publish → 绿色包 → 安装程序 → 3 次冷启动 + 空闲内存实测
pwsh -NoProfile -File scripts\make-installer.ps1 -Version Alpha_v0.9.2   # 只重出安装程序（-Nsis <makensis路径> 可指定）
```

> **打包实测前必须没有正在运行的 LiteCut**：单实例互斥会让新进程直接退出，冷启动测不到（`Get-Process LiteCut` 查看；用户副本运行中先征得同意再关）。v0.9.1-12201505 起 `make-package.ps1` 会先检测：有实例在跑则跳过冷启动/内存实测并警告（绿色包/安装程序照常产出），关闭后再 `-MeasureOnly` 补测。
> 开发版运行：`src\LiteCut.App\bin\Release\net10.0-windows\LiteCut.exe [工程.lcproj 或媒体]`。

目录地图：

- `src\LiteCut.Core\`：`AppInfo.cs`（版本号）、`Media\PreviewSourceResolver.cs`（`ProxyPolicy.NeedsProxy` + `PreviewSourceResolver.Resolve`，预览来源/代理规则）、`Model\ProjectModels.cs`（`.lcproj` 模型）、`Model\ClipEffects.cs`（TransformState/TextState）、`Model\ClipVolume.cs`（±100 / 0.5 步）、`Editing\EditSession.cs` + `EditPoints.cs`（事务撤销、编辑与 PR 内核）、`Media\`（SequenceComposition、ProxyService、WaveformCache、VideoPumpPolicy 等）、`Export\`（ExportPlanner/ExportService/ExportPresets/ExportSettings）、`I18n\`、`Skin\`、`Config\`（AppPaths/Preferences）、`Serialization\ProjectStore.cs`。
- `src\LiteCut.App\`：`MainWindow.xaml(.cs)`（主窗、快捷键 `Window_PreviewKeyDown`、`SourceCombo` 预览来源快捷选择、`SyncProxyQueue`）、`Media\ProxyQueue.cs`（`ProxyGenerationQueue` 后台按需代理生成）、`TimelineControl.cs`（时间轴绘制/鼠标/拖动 Roll/Trim/Move/目标轨灯）、`SettingsWindow`、`ExportWindow`、`lang\*.json`、`skins\*.json`。
- `tests\LiteCut.Tests\`：`TestRunner.cs`（mini 框架，`Check.Equal/True/Contains`）、`EditingTests.cs`、`PrModelTests.cs`、`SequenceCompositionTests.cs`、`ExportTests.cs`、`CoreTests.cs`、`PlaybackTests.cs` 等；夹具在 `tests\fixtures\`（`TestPaths.FixturesRoot`，不再依赖 `.tmp\fixtures`）。
- `scripts\make-package.ps1`、`scripts\make-installer.ps1`、`scripts\installer.nsi`、`scripts\zh-CN.nlf` 等；`docs\`（SPEC、PR-MODEL、PR-功能全解、VERIFY、REPORT、HANDOFF、V1.0-PLAN、images）；`dist\`（发布产物 + SHA256SUMS）；`.out\evidence\`（验收截图）；`.tmp\`（临时：发布目录 publish、测试工程、GUI 自动化脚本、NSIS；不入库，可清）。
- GUI 自动化工具（用户授权时才用）：`.tmp\alpha40-verify\ui2.ps1`（UIA 文本读取/点击/按键/截图；窗口坐标=rect + 偏移；WPF 上 UIA 拖滑块需抓 Thumb 矩形；中文输入法会截走裸字母键，可对窗口线程临时切 en-IE 键盘布局后还原）。**别在用户正在操作的桌面上盲发键鼠**；一旦 `focus` 不是前景窗口就停手。

## 3. 维护规矩（用户明确要求的，照做）

1. **不要问技术问题**：按 `docs\SPEC.md` / `docs\PR-MODEL.md` 的默认值自行实现，把决定和理由写进 issues/REPORT/HANDOFF。用户偏好省字、少流程、干完收手。
2. **动用户电脑前先问**：安装/卸载、关闭用户正在跑的 LiteCut、清 Explorer 图标缓存/重启 explorer、模拟器或系统设置、键鼠自动化。用户在场时尽量只做读操作与测试工程内的操作。
3. **流程固定**：`dotnet build`（0 警告）→ 全量测试（**不许删测试、跳测试或降低验收标准**；失败先定位修复）→ 打包（绿色包 + 安装程序，测试冷启动/内存）→ 更新 `issues.md`、`docs\VERIFY.md`、`docs\REPORT.md`、`docs\HANDOFF.md`（按需 README/CHANGELOG）→ commit/push → 必要时 GitHub Release。
4. **约束**：只调用外部 ffmpeg（不引入解码/编码库）；冷启动 < 2 s、体积 < 300 MB、内存 < 300 MB（当前值见上）；代码 MIT + 随包 ffmpeg GPLv3（`THIRD-PARTY-NOTICES.md`、`LICENSE` 不得删）。
5. **版本号**：现在继续 `v0.9.x`；`v1.0.0` 等 Android 手机版出来后再发（用户原话：「版本号是v0.9.0，等手机版出来再发v1.0.0」）。改版本号四处一起改：`src\LiteCut.Core\AppInfo.cs`、`src\LiteCut.App\LiteCut.App.csproj`（Version / AssemblyVersion / FileVersion / InformationalVersion）、`scripts\make-package.ps1` 的 `$versionLabel`、`scripts\make-installer.ps1` 的 `-Version` 默认值（外加 `scripts\installer.nsi` 的 `VERSION`/`OUT_FILE` 默认值、`make-package.ps1` 里绿色包文件名随 `$versionLabel` 自动变）。**小修复（bugfix/打包口径调整）不升 x.y.z**：沿用原版本号，后面加 `-MMDDHHMM` 尾缀（月-日-时-分，取打包/发布当时，如 `v0.9.1-12201505`）；只有功能更新或较大改动才升 x.y.z。此时 csproj 的 `Version`/`InformationalVersion` 带尾缀（`0.9.1-12201505` / `v0.9.1-12201505`），`AssemblyVersion`/`FileVersion` 保持纯数字 `0.9.1.0`。**测试版（加试验性功能 / 改底层结构、要先测的版本）**：用 `Alpha_` + 对应正式版版本号，例如现时点要做大改就先叫 `Alpha_v0.9.1`；测试版 Release 标 `prerelease:true`（见 §4.6 留存规矩），稳定后再发对应的正式版。测试版写法示例（Alpha_v0.9.2）：`AppInfo.Version` 与 csproj `InformationalVersion` = `Alpha_v0.9.2`，csproj `Version` = `0.9.2-alpha`，`AssemblyVersion`/`FileVersion` = `0.9.2.0`，`make-package.ps1` 的 `$versionLabel`、`make-installer.ps1` 的 `-Version`、`installer.nsi` 的 `VERSION`/`OUT_FILE` 用 `Alpha_v0.9.2`（产物名 `LiteCut-Alpha_v0.9.2-win-x64-*.zip/.exe`）。
6. 中文交流；汇报用实测数字与截图路径；没验证的就写「未验证」。

## 4. 下次发布怎么做（照这个顺序）

1. 改码 → 测试 → 更新文档/CHANGELOG → 四处版本号（小修复只加 `-MMDDHHMM` 尾缀、不改基础版本）→ `make-package.ps1`（顺手看冷启动与内存是否仍达标）→ 核对 `Get-FileHash -Algorithm SHA256 dist\<核心文件>`，改写 `dist\SHA256SUMS.txt` 前两行（新文件名+hash）。
2. `git add/commit`，`git push origin main`；打 annotated tag 并 `git push origin <tag>`（如 `git tag -a v0.9.1 -m "v0.9.1"`）。代理偶尔 502，重试即可。
3. GitHub Release：本机**没有 gh CLI**；用 `git credential fill`（`protocol=https`、`host=github.com`，账号 playfox2025）取 40 位 token，**只放在脚本变量里，不写进仓库/日志/命令行历史**：
   - `POST https://api.github.com/repos/playfox2025/LiteCut/releases`（`tag_name`、`target_commitish: "main"`、`name`、`body`（中英双语：副题、截图、下载表、SHA-256、亮点、链接）、`draft:false`、`prerelease:false`）→ 返回 release `id`。
   - `POST https://uploads.github.com/repos/playfox2025/LiteCut/releases/<id>/assets?name=<文件名>`（`Content-Type: application/octet-stream`、`Authorization: Bearer <token>`）上传绿色包、安装程序、`SHA256SUMS.txt`；复核返回的 `digest`（`sha256:…`）与本地一致；`GET …/releases/tags/<tag>` 看 `assets`。
   - Release 正文模板可参考 `.tmp\alpha50-verify\release-body.md` 或 `.tmp\release-0.9.1\body.md`（v0.9.1 用的正文）；名称格式 `LiteCut v0.9.x — 轻量级 PR 风格桌面视频剪辑器 | Lightweight PR-style desktop video editor`（小修复用带尾缀的版本号，如 `LiteCut v0.9.1-12201505 — …`）。
   - v0.9.1 时 `git push origin v0.9.1` 经本地代理连续 502（`main` 推送正常），改走 REST：`POST /git/tags`（tag、message、object=main commit sha、type=commit）→ `sha`；`POST /git/refs`（ref=`refs/tags/v0.9.1`、sha=tag object）→ 建好远端 annotated tag；随后正常建 Release 即可。`uploads.github.com` 上传附件走 PowerShell `Invoke-RestMethod -InFile` 正常。
4. 可选：PATCH 仓库 description/homepage/topics（`v0.9.0` 已设置：描述含中英、topics 8 个）。
5. 发完在 `.out\evidence` 留新版本截图（README 图来自 v0.9.0 安装版的「演示工程」），并同步 README 的版本/特性描述。
6. **Release 留存规矩（用户 2026-12-20 定）**：**稳定版全部保留**（正式 Release，`prerelease:false`，含 `-MMDDHHMM` 小修复版，不删旧稳定版）；**测试版以后如有上传，只保留最新 3 版** —— 每发一个新测试版就把第 4 个及更旧的测试版（Release 连同附件）删掉，git tag / 提交历史不动。测试版发布时在 GitHub Release 标 `prerelease:true`（版本名/说明里写明测试版），以便与稳定版区分、按此规则清理。测试版命名用 `Alpha_` + 对应正式版版本号，如现时点大改的测试版叫 `Alpha_v0.9.1`。

## 5. 已知遗留 / 可继续做的事（按优先级）

- **播放引擎重做计划（2026-12-31，只定了方案，未改代码）**：`docs\PLAYBACK-ENGINE-PLAN.md`（分支 `exp/gpu-proxy-encode`）——不做 GPU 重编码代理，改为 PR/Mercury 式原生播放引擎（Media Foundation + D3D11VA 硬解、D3D11 全图层合成、D3DImage 呈现、WASAPI 音频主时钟、预热/预卷、三级回退），含硬指标、代码落点、M0~M6 阶段与验收矩阵；改约束：本分支播放允许用 Windows 自带 MF/D3D11/WASAPI（无 NuGet、无第三方 dll），ffmpeg 仍管导出/代理/音频混音/兜底。**2027-01-01：M0–M6 大部分达成并发布 Alpha_v0.9.4（见 §1 的 Alpha_v0.9.4 条与 plan §19–§28）；剩余项：seek 精确帧、多图层长缓冲、设备丢失/多显卡/HDR、专用对照。**
- **GitHub #2（open，重复的 #1 已关）**：导入耗时 / 4K 首播顿挫 / 疑似音画不同步。**2026-12-28 已在 `Alpha_v0.9.2` 落地 I-120 预览代理体验改造**：导入不再同步转码（改为选到代理预设才后台按需生成）、后台转码播放时挂起让路、h264 且规格不超预设跳过转码、文件名按规格防旧复用、原画为默认；设计稿 `docs\PREVIEW-PROXY-PLAN.md`（已标已实施）。**仍留在 #2 的未做项**：4K 原画首播顿挫（泵启动/预缓冲/追帧丢帧策略/硬解评估）、音频主时钟 / PTS 调度（当前播放头仍墙钟驱动）、设计稿里标可取舍的卡顿提示条与来源/代理角标。详见 `issues.md` I-120 末尾。
- **I-118 中文输入法拦截裸字母快捷键**：中文输入法中文模式下，Q/W/E 等裸字母在自动化下发时被 IME 截走（切英文输入法，或把 LiteCut 线程键盘输入语言临时切换后立即生效；Ctrl 组合键不受影响）。下一步：评估在 `Window_PreviewKeyDown`/InputBindings 处理 `ImeProcessedKey`、或至少提示用英文输入；已记录 `issues.md`。
- **A10 Speed ≠ 1**：只有字段/夹取（0.1..20）/`SourceSpanUs=round(dur×speed)`/导出与属性面板提示（`speed-not-rendered:<id>`）；**没有变速渲染、没有 UI 设置入口**（改 JSON 才见）。T18 第 8 步（手改 speed=2 看提示）尚未人工逐项看，测试已覆盖。
- **T15 待复核项未逐项人工复核**（清单见 `docs\VERIFY.md` T15）：预览手柄连续操作、拖动吸附线、文字面板滚动、导出文字层临时目录清理、播放中带文字预览等。其中一些在后续版本已复查，接手时按 VERIFY 最新记录为准。
- **卸载未真机执行**：安装（`/S /D=`）→ 启动已验证；`Uninstall.exe` 卸载流程没实跑过；清图标缓存后只确认了安装文件夹的大/超大图标，桌面/开始菜单快捷方式图标未单独核对。
- **Roll 提交后状态栏残留**「滑动需要左右紧邻的剪辑」（仅观感；`issues.md` 末尾有记录，未修）。
- 功能上 `docs\PR-MODEL.md`、`docs\PR-功能全解.md`、`docs\V1.0-PLAN.md` 是后续更新路标；当前导出支持 13 个预设（MP4 H.264/AAC 等），后续可继续做用户反馈的功能与打磨。
- **Android**：`I:\software\LiteCut-Android` 只有 `README.md`、`docs\ANDROID-PLAN.md`、`docs\ANDROID-DEV-PROMPT.md`（2026-12-19 写的完整开发提示词，交给另一个会话）；尚无 Android 工程代码/APK。模拟器 `F:\MuMu\MuMuPlayer\nx_main`（x86_64，带 adb.exe/MuMuManager.exe），动前先问。

## 6. 接手第一件事

1. `git -C I:\software\LiteCut status --short`、`git log --oneline -6`（应为干净的 main；最新应为 `Alpha_v0.9.2` 相关提交或其后继，之前是 34adec4 / 700d93d / 70dfadf / 5d56072 / fa3a29c）—— 工作区若脏或别人动过，先看 `git diff` 再决定。
2. 看 `issues.md` 末尾（最新是 I-120 预览代理改造已在 `Alpha_v0.9.2` 实施，2026-12-28）、`docs\VERIFY.md` 的 T21 / T20 / T19、`docs\REPORT.md` 末尾。
3. 跑 `dotnet build LiteCut.slnx -c Release` 与 `dotnet run --project tests\LiteCut.Tests -c Release`，确认仍 0 警告、118/118（跑测试前别启动 LiteCut 实例；不需要联网）。
4. 等用户新需求/反馈后，按第 3 节流程走：改 → build → 全量测试 → 打包 → 文档 → commit/push（→ Release）。
5. 需要历史细节（每个 Alpha 版本改了什么、为什么、踩过哪些坑）查归档 `docs\archive\HANDOFF-2026-12-19.md`、`docs\REPORT.md`、`issues.md`。

## 7. 2027-01-02 01:20 交接：启动指标 / 两版方向等用户重新决定（工作已暂停）

> 新会话开工先读本节 + `docs\PLAYBACK-ENGINE-PLAN.md` §32（最新口径与实测数据）。**先等用户定方向，不要直接开工改启动实现。**

**现状**
- 分支 `exp/gpu-proxy-encode`，HEAD `1c5fd1b`（已推 GitHub）；工作区干净。main 仍在旧位置（Alpha_v0.9.2 时代）。
- 最新测试版：`Alpha_v0.9.4`（绿色包 / 安装程序 / Release 均已在 GitHub）。其后未发布提交：`c255dea`/`94efcbb`（文档）、`a4963c1`（tick 定时器 CPU -53%）、`778e2f6`（两段式 seek）、`2434cc2`（scrub 节流 + 多图层长缓冲修）、`88f67da` / `35e39c7` / `1c5fd1b`（启动口径与实测文档）。
- goal「两版启动目标」已 **paused**（用户 2027-01-02 01:17 要求先停下交接，换新会话重新决定）。

**本会话已完成（摘要）**
- 原生播放引擎 M0–M6：MF 硬解 → D3D11 VideoProcessor → D3D11 场景合成 → D3DImage（失败回退 WriteableBitmap）→ WASAPI 主时钟 + ffmpeg PCM；多图层合成、旋转元数据、预热/热起播/30 s 空闲释放、两段式 seek（关键帧先上屏）、scrub ≤15 fps、tick 高精度定时器；进程内三级回退（MF-hw→MF-sw→FFmpeg；wasapi→QPC；D3DImage→WBM）。测试 127/127。详见 plan §19–§31、`docs\VERIFY.md`、`issues.md`。
- 证据 `.out\evidence\playback-engine\m3..m6\`；脚本 `.tmp\m3-verify\`。

**用户新口径（2027-01-02 00:50 澄清 + 01:02 ask_user_question 确认）**
- 两个**独立构建/发行版本**：精简版 **Lite：软件启动 ≤200 ms**；完整版 **Full：软件启动 ≤1 s**。
- 「启动」= 软件本身启动时间；计时终点 = **可交互（能立即点击）**；**冷/热都按同一指标判定**；精简版范围 = **轻量剪辑，保留核心剪辑功能**；最低线 = 「日常使用基本感觉不出卡顿」。
- 以前的 A5「跳转 ≤200 ms 首画面」**不是**用户要求（已降级为诊断）。

**实测数据（别重复测）**
- ⚠ **口径警告（2027-01-02 11:28 补）**：发布记录里的「冷启动 1829 / 1445 / 1514 ms」（`scripts\make-package.ps1` 58–78 行）停表于 `MainWindowHandle != 0 && MainWindowTitle != ''`（20 ms 轮询）＝**主窗出现**；下文「进程启动→主窗可见 1.37–1.88 s」是 `IsWindowVisible` 口径。两者都**不是用户后来定的「可交互（能立即点击）」终点**，不能直接拿来对照 Full ≤1 s。「可交互」时间**至今没有实测过**——要量得先定终点（首帧呈现完成／主窗按钮可被输入响应）再用 UI 自动化或 WPF 渲染事件计时。
- 本应用发布态（`.tmp\publish\LiteCut.exe`，Alpha_v0.9.4 状态）：进程启动→主窗可见 **1.37–1.88 s**（Show 返回 1.35–1.72 s）；dev 构建 1.45–1.69 s。
- 启动分解（dev，`startup-phases` + 临时插桩已还原）：paths+log 40 → prefs 108 → i18n 134 → skins 155 → theme 161 → window-ctor 762 → show 1509 ms。**InitializeComponent ≈500–550 ms**（ctor 的 ~90%）；Show 总 ~750–930 ms（Loaded 前后各 ~400 ms）。
- 框架下界（`.tmp\startup-lab\`，`dotnet new` 模板 + self-contained + R2R）：空 WPF 窗 **853–1011 ms**；空 WinForms 窗 **210–232 ms（后两次）/ 573 ms（首次）**；本 app 强制空壳（`LITECUT_STARTUP_SHELL=1` 实验，代码已还原）**883–1032 ms**；只给 app 单体开 R2R 无显著变化（`.tmp\publish-r2r`）。
- **结论**：200 ms（冷热都达标）在 .NET/WPF/WinForms 上做不到；1 s 在 WPF 上几乎不可能。要达标必须换原生技术栈重写；或者放宽指标。

**待用户决定（不要替他选）**
- 我给了四个选项：① 放宽指标继续 WPF 优化（如 Full ≤1.5 s、Lite ≤500 ms）；② 换原生技术栈（C++/Rust Win32；需装 MSVC，本机没有）；③ 只优化现有版本、取消硬指标；④ 先试一轮优化再定。
- 用户在考虑**将来的手机版**，问「转换底层技术栈对手机端开发的影响」，并说这是重大决策、需要帮助。我给了三条路线分析（留 .NET/WPF；原生 C++/Rust Win32；跨平台 UI 栈 Qt Quick / Avalonia / Flutter / Slint），关键点：现有代码里可跨端的只有 C# `LiteCut.Core`（模型/编辑逻辑/i18n），UI 与播放引擎（WPF / MF / D3D11 / WASAPI）到手机都要重写；200 ms / 1 s 是 Windows 桌面指标。
- 新会话要问用户：① 手机版形态（完整编辑器 vs 轻量预览/裁剪/导出/分享）；② 先 Android 还是 iOS、时间点；③ 200 ms / 1 s 是硬指标还是可放宽到多少；④ 是否接受双轨（桌面完整版留 WPF + 跨平台新栈做 Lite / 未来主力）。

**可用的工具与文件**
- 启动测量：仓库根目录运行 `pwsh -File .tmp\m3-verify\measure-startup.ps1 -Exe <exe> -Runs N`（输出 `startup-measure-current.json`；按 `Config\logs\app-YYYYMMDD.log` 解析 startup / startup-phases；不带业务日志的 lab exe 只有 handle/visible）。
- lab：`.tmp\startup-lab\wf`、`.tmp\startup-lab\wpf`（模板），`wf-pub` / `wpf-pub`（self-contained R2R publish）。
- 计划与实测记录：`docs\PLAYBACK-ENGINE-PLAN.md` §32；截图/数据 `.out\evidence\playback-engine\`、`.tmp\m3-verify\`。
- 构建 / 测试：`dotnet build LiteCut.slnx -c Release`（0 警告）；`dotnet run --project tests\LiteCut.Tests\LiteCut.Tests.csproj -c Release`（127/127）。
- 推代码：`git push` 曾 502 → 用 `pwsh -File .tmp\api-push-head.ps1`（GitHub REST 推 HEAD）。
- 版本 / 发布 / 留存规矩见本文 §3–§4；本次交接**没有未提交的改动**（`.tmp\` 未跟踪实验文件保留）。
