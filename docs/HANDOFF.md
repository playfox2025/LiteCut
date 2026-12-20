# LiteCut 交接文档（维护与持续更新）

> 更新：2026-12-20 · 交接给下一个会话。旧版流水账（含 Alpha 各版本详细变更、设计决策与坑）已归档到 [docs/archive/HANDOFF-2026-12-19.md](archive/HANDOFF-2026-12-19.md)；本文只放「现在是什么状态、怎么维护、接下来做什么」。

## 0. 一句话

LiteCut 是用 C# / .NET 10 / WPF 写的轻量 PR 风格视频剪辑软件（只调用外部 ffmpeg，随包 GPLv3 构建）。**v0.9.0 已开发完成、真机验收并公开发布**；用户定的版本规则：**v1.0.0 等 Android 手机版出来再发**，当前继续 0.x 迭代。Android 是独立工作区 `I:\software\LiteCut-Android`，交给另一个会话（见其 `docs\ANDROID-DEV-PROMPT.md`），不在本仓库。

## 1. 当前状态（截至 2026-12-20）

| 项 | 值 |
|---|---|
| 版本 | `v0.9.0`（2026-12-19 发布；AppInfo.Version、csproj FileVersion 0.9.0.0、打包/安装脚本默认值一致） |
| 仓库 | https://github.com/playfox2025/LiteCut （公开） |
| main | 以 `git log` 为准；2026-12-20 本次交接提交 `f928429`（之后可能还有小提交）；v0.9.0 发布时 main=`5333138`。工作区干净 |
| tag | `v0.9.0` → `f032c57`（在 main 的 3 个纯文档提交之前；下次发版重新打 tag，勿移动旧 tag） |
| Release | https://github.com/playfox2025/LiteCut/releases/tag/v0.9.0 （release id 489174694，含 3 附件，已核对 sha256） |
| 产物 | `dist\LiteCut-v0.9.0-win-x64-green.zip` 99,427,946 B / 94.8 MB，SHA256 `df5bb4a5b50ebc9393058fddd09084ecd8933fa2734ef5c6b0deea3da9243854`<br>`dist\LiteCut-v0.9.0-win-x64-setup.exe` 69,706,403 B / 66.5 MB，SHA256 `6a4af9b23e226cc7a51fecaaf1c94e43d5283c5fe7cbea1dabffd4ae69ce9f9e`<br>`dist\SHA256SUMS.txt`（两行 hash + 许可说明） |
| 质量 | 构建 0 警告；全量测试 **112/112** 通过（~3.5 s；含真实 ffmpeg 导出/代理/波形、撤销、PR 编辑内核、序列合成、i18n 三语、皮肤 8 套、AppPaths、zh-TC 迁移等） |
| 实测 | 打包脚本：冷启动墙钟 1229 / 930 / 855 ms（max 1229，<2 s）；空闲 WorkingSet 168.3 MB / Private 129.3 MB（<300 MB） |
| 用户机器上已安装的测试副本 | `C:\Users\Administrator\Desktop\新建文件夹`（用户授权安装的 v0.9.0 安装版，带桌面/开始菜单快捷方式、HKCU 卸载项）；用户可能正在用，别随手关 |
| README | 中英双语产品介绍（中文在前）+ 主界面截图 `docs\images\main-window.png`（2026-12-19 用安装版 v0.9.0 打开「演示工程」实拍：素材箱、预览、文字属性、多轨时间轴）。README 定位是介绍，不是进度表 |

已解决并留证的关键项（详见 `issues.md`、`docs\VERIFY.md`）：

- **I-70 / I-71**：播放只有声音预览卡住（泵用 `-re` 首帧太慢）、图片预览不显示（`SequenceComposition.VideoAt` 过滤掉了 Image）→ 已修并真机验。
- **v0.2.1 / v0.2.0**：多图层预览、文字剪辑（T 新建，属性面板/预览手柄拖动缩放旋转）、图片层、纵向滚动条、导出文字层 PNG 叠加、非 16:9 / 21:9 适配、撤销事务化、插入/覆盖粘贴、波纹删除等（历史细节见归档 HANDOFF 与 REPORT）。
- **Alpha_v0.1.x–v0.2.1a**：音量 ±100 dB（0.5 dB 步进）、NSIS 安装程序、预览代理预设、自绘标题栏窗口、6 套双色皮肤 + dark-pro/light、zh-TC、轨道头垃圾桶与目标灯、便携数据目录（exe 旁 Config/lang/skins）、工具栏图标等。
- **v0.9.0（阶段 A/B/C）**：PR 编辑模型剩余 A 级项 A7 轨道目标、A9 空隙导航、A6 逐帧波纹修剪、A5 Q/W/E、A3 Roll、A4 Slip/Slide、A10 Speed 预留字段；I-103 英文皮肤名；I-104 图标缓存（清缓存后资源管理器大/超大图标显示新设计，I-104 关闭）；I-113 安装程序误打包 `publish\Config` 导致变 94 MB 的修复；发布工程化（fixtures 迁 `tests\fixtures\`、NuGet.config 去掉本地 feed、LICENSE MIT + THIRD-PARTY-NOTICES + BUILD + CHANGELOG + .gitignore/.gitattributes + SHA256SUMS）。
- **v0.9.0 真机验收补修**：I-115 选中剪辑时目标轨跟随、I-116 `Timeline.StatusMessage` 未订阅导致轨道头点击提示不显示、I-117 加载时轨道显示序归一化（V2 在 V1 上、A1 最上…）。
- **T18 已真机通过**：A7 全项（轨道头设目标、蓝条、`Ctrl+9/0`、插入粘贴落 V2）、A6 出点/入点（`Ctrl+←/→`、`Ctrl+Shift+→`、`Ctrl+Alt+Shift+→/←`）、Q 正向、W、E、Delete、空隙导航（Shift+; / Ctrl+Shift+;）、Slip（Ctrl+Alt+←/→）、Slide（Alt+←/→）、Roll（Alt+拖相接交界 +22px）；安装（setup `/S /D=…` exit 0）、安装文件 hash 与 publish 一致、快捷方式、卸载项、冷启动。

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
pwsh -NoProfile -File scripts\make-installer.ps1 -Version v0.9.0   # 只重出安装程序（-Nsis <makensis路径> 可指定）
```

> **打包实测前必须没有正在运行的 LiteCut**：单实例互斥会让新进程直接退出，冷启动测不到（`Get-Process LiteCut` 查看；用户副本运行中先征得同意再关）。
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
5. **版本号**：现在继续 `v0.9.x`；`v1.0.0` 等 Android 手机版出来后再发（用户原话：「版本号是v0.9.0，等手机版出来再发v1.0.0」）。改版本号四处一起改：`src\LiteCut.Core\AppInfo.cs`、`src\LiteCut.App\LiteCut.App.csproj`（Version / AssemblyVersion / FileVersion / InformationalVersion）、`scripts\make-package.ps1` 的 `$versionLabel`、`scripts\make-installer.ps1` 的 `-Version` 默认值。
6. 中文交流；汇报用实测数字与截图路径；没验证的就写「未验证」。

## 4. 下次发布怎么做（照这个顺序）

1. 改码 → 测试 → 更新文档/CHANGELOG → 四处版本号 → `make-package.ps1`（顺手看冷启动与内存是否仍达标）→ 核对 `Get-FileHash -Algorithm SHA256 dist\<核心文件>`，改写 `dist\SHA256SUMS.txt` 前两行（新文件名+hash）。
2. `git add/commit`，`git push origin main`；打 annotated tag 并 `git push origin <tag>`（如 `git tag -a v0.9.1 -m "v0.9.1"`）。代理偶尔 502，重试即可。
3. GitHub Release：本机**没有 gh CLI**；用 `git credential fill`（`protocol=https`、`host=github.com`，账号 playfox2025）取 40 位 token，**只放在脚本变量里，不写进仓库/日志/命令行历史**：
   - `POST https://api.github.com/repos/playfox2025/LiteCut/releases`（`tag_name`、`target_commitish: "main"`、`name`、`body`（中英双语：副题、截图、下载表、SHA-256、亮点、链接）、`draft:false`、`prerelease:false`）→ 返回 release `id`。
   - `POST https://uploads.github.com/repos/playfox2025/LiteCut/releases/<id>/assets?name=<文件名>`（`Content-Type: application/octet-stream`、`Authorization: Bearer <token>`）上传绿色包、安装程序、`SHA256SUMS.txt`；复核返回的 `digest`（`sha256:…`）与本地一致；`GET …/releases/tags/<tag>` 看 `assets`。
   - Release 正文模板可参考 `.tmp\alpha50-verify\release-body.md`（如果还在）；`v0.9.0` 的 Release 名称是 `LiteCut v0.9.0 — 轻量级 PR 风格桌面视频剪辑器 | Lightweight PR-style desktop video editor`。
4. 可选：PATCH 仓库 description/homepage/topics（`v0.9.0` 已设置：描述含中英、topics 8 个）。
5. 发完在 `.out\evidence` 留新版本截图（README 图来自 v0.9.0 安装版的「演示工程」），并同步 README 的版本/特性描述。

## 5. 已知遗留 / 可继续做的事（按优先级）

- **I-118 中文输入法拦截裸字母快捷键**：中文输入法中文模式下，Q/W/E 等裸字母在自动化下发时被 IME 截走（切英文输入法，或把 LiteCut 线程键盘输入语言临时切换后立即生效；Ctrl 组合键不受影响）。下一步：评估在 `Window_PreviewKeyDown`/InputBindings 处理 `ImeProcessedKey`、或至少提示用英文输入；已记录 `issues.md`。
- **A10 Speed ≠ 1**：只有字段/夹取（0.1..20）/`SourceSpanUs=round(dur×speed)`/导出与属性面板提示（`speed-not-rendered:<id>`）；**没有变速渲染、没有 UI 设置入口**（改 JSON 才见）。T18 第 8 步（手改 speed=2 看提示）尚未人工逐项看，测试已覆盖。
- **T15 待复核项未逐项人工复核**（清单见 `docs\VERIFY.md` T15）：预览手柄连续操作、拖动吸附线、文字面板滚动、导出文字层临时目录清理、播放中带文字预览等。其中一些在后续版本已复查，接手时按 VERIFY 最新记录为准。
- **卸载未真机执行**：安装（`/S /D=`）→ 启动已验证；`Uninstall.exe` 卸载流程没实跑过；清图标缓存后只确认了安装文件夹的大/超大图标，桌面/开始菜单快捷方式图标未单独核对。
- **Roll 提交后状态栏残留**「滑动需要左右紧邻的剪辑」（仅观感；`issues.md` 末尾有记录，未修）。
- 功能上 `docs\PR-MODEL.md`、`docs\PR-功能全解.md`、`docs\V1.0-PLAN.md` 是后续更新路标；当前导出支持 13 个预设（MP4 H.264/AAC 等），后续可继续做用户反馈的功能与打磨。
- **Android**：`I:\software\LiteCut-Android` 只有 `README.md`、`docs\ANDROID-PLAN.md`、`docs\ANDROID-DEV-PROMPT.md`（2026-12-19 写的完整开发提示词，交给另一个会话）；尚无 Android 工程代码/APK。模拟器 `F:\MuMu\MuMuPlayer\nx_main`（x86_64，带 adb.exe/MuMuManager.exe），动前先问。

## 6. 接手第一件事

1. `git -C I:\software\LiteCut status --short`、`git log --oneline -6`（应为干净的 main，2026-12-20 交接提交 `f928429` 或其后继；v0.9.0 发布时是 `5333138`）—— 工作区若脏或别人动过，先看 `git diff` 再决定。
2. 看 `issues.md` 末尾（最新记录到 I-118/T18 续测）、`docs\VERIFY.md` 的 T18 与 T15、`docs\REPORT.md` 末尾。
3. 跑 `dotnet build LiteCut.slnx -c Release` 与 `dotnet run --project tests\LiteCut.Tests -c Release`，确认仍 0 警告、112/112（跑测试前别启动 LiteCut 实例；不需要联网）。
4. 等用户新需求/反馈后，按第 3 节流程走：改 → build → 全量测试 → 打包 → 文档 → commit/push（→ Release）。
5. 需要历史细节（每个 Alpha 版本改了什么、为什么、踩过哪些坑）查归档 `docs\archive\HANDOFF-2026-12-19.md`、`docs\REPORT.md`、`issues.md`。
