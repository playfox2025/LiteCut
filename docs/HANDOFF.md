# LiteCut 交接文档（维护与持续更新）

> 更新：2026-12-20（v0.9.1-12201505 发布后） · 交接给下一个会话。旧版流水账（含 Alpha 各版本详细变更、设计决策与坑）已归档到 [docs/archive/HANDOFF-2026-12-19.md](archive/HANDOFF-2026-12-19.md)；本文只放「现在是什么状态、怎么维护、接下来做什么」。

## 0. 一句话

LiteCut 是用 C# / .NET 10 / WPF 写的轻量 PR 风格视频剪辑软件（只调用外部 ffmpeg，随包 GPLv3 构建）。**v0.9.1-12201505 已发布（修复用户反馈的 I-121「按下播放后 2580×1080 画面瞬间缩小」），自动化 + 真 ffmpeg/真 `PlaybackVideoPump` 冒烟已验证；桌面安装版 GUI 复测等用户确认**。v0.9.1 修复了 GitHub #3 播放音频截断（I-119）；v0.9.0 已真机验收并公开发布。用户定的版本规则：**v1.0.0 等 Android 手机版出来再发**，当前继续 0.x 迭代；**小修复不再升版本号**，沿用原版本号加 `-MMDDHHMM`（月日时分）尾缀，如 `v0.9.1-12201505`，只有功能/较大改动才升 x.y.z（2026-12-20 用户原话：「像这种小更新不要再更新一次版本号，最好在原版本号后面添加“-MMDDHHMM”的尾缀表示小修复」）。Android 是独立工作区 `I:\software\LiteCut-Android`，交给另一个会话（见其 `docs\ANDROID-DEV-PROMPT.md`），不在本仓库。

## 1. 当前状态（截至 2026-12-20 v0.9.1-12201505 发布后）

| 项 | 值 |
|---|---|
| 版本 | `v0.9.1-12201505`（2026-12-20 发布；**小修复版** = 原版本号 `v0.9.1` + 尾缀 `-12201505`（MMDDHHMM = 12-20 15:05）；AppInfo.Version、csproj FileVersion 0.9.1.0、打包/安装脚本默认值一致；`scripts\installer.nsi` 必须保持 UTF-8 BOM） |
| 仓库 | https://github.com/playfox2025/LiteCut （公开） |
| main | 以 `git log` 为准；v0.9.1-12201505 代码提交 `70dfadf`（fix(playback): label I-121 fix as small-fix v0.9.1-12201505 …），其后有本 HANDOFF 文档提交；v0.9.1 代码提交 `1d14e35`，v0.9.0 发布时 main=`5333138`。工作区干净 |
| tag | `v0.9.1-12201505` → commit `70dfadf`（annotated tag 对象 `a5acd11`，`git push origin v0.9.1-12201505` 一次成功）。旧 tag `v0.9.1` → `1d14e35`（tag 对象 `15e19cc`）、`v0.9.0` → `f032c57`，勿移动；原拟 v0.9.2 的远端 tag 已撤回（本地旧 tag `v0.9.2` 可能仍在，勿推送） |
| Release | https://github.com/playfox2025/LiteCut/releases/tag/v0.9.1-12201505 （release id 489789460，3 附件均 state=uploaded，digest 已核对一致：green zip id 909491783 / setup id 909492684 / SHA256SUMS.txt id 909493398）；旧版 v0.9.1 id 489753222、v0.9.0 id 489174694；原 v0.9.2 release 489785408 已撤回 |
| 产物 | `dist\LiteCut-v0.9.1-12201505-win-x64-green.zip` 99,428,647 B / 94.8 MB，SHA256 `97b7f9b87b88f27291f4a2b3849a07f88597fad381ecdb713cdc9094d228f6b0`<br>`dist\LiteCut-v0.9.1-12201505-win-x64-setup.exe` 69,680,907 B / 66.5 MB，SHA256 `092dbbcc323e3c092a6233fe95cb204dfa1eb99844771e4da03208532fe1504c`<br>`dist\SHA256SUMS.txt`（331 B；文件 SHA256 `c0450e30949397697ccdca26da5b5466261df56623e851dc79cac14a10a05bf4`） |
| 质量 | 构建 0 警告；全量测试 **114/114** 通过（~3.7 s；含真实 ffmpeg 导出/代理/波形、撤销、PR 编辑内核、序列合成、i18n 三语、皮肤 8 套、AppPaths、zh-TC 迁移、I-115/116/117、I-119、I-121 回归等） |
| 实测 | v0.9.1-12201505 打包脚本（15:07 重打包时用户已关闭 LiteCut）：冷启动墙钟 1321 / 1116 / 1074 ms（max 1321，<2 s）；空闲 WorkingSet 163.4 MB / Private 127.8 MB（<300 MB）。Release 附件与本地 SHA256 一致 |
| 用户机器上已安装的测试副本 | `C:\Users\Administrator\Desktop\新建文件夹`（用户自己更新到的 v0.9.1，2026-12-20 13:55 更新，带桌面/开始菜单快捷方式、HKCU 卸载项）；15:07 重打包时未在运行。`Desktop\LiteCut` 是旧数据目录；**v0.9.1-12201505 尚未安装到用户机上，等用户确认/自行更新** |
| README | 中英双语产品介绍（中文在前）+ 主界面截图 `docs\images\main-window.png`（2026-12-19 用安装版 v0.9.0 打开「演示工程」实拍：素材箱、预览、文字属性、多轨时间轴）。README 定位是介绍，不是进度表 |

已解决并留证的关键项（详见 `issues.md`、`docs\VERIFY.md`）：

- **I-70 / I-71**：播放只有声音预览卡住（泵用 `-re` 首帧太慢）、图片预览不显示（`SequenceComposition.VideoAt` 过滤掉了 Image）→ 已修并真机验。
- **v0.2.1 / v0.2.0**：多图层预览、文字剪辑（T 新建，属性面板/预览手柄拖动缩放旋转）、图片层、纵向滚动条、导出文字层 PNG 叠加、非 16:9 / 21:9 适配、撤销事务化、插入/覆盖粘贴、波纹删除等（历史细节见归档 HANDOFF 与 REPORT）。
- **Alpha_v0.1.x–v0.2.1a**：音量 ±100 dB（0.5 dB 步进）、NSIS 安装程序、预览代理预设、自绘标题栏窗口、6 套双色皮肤 + dark-pro/light、zh-TC、轨道头垃圾桶与目标灯、便携数据目录（exe 旁 Config/lang/skins）、工具栏图标等。
- **v0.9.0（阶段 A/B/C）**：PR 编辑模型剩余 A 级项 A7 轨道目标、A9 空隙导航、A6 逐帧波纹修剪、A5 Q/W/E、A3 Roll、A4 Slip/Slide、A10 Speed 预留字段；I-103 英文皮肤名；I-104 图标缓存（清缓存后资源管理器大/超大图标显示新设计，I-104 关闭）；I-113 安装程序误打包 `publish\Config` 导致变 94 MB 的修复；发布工程化（fixtures 迁 `tests\fixtures\`、NuGet.config 去掉本地 feed、LICENSE MIT + THIRD-PARTY-NOTICES + BUILD + CHANGELOG + .gitignore/.gitattributes + SHA256SUMS）。
- **v0.9.0 真机验收补修**：I-115 选中剪辑时目标轨跟随、I-116 `Timeline.StatusMessage` 未订阅导致轨道头点击提示不显示、I-117 加载时轨道显示序归一化（V2 在 V1 上、A1 最上…）。
- **T18 已真机通过**：A7 全项（轨道头设目标、蓝条、`Ctrl+9/0`、插入粘贴落 V2）、A6 出点/入点（`Ctrl+←/→`、`Ctrl+Shift+→`、`Ctrl+Alt+Shift+→/←`）、Q 正向、W、E、Delete、空隙导航（Shift+; / Ctrl+Shift+;）、Slip（Ctrl+Alt+←/→）、Slide（Alt+←/→）、Roll（Alt+拖相接交界 +22px）；安装（setup `/S /D=…` exit 0）、安装文件 hash 与 publish 一致、快捷方式、卸载项、冷启动。
- **v0.9.1（I-119 / GitHub #3，2026-12-20）**：播放中音频突然截断无声。根因 `AudioPlayer.Feed` 峰值统计 `Math.Abs((short)…)` 在 PCM `short.MinValue`(-32768) 抛 `OverflowException` 被 `catch {}` 静默吞掉 → 喂料线程退出；新增 `PcmLevels.PeakSample/PeakLevel`（int 提升、封顶 1.0），`catch (Exception ex)` 记录 `audio-feeder-failed` 并写进 `LastError`，槽位等待 >2 s 记 `audio-feeder-stalled`；回归测试 +1（总数 113）。真 `AudioPlayer` 复现台 `.tmp\repro-real`：修前 4K 从 0 播到 2.816 s 停；修后 4K 20.21 s、MP3 从 17 s 起播 6.21 s、MP3 跨 13.54 s 命中点 20.04 s。桌面安装版 GUI 手测**未做**（安装副本仍是 v0.9.0，等用户）。GitHub：#3 已评论并关闭（completed）；#1 与 #2 重复已评论关闭（not_planned）；#2 保持打开（导入/代理性能、4K 首播顿挫/疑似音画不同步未修，见下）。
- **v0.9.1-12201505（I-121，2026-12-20）**：用户反馈「按下播放后 2580×1080 画面瞬间缩小」。根因：暂停静帧走 `FrameService.ExtractAsync`（不补边，位图 2.389:1）；播放帧走 `VideoPumpPolicy.BuildArgs`（固定 1280×720 画布 + `pad=` 补成 16:9）；`PreviewSurface` 按位图 `PixelWidth/PixelHeight` 调 `LayerGeometry.Fit` → 暂停 2579×1080、播放 1920×1080（且 16:9 位图里实际内容只有 1280×536）。新增 `VideoPumpPolicy.FitFrameSize(width, height, contentWidth, contentHeight)` 按素材比例适配画布上限并取偶（2580×1080 → 中 1280×536 / 高 1920×804 / 低 854×356；竖屏 1080×1920 → 404×720；16:9 不变；未知退回上限），`MainWindow.EnsurePlaybackVideo` 改用之；`BuildArgs` 的 scale/pad 不变。回归测试 +1（总数 114）。真 ffmpeg 取帧：旧 1280×720 内容行 92..627、新 1280×536 铺满；真 `PlaybackVideoPump` 冒烟 520 ms 内 8 帧 1280×536 无 stderr；`LayerGeometry.Fit` 修后 2579.1×1080 = 暂停 2579.3×1080。`make-package.ps1` 加运行中实例检测（跳过测量并警告）。冷启动 1321/1116/1074 ms（max 1321）；空闲 WorkingSet 163.4 MB / Private 127.8 MB（15:07 按新命名重打包时用户已关闭 LiteCut，测量成功）。**命名**：本是小修复，原拟 v0.9.2；用户当日定为「小修复不升版本号、原版本号加 -MMDDHHMM 尾缀」，故重命名 v0.9.1-12201505（12-20 15:05）并重打包，v0.9.2 的 tag/release 已撤回。桌面 GUI 复测待用户装 v0.9.1-12201505。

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
pwsh -NoProfile -File scripts\make-installer.ps1 -Version v0.9.1-12201505   # 只重出安装程序（-Nsis <makensis路径> 可指定）
```

> **打包实测前必须没有正在运行的 LiteCut**：单实例互斥会让新进程直接退出，冷启动测不到（`Get-Process LiteCut` 查看；用户副本运行中先征得同意再关）。v0.9.1-12201505 起 `make-package.ps1` 会先检测：有实例在跑则跳过冷启动/内存实测并警告（绿色包/安装程序照常产出），关闭后再 `-MeasureOnly` 补测。
> 开发版运行：`src\LiteCut.App\bin\Release\net10.0-windows\LiteCut.exe [工程.lcproj 或媒体]`。

目录地图：

- `src\LiteCut.Core\`：`AppInfo.cs`（版本号）、`Model\ProjectModels.cs`（`.lcproj` 模型）、`Model\ClipEffects.cs`（TransformState/TextState）、`Model\ClipVolume.cs`（±100 / 0.5 步）、`Editing\EditSession.cs` + `EditPoints.cs`（事务撤销、编辑与 PR 内核）、`Media\`（SequenceComposition、ProxyService、WaveformCache、VideoPumpPolicy 等）、`Export\`（ExportPlanner/ExportService/ExportPresets/ExportSettings）、`I18n\`、`Skin\`、`Config\`（AppPaths/Preferences）、`Serialization\ProjectStore.cs`。
- `src\LiteCut.App\`：`MainWindow.xaml(.cs)`（主窗、快捷键 `Window_PreviewKeyDown`）、`TimelineControl.cs`（时间轴绘制/鼠标/拖动 Roll/Trim/Move/目标轨灯）、`SettingsWindow`、`ExportWindow`、`lang\*.json`、`skins\*.json`。
- `tests\LiteCut.Tests\`：`TestRunner.cs`（mini 框架，`Check.Equal/True/Contains`）、`EditingTests.cs`、`PrModelTests.cs`、`SequenceCompositionTests.cs`、`ExportTests.cs`、`CoreTests.cs`、`PlaybackTests.cs` 等；夹具在 `tests\fixtures\`（`TestPaths.FixturesRoot`，不再依赖 `.tmp\fixtures`）。
- `scripts\make-package.ps1`、`scripts\make-installer.ps1`、`scripts\installer.nsi`、`scripts\zh-CN.nlf` 等；`docs\`（SPEC、PR-MODEL、PR-功能全解、VERIFY、REPORT、HANDOFF、V1.0-PLAN、images）；`dist\`（发布产物 + SHA256SUMS）；`.out\evidence\`（验收截图）；`.tmp\`（临时：发布目录 publish、测试工程、GUI 自动化脚本、NSIS；不入库，可清）。
- GUI 自动化工具（用户授权时才用）：`.tmp\alpha40-verify\ui2.ps1`（UIA 文本读取/点击/按键/截图；窗口坐标=rect + 偏移；WPF 上 UIA 拖滑块需抓 Thumb 矩形；中文输入法会截走裸字母键，可对窗口线程临时切 en-IE 键盘布局后还原）。**别在用户正在操作的桌面上盲发键鼠**；一旦 `focus` 不是前景窗口就停手。

## 3. 维护规矩（用户明确要求的，照做）

1. **不要问技术问题**：按 `docs\SPEC.md` / `docs\PR-MODEL.md` 的默认值自行实现，把决定和理由写进 issues/REPORT/HANDOFF。用户偏好省字、少流程、干完收手。
2. **动用户电脑前先问**：安装/卸载、关闭用户正在跑的 LiteCut、清 Explorer 图标缓存/重启 explorer、模拟器或系统设置、键鼠自动化。用户在场时尽量只做读操作与测试工程内的操作。
3. **流程固定**：`dotnet build`（0 警告）→ 全量测试（**不许删测试、跳测试或降低验收标准**；失败先定位修复）→ 打包（绿色包 + 安装程序，测试冷启动/内存）→ 更新 `issues.md`、`docs\VERIFY.md`、`docs\REPORT.md`、`docs\HANDOFF.md`（按需 README/CHANGELOG）→ commit/push → 必要时 GitHub Release。
4. **约束**：只调用外部 ffmpeg（不引入解码/编码库）；冷启动 < 2 s、体积 < 300 MB、内存 < 300 MB（当前值见上）；代码 MIT + 随包 ffmpeg GPLv3（`THIRD-PARTY-NOTICES.md`、`LICENSE` 不得删）。
5. **版本号**：现在继续 `v0.9.x`；`v1.0.0` 等 Android 手机版出来后再发（用户原话：「版本号是v0.9.0，等手机版出来再发v1.0.0」）。改版本号四处一起改：`src\LiteCut.Core\AppInfo.cs`、`src\LiteCut.App\LiteCut.App.csproj`（Version / AssemblyVersion / FileVersion / InformationalVersion）、`scripts\make-package.ps1` 的 `$versionLabel`、`scripts\make-installer.ps1` 的 `-Version` 默认值（外加 `scripts\installer.nsi` 的 `VERSION`/`OUT_FILE` 默认值、`make-package.ps1` 里绿色包文件名随 `$versionLabel` 自动变）。**小修复（bugfix/打包口径调整）不升 x.y.z**：沿用原版本号，后面加 `-MMDDHHMM` 尾缀（月-日-时-分，取打包/发布当时，如 `v0.9.1-12201505`）；只有功能更新或较大改动才升 x.y.z。此时 csproj 的 `Version`/`InformationalVersion` 带尾缀（`0.9.1-12201505` / `v0.9.1-12201505`），`AssemblyVersion`/`FileVersion` 保持纯数字 `0.9.1.0`。**测试版（加试验性功能 / 改底层结构、要先测的版本）**：用 `Alpha_` + 对应正式版版本号，例如现时点要做大改就先叫 `Alpha_v0.9.1`；测试版 Release 标 `prerelease:true`（见 §4.6 留存规矩），稳定后再发对应的正式版。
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

- **GitHub #2（open，重复的 #1 已关）导入耗时 / 4K 首播顿挫 / 疑似音画不同步**：导入 4K 源时同步跑 ffmpeg 代理转码（`src\LiteCut.Core\Media\ProxyService.cs` BuildArgs：libx264、`-preset veryfast -crf 26`、1920×1080@30 软编码；日志 `proxy-built … 85,257 ms`），4 分钟 4K 导入两分钟属当前设计；4K 导入后首播顿挫来自预览软解 + 丢帧策略（`PlaybackVideoPump` 队列满 2 帧未开播丢帧；`VideoPumpPolicy` 落后超阈值丢帧、仅非掉帧帧 `BitmapSource.Create + Freeze`），未见独立音画不同步根因（播放头为墙钟驱动）。可在 `issues.md` 里记的 I-120 名下继续做（预热、更平滑追帧、评估硬解可行性、代理策略/优先级）。v0.9.1-12201505 未改这部分代码。**2026-12-20 15:15 用户提出预览代理体验改造（设置像皮肤/语言、新建即刷新、快捷栏同步、拖动排序、「自动」改「原画」），设计稿已写 `docs\PREVIEW-PROXY-PLAN.md`（原画为默认来源；设置列表即点即用；代理按需后台生成不挡导入），待与 #2 一起实施；本轮只写方案未改代码。**
- **I-118 中文输入法拦截裸字母快捷键**：中文输入法中文模式下，Q/W/E 等裸字母在自动化下发时被 IME 截走（切英文输入法，或把 LiteCut 线程键盘输入语言临时切换后立即生效；Ctrl 组合键不受影响）。下一步：评估在 `Window_PreviewKeyDown`/InputBindings 处理 `ImeProcessedKey`、或至少提示用英文输入；已记录 `issues.md`。
- **A10 Speed ≠ 1**：只有字段/夹取（0.1..20）/`SourceSpanUs=round(dur×speed)`/导出与属性面板提示（`speed-not-rendered:<id>`）；**没有变速渲染、没有 UI 设置入口**（改 JSON 才见）。T18 第 8 步（手改 speed=2 看提示）尚未人工逐项看，测试已覆盖。
- **T15 待复核项未逐项人工复核**（清单见 `docs\VERIFY.md` T15）：预览手柄连续操作、拖动吸附线、文字面板滚动、导出文字层临时目录清理、播放中带文字预览等。其中一些在后续版本已复查，接手时按 VERIFY 最新记录为准。
- **卸载未真机执行**：安装（`/S /D=`）→ 启动已验证；`Uninstall.exe` 卸载流程没实跑过；清图标缓存后只确认了安装文件夹的大/超大图标，桌面/开始菜单快捷方式图标未单独核对。
- **Roll 提交后状态栏残留**「滑动需要左右紧邻的剪辑」（仅观感；`issues.md` 末尾有记录，未修）。
- 功能上 `docs\PR-MODEL.md`、`docs\PR-功能全解.md`、`docs\V1.0-PLAN.md` 是后续更新路标；当前导出支持 13 个预设（MP4 H.264/AAC 等），后续可继续做用户反馈的功能与打磨。
- **Android**：`I:\software\LiteCut-Android` 只有 `README.md`、`docs\ANDROID-PLAN.md`、`docs\ANDROID-DEV-PROMPT.md`（2026-12-19 写的完整开发提示词，交给另一个会话）；尚无 Android 工程代码/APK。模拟器 `F:\MuMu\MuMuPlayer\nx_main`（x86_64，带 adb.exe/MuMuManager.exe），动前先问。

## 6. 接手第一件事

1. `git -C I:\software\LiteCut status --short`、`git log --oneline -6`（应为干净的 main，v0.9.1-12201505 提交 `70dfadf` 或其后继；v0.9.1 提交 `1d14e35`）—— 工作区若脏或别人动过，先看 `git diff` 再决定。
2. 看 `issues.md` 末尾（最新是 I-121 已解决 / I-120 导入性能待办）、`docs\VERIFY.md` 的 T20 / T19 / T18、`docs\REPORT.md` 末尾。
3. 跑 `dotnet build LiteCut.slnx -c Release` 与 `dotnet run --project tests\LiteCut.Tests -c Release`，确认仍 0 警告、114/114（跑测试前别启动 LiteCut 实例；不需要联网）。
4. 等用户新需求/反馈后，按第 3 节流程走：改 → build → 全量测试 → 打包 → 文档 → commit/push（→ Release）。
5. 需要历史细节（每个 Alpha 版本改了什么、为什么、踩过哪些坑）查归档 `docs\archive\HANDOFF-2026-12-19.md`、`docs\REPORT.md`、`issues.md`。
