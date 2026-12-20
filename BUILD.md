# 构建与发布（BUILD）

## 环境

- Windows 11 x64（WPF 仅 Windows）
- .NET SDK 10（实机验证版本：10.0.404）
- PowerShell 7（`pwsh`）
- 不需要 Node、npm、Python；.NET 项目没有 `PackageReference`（只用 SDK 自带框架）
- 随包 ffmpeg 放在 `tools\ffmpeg\ffmpeg.exe`（ffmpeg 8.0.1 GPLv3，来源见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)）。该二进制约 99 MB，**不进 git 仓库**（`.gitignore` 已排除），干净克隆后请把它和 `COPYING.GPLv3`、`NOTICE-FFMPEG.txt` 放到 `tools\ffmpeg\`（或随 Release 附件分发）；缺 ffmpeg 时真编码用例会失败
- 打安装程序需要 NSIS 3.x 的 `makensis.exe`：默认从 `.tmp\tools\nsis\Bin\makensis.exe` 读取，
  或用 `make-installer.ps1 -Nsis <路径>` 指定（本机验证版本 3.05）

## 构建

```powershell
dotnet build LiteCut.slnx -c Release
```

## 全量测试

```powershell
dotnet run --project tests\LiteCut.Tests -c Release
```

- 测试是自写的 mini 测试框架（`tests\LiteCut.Tests\TestRunner.cs`），**不要加 `--nologo`**（会被当成过滤词）。
- 测试夹具已随仓库提交在 `tests\fixtures\`（`fixture-lcproj.lcproj` + `测试 素材\`），不需要 `.tmp\fixtures`。
- 默认值：114 条用例（v0.9.1-12201505 起为 114；含 I-115/116/117、I-119、I-121 回归）；含真实 ffmpeg 导出（13 个预设）、取消/清理、代理、波形、撤销栈、PR 风格编辑内核。

## 打包（绿色包 + 安装程序 + 冷启动/内存实测）

```powershell
pwsh -NoProfile -File scripts\make-package.ps1
```

步骤：`dotnet publish`（自包含 win-x64，单目录）→ `.tmp\publish\` → 复制 `tools\ffmpeg` →
压成 `dist\LiteCut-<版本>-win-x64-green.zip` → 调用 `scripts\make-installer.ps1` 生成
`dist\LiteCut-<版本>-win-x64-setup.exe`（NSIS，按用户安装到 `%LOCALAPPDATA%\Programs\LiteCut`）→
连续启动 3 次测冷启动墙钟、空闲 6 s 测 WorkingSet / Private。

> 打包实测启动前请先关闭正在运行的 LiteCut（单实例互斥会让新进程直接退出，测不到启动时间）。
> v0.9.1-12201505 起 `make-package.ps1` 会先检测：若已有 LiteCut 在运行，跳过冷启动/内存实测并给出警告，打包本身照常完成；
> 关闭实例后再执行 `pwsh -NoProfile -File scripts\make-package.ps1 -MeasureOnly` 补测。

只重出安装程序：

```powershell
pwsh -NoProfile -File scripts\make-installer.ps1 -Version v0.9.1-12201505
```

版本号同时改 4 处：`src\LiteCut.Core\AppInfo.cs`（`Version`）、
`src\LiteCut.App\LiteCut.App.csproj`（`Version` / `AssemblyVersion` / `FileVersion` / `InformationalVersion`）、
`scripts\make-package.ps1` 的 `$versionLabel`、`scripts\make-installer.ps1` 的 `-Version` 默认值。`scripts\installer.nsi` 的 `VERSION`/`OUT_FILE` 默认值也同步改，且该文件必须保持 UTF-8 BOM。

小修复（bugfix）**不升 x.y.z**：沿用原版本号加 `-MMDDHHMM` 尾缀（月日时分，打包当时），例如 `v0.9.1-12201505`；`AssemblyVersion`/`FileVersion` 保持纯数字 `0.9.1.0`，`Version` 写 `0.9.1-12201505`，`InformationalVersion` 写 `v0.9.1-12201505`。测试版（试验性功能 / 改底层结构先测）用 `Alpha_` + 对应正式版版本号，例如现时点大改叫 `Alpha_v0.9.1`；测试版 Release 标 `prerelease:true`，只留最新 3 版。

## 运行（开发）

```powershell
src\LiteCut.App\bin\Release\net10.0-windows\LiteCut.exe [工程.lcproj 或 媒体文件...]
```

日志 / 偏好 / 缓存 / 代理 / 临时文件默认都在 exe 旁边的 `Config\`；语言包在 `lang\`、皮肤在 `skins\`（均可改）。

## 依赖下载说明

`NuGet.config` 只保留镜像源（官方 nuget.org 在本机网络下不可达）；项目本身没有第三方 NuGet 依赖。
如需离线还原，可把需要的运行时包放到 `.tmp\local-feed` 并自行在 `NuGet.config` 加回该源
（本地 feed 不进仓库）。
