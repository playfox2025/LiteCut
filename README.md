# LiteCut

轻量级视频编辑器（C# / .NET 10 / WPF），参考 Premiere Pro 的操作逻辑，目标是“双击秒开”。
所有解码/编码/滤镜调用随包 `ffmpeg.exe`，程序内不实现解码器、不链接任何 ffmpeg 库。

## 当前进度

| 里程碑 | 状态 |
|---|---|
| M1 骨架：启动、设置页、语言、皮肤、自检、崩溃日志、绿色包 | 已完成（冷启动 0.75–1.29 s，通过 2 s 指标；`issues.md` I-02 已关闭） |
| M2 导入与素材箱：文件/拖拽导入、探测与缩略图、离线态、保存/重开、去重、删除、定位 | 已完成（人工步骤见 `docs\VERIFY.md` T2） |
| M3 时间轴：多轨渲染、选中/框选、拖动换轨、左右裁剪、分割、删除、撤销重做 | 已完成（人工步骤见 `docs\VERIFY.md` T4） |
| M4 预览与播放：ffmpeg 取帧缓存、图片静帧、空格播放/暂停、逐帧、Home/End、音频混音播放、空隙黑场 | 已完成（人工步骤见 `docs\VERIFY.md` T5） |
| M5 音频操作：真实波形（ffmpeg→10 ms RMS 缓存）、音频分离（V2→A2）、音量 ±100 dB / 0.5 dB 步进、静音、显示波形开关 | 已完成（人工步骤见 `docs\VERIFY.md` T4-9..12） |
| M6 导出：导出对话框、12 预设、单命令 `filter_complex_script`、进度/取消、失败日志、入出点范围 | 已完成（人工步骤见 `docs\VERIFY.md` T6） |
| M7 集成与健壮性：HKCU 右键菜单、语言 100%、无硬编码颜色、临时目录清理、日志/崩溃兜底 | 已完成（人工步骤见 `docs\VERIFY.md` T7；Explorer 菜单点击留人工） |
| M8 发布验收：全量测试、绿色包、验收报告 | 完成：57/57 测试通过、绿色包 94.5 MB（99,121,734 B）；冷启动 2 s 指标通过（`issues.md` I-02 已关闭），详见 `docs\REPORT.md` |
| v0.2 编辑内核 A8/A1/A2：事务化撤销、插入放置、波纹删除 | 完成：67/67 测试通过（+9）、构建 0 警告；绿色包 94.8 MB；详见 `docs\REPORT.md` 与 `issues.md` I-66..I-69 |
| v0.2.1 播放预览修复：修复「按播放键只有声音、预览卡住」与「图片剪辑预览不显示」 | 已验：70/70 测试通过（+3）、构建 0 警告；绿色包 94.8 MB；详见 `issues.md` I-70/I-71、`docs\REPORT.md`、`docs\VERIFY.md` T12 |
| Alpha_v0.1.0 音量滑条与安装程序：音量 ±100 dB、0.5 dB 步进、拖动修复；输出 exe 安装程序 | 已验（音量真机 2026-12-15）：71/71 测试通过（+1）、构建 0 警告；绿色包 94.8 MB + 安装程序 66.4 MB（安装程序未在本机运行验证）；详见 `issues.md` I-72/I-73、`docs\REPORT.md`、`docs\VERIFY.md` T13 |
| Alpha_v0.1.1 交互与预览代理：音量左右键/滚轮、代理默认 1080p30 可在设置改、画质下拉整框可点、设置/导出标题栏统一、深色皮肤去“·PR” | 已验（真机 2026-12-15）：73/73 测试通过（+2）、构建 0 警告；绿色包 94.8 MB + 安装程序 66.4 MB；详见 `issues.md` I-74..I-78、`docs\REPORT.md`、`docs\VERIFY.md` T14 |
| Alpha_v0.2.0 PR 风格 UI：工作区迁到 `I:\software\LiteCut`；时间轴右侧纵向滚动条 + 轨道区滚轮上下；横向滚动条改为像素口径并随缩放联动；预览中拖动画面/文字调位置、缩放、旋转，属性面板“变换”；`T` 新建文字 + PR 式文字属性（内容/字体/字号/粗斜体/行距/对齐/填充/描边/背景/阴影）+ 预览手柄 + 导出文字合成；Android 适配计划单独在 `I:\software\LiteCut-Android` | 已验（真机 2026-12-16）：79/79 测试通过（+6）、构建 0 警告；绿色包 94.8 MB + 安装程序 66.4 MB；详见 `issues.md` I-79..I-83、`docs\REPORT.md`、`docs\VERIFY.md` T15、`docs\PR-REFERENCE-Alpha_v0.2.0.md` |
| Alpha_v0.2.1 体验反馈 14 条：轨道按类型计数 + PR 式垃圾桶删除 + 绿/红悬停提示 + 编号同步；预览代理预设增删改；6 套新配色皮肤 + 浅色柔化；繁体中文；导出“默认/素材规格”档；预览留白用面板底色 + 边缘/中线吸附；21:9 等非 16:9 素材自动适配序列；`,`/`.` 跳编辑点；打开语言/皮肤文件夹；图标核对为最新 | 已验（真机 2026-12-19）：87/87 测试通过（+8）、构建 0 警告；绿色包 94.8 MB + 安装程序 66.5 MB；详见 `issues.md` I-84..I-96、`docs\REPORT.md`、`docs\VERIFY.md` T16 |
| Alpha_v0.2.1a 小版本：内置语言/皮肤单文件化到安装目录 lang\ / skins\（简繁相邻）；配置/日志/缓存/代理/临时收进 <安装目录>\Config 并从旧位置非破坏复制；工具栏垃圾桶换成 PR 线性图标；exe 图标核对最新；16px 图标加入资源 | 已验（真机 2026-12-19）：90/90 测试通过（+3）、构建 0 警告；绿色包 94.8 MB + 安装程序 66.5 MB；繁体包文件名 `zh-TC`；详见 issues.md I-97..I-103、docs\REPORT.md、docs\VERIFY.md T17 |
| **v0.9.0**（正式版 v1.0.0 前的稳定版，2026-12-19）：PR 编辑手感阶段 B 全部落地——A7 轨道目标（点轨道头/左侧蓝条、`Ctrl+9`/`Ctrl+0`、插入粘贴落目标轨）、A9 空隙导航（`Shift+;`/`Ctrl+Shift+;` + 菜单）、A6 逐帧波纹修剪（`Ctrl+←/→` 出点 ±1 帧、`Ctrl+Shift+←/→` ±5 帧、`Ctrl+Alt+Shift+←/→` 入点 ±1 帧）、A5 Q/W/E、A3 Alt+拖交界 Roll、A10 Speed 字段预留（提示不渲染）、A4 Slip/Slide（`Ctrl+Alt+←/→`、`Alt+←/→`）；英文皮肤名（I-103）；MIT LICENSE + ffmpeg GPLv3 声明、BUILD.md、NuGet 清理、fixtures 迁 tests\fixtures；安装程序修复 | 已验（自动化 112/112 + 真机 2026-12-19）：**112/112** 测试通过（+21）、构建 0 警告；绿色包 94.8 MB + 安装程序 66.5 MB（SHA256 见 `dist\SHA256SUMS.txt`）；冷启动最大 1229 ms、WorkingSet 168.3 MB / Private 129.3 MB；已按 T18 完成安装/启动与 A7/A6 真机验证（T18 其余手测留待人工）；详见 issues.md I-103..I-117、docs\REPORT.md、docs\VERIFY.md T18 |

规格：`docs\SPEC.md`（v0.1 冻结）。验收步骤：`docs\VERIFY.md`。问题表：`issues.md`。

## 构建与运行

```powershell
dotnet build LiteCut.slnx
dotnet run --project src\LiteCut.App
```

要求：.NET 10 SDK；运行目录下需要 `tools\ffmpeg\ffmpeg.exe`（构建时会从仓库复制）。

## 测试

```powershell
dotnet run --project tests\LiteCut.Tests\LiteCut.Tests.csproj
```

测试为自研无依赖控制台运行器（本机 NuGet 受限），覆盖时间码、工程读写、偏好、语言包、皮肤包、原子写、真实 ffmpeg 探测、时间轴编辑与预览合成（取源/混音）、PR 编辑内核（轨道目标/空隙导航/逐帧波纹修剪/Q-W-E/Roll/Slip/Slide/Speed 预留）。当前共 **110 条**用例，夹具在 `tests\fixtures\`（不需要 `.tmp\fixtures`）。**不要加 `--nologo`**（会被 mini 框架当成过滤词）。
输出 PASS/FAIL 与退出码，CI 可直接用。

## 绿色包与测量

```powershell
pwsh -File scripts\make-package.ps1
```

产物（v0.9.0，2026-12-19）：`dist\LiteCut-v0.9.0-win-x64-green.zip`（99,427,946 B / 94.8 MB）与 `dist\LiteCut-v0.9.0-win-x64-setup.exe`（NSIS 安装程序，69,706,403 B / 66.5 MB），SHA256 在 `dist\SHA256SUMS.txt`；并打印 3 次冷启动墙钟与空闲内存。安装程序也可单跑 `pwsh -File scripts\make-installer.ps1 -Version v0.9.0`（NSIS 位于 `.tmp\tools\nsis`）。发布前请先关闭正在运行的 LiteCut（单实例互斥）。

## 目录

```
src\LiteCut.Core        模型、时间码、工程序列化、i18n、皮肤、日志、自检、媒体探测
src\LiteCut.App         WPF 外壳（MainWindow / SettingsWindow / 主题与本地化标记）
tests\LiteCut.Tests     控制台测试运行器 + 用例
tools\ffmpeg            ffmpeg.exe（GPLv3，见 NOTICE-FFMPEG.txt 与 COPYING.GPLv3）
docs\SPEC.md            规格（冻结）
docs\VERIFY.md          人工验收步骤
docs\V1.0-PLAN.md       阶段 A/B/C 计划与状态
BUILD.md                构建/测试/打包/发布说明
CHANGELOG.md            版本更新日志（v0.1.0 → v0.9.0）
LICENSE                 代码许可（MIT）；ffmpeg 许可见 THIRD-PARTY-NOTICES.md
scripts\make-package.ps1
```

## ffmpeg 许可

随包 `ffmpeg.exe` 为 GPLv3 构建（gyan.dev essentials），只以独立进程调用。再分发必须保留
`tools\ffmpeg\NOTICE-FFMPEG.txt` 与 `COPYING.GPLv3`，并提供对应源码获取方式（见 NOTICE）。
