<div align="center">

# LiteCut

**轻量级 PR 风格桌面视频剪辑器**
*Lightweight PR-style desktop video editor*

简体中文 · [English](#english)

</div>

![LiteCut 主界面：素材箱、预览、文字属性与多轨时间轴](docs/images/main-window.png)

*LiteCut 主界面 —— 素材箱 / 预览 / 属性面板 / 多轨时间轴（截图为中文界面、深色皮肤）*

---

## 简体中文

### 关于 LiteCut

**LiteCut —— 轻量级 PR 风格桌面视频剪辑器（.NET 10 / WPF，外部 ffmpeg）**

LiteCut 是一款为 Windows 打造的轻量级桌面视频剪辑器。操作逻辑参考 Adobe Premiere Pro：启动快、界面干净，专注日常剪辑最常用的动作——导入、排列、修剪、加字幕、调音量、导出。

- **轻量**：单目录绿色包约 95 MB（含随包 ffmpeg），无需另装 .NET 运行时；安装程序约 66 MB。
- **快**：冷启动约 1 秒（实机测量约 0.9–1.2 秒）。
- **不重复造轮子**：所有解码、编码、滤镜都交给随包的 `ffmpeg.exe` 子进程完成；程序内不嵌入解码器、不链接 ffmpeg 库。

### 功能特性

- **素材箱与代理**：拖拽或对话框导入视频、音频、图片；自动探测分辨率、帧率、时长并生成缩略图；预览来源统一为「原画（默认）｜H.264 预览代理预设」，预设可增删改（尺寸、帧率）、拖动排序、点选即生效，预览框下快捷选择同步；代理后台按需生成、不挡导入，可清理未使用文件；自动保存工程，离线素材提示。
- **多轨时间轴**：视频轨、音频轨、文字轨（每类最多 8 条，可增删、自动重编号）；点选/框选、跨轨拖动、拖边裁剪、分割、删除、波纹删除、覆盖粘贴与插入粘贴；事务化撤销/重做（200 步）；缩放、滚动与吸附。
- **PR 风格编辑手感**：轨道目标（点轨道头，或 `Ctrl+9` / `Ctrl+0`）；编辑点导航（`,` / `.`）；空隙导航（`Shift+;` / `Ctrl+Shift+;`）；逐帧波纹修剪；Q / W / E 修剪到播放头；`Alt` 拖动交界做 Roll；Slip / Slide。快捷键见下表。
- **音频**：真实波形（ffmpeg RMS 缓存）、音频分离、音量 −100 … +100 dB（0.5 dB 步进，支持滚轮与左右键微调）、静音、播放时多轨实时混音。
- **文字与变换**：按 `T` 新建文字；可改内容、字体、字号、粗斜体、行距、对齐、填充、描边、背景、阴影；在预览里直接拖动、缩放、旋转，或在属性面板调位置、缩放、旋转、不透明度、锚点。
- **导出**：H.264 等 12 套预设（含「使用素材规格」自动档），可设分辨率、帧率、码率、CRF；导出整条序列或入出点范围；带进度与取消；导出时合成文字层。
- **外观与语言**：8 套皮肤（含浅色与多套高对比配色），界面支持简体中文 / 繁體中文 / English；语言包与皮肤是安装目录里可编辑的 JSON 文件。
- **绿色与安装**：同时提供便携绿色包与 NSIS 安装程序（按当前用户安装，创建开始菜单、桌面快捷方式与卸载项）。

### 下载与安装

前往 [Releases](https://github.com/playfox2025/LiteCut/releases) 下载 **LiteCut Alpha_v0.9.2**（测试版，预览代理体验改造，见下方说明）；稳定版仍是 `v0.9.1-12201505`。

| 文件 | 说明 |
|---|---|
| `LiteCut-Alpha_v0.9.2-win-x64-setup.exe`（约 66.5 MB） | 安装程序，推荐 |
| `LiteCut-Alpha_v0.9.2-win-x64-green.zip`（约 94.8 MB） | 绿色包，解压即用 |
| `SHA256SUMS.txt` | SHA-256 校验值 |

> **Alpha_v0.9.2（测试版，2026-12-28）**：预览代理体验改造——预览来源统一为「原画（默认）｜代理预设」，设置页照皮肤/语言即点即用、鼠标拖动排序，预览框下快捷选择即时同步；导入不再同步转码，选了代理才在后台按需生成（播放时自动暂停、可取消、失败回退原画），已是合规 H.264 的源直接放原画。测试版 Release 标为 prerelease，只保留最新 3 个测试版；稳定版全部保留。

**系统要求**：Windows 10 / 11 x64。两个包都是自包含发布，已带 .NET 运行时，不需要另外安装 .NET。

- **安装程序**：默认按当前用户安装（`%LOCALAPPDATA%\Programs\LiteCut`，向导里可改目录），自动创建开始菜单与桌面快捷方式，并在「应用和功能」里登记卸载项。
- **绿色包**：解压到任意目录，运行 `LiteCut.exe`。请保留整个目录，不要把 `LiteCut.exe` 单独拷走——它还需要同目录的 DLL 与 `tools\ffmpeg\ffmpeg.exe`。

### 常用快捷键（节选）

| 操作 | 快捷键 |
|---|---|
| 播放 / 暂停 | `Space` |
| 逐帧后退 / 前进 | `←` / `→`（加 `Shift` 为 5 帧） |
| 设置入点 / 出点 | `I` / `O`；清除用 `Ctrl+Shift+X` |
| 在播放头分割 | `Ctrl+K` |
| 删除 / 波纹删除 | `Delete` / `Shift+Delete` |
| 新建文字 | `T` |
| 撤销 / 重做 | `Ctrl+Z` / `Ctrl+Y` |
| 复制 / 粘贴 / 插入粘贴 | `Ctrl+C` / `Ctrl+V` / `Ctrl+Shift+V` |
| 跳到上一个 / 下一个编辑点 | `,` / `.` |
| 跳到上一个 / 下一个空隙 | `Ctrl+Shift+;` / `Shift+;` |
| Q / W / E | 上一编辑点波纹修剪到播放头 / 下一编辑点波纹修剪到播放头 / 扩展选中剪辑到播放头 |
| 修剪出点 / 入点 | `Ctrl+←/→` / `Ctrl+Alt+←/→`（加 `Shift` 为 5 帧） |
| Roll（交界处） | `Alt` + 拖动两段剪辑的交界 |
| Slip / Slide | `Ctrl+Alt+←/→` / `Alt+←/→` |
| 切换目标视频轨 / 音频轨 | `Ctrl+9` / `Ctrl+0`（或点击轨道头） |
| 静音选中剪辑 | `S` |

完整说明与人工验收步骤见 [`docs/SPEC.md`](docs/SPEC.md)、[`docs/VERIFY.md`](docs/VERIFY.md)。

### 从源码构建

需要 **.NET 10 SDK** 与 PowerShell 7；只有打包安装程序时才需要 NSIS 3.x。详细说明见 [`BUILD.md`](BUILD.md)。

```powershell
# 把 ffmpeg 8.0.1（GPLv3）放到 tools\ffmpeg\ffmpeg.exe
# 二进制约 99 MB，不随 git 仓库分发；绿色包里已带一份，或按 BUILD.md 获取
dotnet build LiteCut.slnx -c Release
dotnet run --project tests\LiteCut.Tests -c Release

# 生成绿色包 + 安装程序，并实测冷启动与空闲内存
pwsh -NoProfile -File scripts\make-package.ps1
```

### 许可

- LiteCut 源代码采用 **MIT License**，见 [`LICENSE`](LICENSE)。
- 随包分发的 ffmpeg（`tools\ffmpeg\ffmpeg.exe`，ffmpeg 8.0.1 gyan.dev essentials build）仍按其原许可 **GPLv3** 授权。LiteCut 仅以独立进程调用它。再分发时请保留 `tools\ffmpeg\NOTICE-FFMPEG.txt` 与 `COPYING.GPLv3`，并遵守其源码获取要求；详见 [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md)。

---

## English

### About LiteCut

**LiteCut — lightweight PR-style desktop video editor (.NET 10 / WPF, external ffmpeg)**

LiteCut is a lightweight desktop video editor for Windows with an Adobe Premiere Pro–inspired workflow. It starts fast, keeps a clean interface, and focuses on the everyday editing moves: import, arrange, trim, add titles, adjust levels, and export.

- **Lightweight**: single-folder portable package of about 95 MB (including the bundled ffmpeg); no separate .NET runtime installation. Installer about 66 MB.
- **Fast**: cold start around one second (about 0.9–1.2 s measured).
- **No reimplemented codecs**: all decoding, encoding and filtering run through the bundled `ffmpeg.exe` child process. The app embeds no decoder and links no ffmpeg library.

### Features

- **Media bin & proxies**: drag-and-drop or dialog import of video, audio and images; automatic probing (resolution, frame rate, duration) and thumbnails; preview source is Original by default or an H.264 preview-proxy preset (editable size/frame rate, drag to reorder, click to apply, quick picker in sync); proxies are generated on demand in the background without blocking import, with unused-file cleanup; project autosave and offline-media warnings.
- **Multi-track timeline**: video, audio and text tracks (up to 8 per type, add/delete with automatic renumbering); click and marquee selection, cross-track dragging, edge trimming, split, delete, ripple delete, overwrite paste and insert paste; transactional undo/redo (200 steps); zoom, scroll and snapping.
- **PR-style editing feel**: track targeting (click a track header, or `Ctrl+9` / `Ctrl+0`); edit-point navigation (`,` / `.`); gap navigation (`Shift+;` / `Ctrl+Shift+;`); frame-by-frame ripple trimming; Q / W / E trim-to-playhead operations; `Alt`-drag Roll on a cut; Slip and Slide. See the shortcut table below.
- **Audio**: real waveforms (ffmpeg RMS cache), audio detach, volume from −100 to +100 dB in 0.5 dB steps (mouse wheel and arrow-key fine tuning), mute, and real-time multi-track audio mixing during playback.
- **Titles & transform**: press `T` to add a text clip; edit content, font, size, bold/italic, line spacing, alignment, fill, stroke, background and shadow; drag, scale and rotate directly in the preview, or edit position, scale, rotation, opacity and anchor in the properties panel.
- **Export**: H.264 and other presets (12 in total, including an automatic "use source specs" preset); configurable resolution, frame rate, bitrate and CRF; export the whole sequence or the in/out range; progress and cancel; text layers are composited during export.
- **Looks & languages**: 8 skins (including a light theme and several high-contrast palettes); UI in 简体中文 / 繁體中文 / English; language packs and skins are editable JSON files inside the install directory.
- **Portable & installer**: a portable zip and an NSIS setup (per-user install, Start Menu and desktop shortcuts, uninstall entry).

### Download & install

Download **LiteCut Alpha_v0.9.2** (beta build: preview-proxy experience overhaul) from [Releases](https://github.com/playfox2025/LiteCut/releases); the latest stable small fix remains `v0.9.1-12201505`.

| File | Description |
|---|---|
| `LiteCut-Alpha_v0.9.2-win-x64-setup.exe` (about 66.5 MB) | Installer (recommended) |
| `LiteCut-Alpha_v0.9.2-win-x64-green.zip` (about 94.8 MB) | Portable package — unzip and run |
| `SHA256SUMS.txt` | SHA-256 checksums |

> **Alpha_v0.9.2 (beta build, 2026-12-28)** — preview source is now one concept: Original (default) or a proxy preset. The proxy list in Settings behaves like Language/Skin (click to apply, drag to reorder); the quick picker under the preview stays in sync. Import no longer transcodes synchronously: proxies are generated on demand in the background only when a preset is selected, paused while playing, cancellable, falling back to Original on failure; sources already compliant H.264 play as-is. Alpha builds are published as prereleases and only the 3 newest test builds are kept.

**Requirements**: Windows 10 / 11 x64. Both packages are self-contained and include the .NET runtime; no separate .NET installation is needed.

- **Installer**: per-user by default (`%LOCALAPPDATA%\Programs\LiteCut`; the wizard lets you change the folder). It creates Start Menu and desktop shortcuts and registers an uninstall entry in Apps & features.
- **Portable package**: unzip anywhere and run `LiteCut.exe`. Keep the whole folder together — `LiteCut.exe` also needs the DLLs beside it and `tools\ffmpeg\ffmpeg.exe`.

### Keyboard shortcuts (selection)

| Action | Shortcut |
|---|---|
| Play / pause | `Space` |
| Step back / forward one frame | `←` / `→` (`Shift` for 5 frames) |
| Set in / out point | `I` / `O`; clear with `Ctrl+Shift+X` |
| Split at playhead | `Ctrl+K` |
| Delete / ripple delete | `Delete` / `Shift+Delete` |
| New text clip | `T` |
| Undo / redo | `Ctrl+Z` / `Ctrl+Y` |
| Copy / paste / insert paste | `Ctrl+C` / `Ctrl+V` / `Ctrl+Shift+V` |
| Previous / next edit point | `,` / `.` |
| Previous / next gap | `Ctrl+Shift+;` / `Shift+;` |
| Q / W / E | Ripple-trim previous edit to playhead / ripple-trim next edit to playhead / extend selected clips to playhead |
| Trim out / in point | `Ctrl+←/→` / `Ctrl+Alt+←/→` (`Shift` for 5 frames) |
| Roll at a cut | `Alt` + drag the boundary between two clips |
| Slip / Slide | `Ctrl+Alt+←/→` / `Alt+←/→` |
| Target video / audio track | `Ctrl+9` / `Ctrl+0` (or click the track header) |
| Mute selected clip | `S` |

The complete reference and manual verification steps are in [`docs/SPEC.md`](docs/SPEC.md) and [`docs/VERIFY.md`](docs/VERIFY.md) (Chinese).

### Build from source

Requires the **.NET 10 SDK** and PowerShell 7; NSIS 3.x is only needed to build the installer. See [`BUILD.md`](BUILD.md) for details.

```powershell
# Put ffmpeg 8.0.1 (GPLv3) at tools\ffmpeg\ffmpeg.exe
# The ~99 MB binary is not in git; the portable zip already contains it, or see BUILD.md
dotnet build LiteCut.slnx -c Release
dotnet run --project tests\LiteCut.Tests -c Release

# Build the portable zip + installer and measure cold start / idle memory
pwsh -NoProfile -File scripts\make-package.ps1
```

### License

- LiteCut source code is licensed under the **MIT License** — see [`LICENSE`](LICENSE).
- The bundled ffmpeg (`tools\ffmpeg\ffmpeg.exe`, ffmpeg 8.0.1 gyan.dev essentials build) remains under its own **GPLv3** license. LiteCut only invokes it as a separate process. When redistributing, keep `tools\ffmpeg\NOTICE-FFMPEG.txt` and `COPYING.GPLv3` and comply with its source-availability terms; see [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).
