# 生成绿色包并做基础测量

# 用法：在仓库根目录执行
#   pwsh -File scripts\make-package.ps1
#   pwsh -File scripts\make-package.ps1 -MeasureOnly

param(
    [switch]$MeasureOnly,
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$versionLabel = 'Alpha_v0.9.6-01021644'
$publishDir = Join-Path $root '.tmp\publish'
$distDir = Join-Path $root 'dist'
$zipPath = Join-Path $distDir "LiteCut-$versionLabel-win-x64-green.zip"
$exe = Join-Path $publishDir 'LiteCut.exe'

if (-not $MeasureOnly) {
    if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
    dotnet publish (Join-Path $root 'src\LiteCut.App\LiteCut.App.csproj') `
        -c $Configuration -r $Runtime --self-contained true `
        -p:DebugType=none -p:SatelliteResourceLanguages=zh-Hans `
        -o $publishDir -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw 'publish 失败' }

    New-Item -ItemType Directory -Force $distDir | Out-Null
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $publishDir, $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal, $false)

    $zipMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
    Write-Host "绿色包: $zipPath ($zipMb MB)"
    if ($zipMb -ge 300) { Write-Warning '包体超过 300 MB 硬上限' }
    elseif ($zipMb -ge 240) { Write-Warning ("包体 $zipMb MB 超过软目标 240 MB") }

    # 同时输出 exe 安装程序（NSIS 3.05，位于 .tmp\tools\nsis）
    & (Join-Path $root 'scripts\make-installer.ps1') -Version $versionLabel -Runtime $Runtime
}

# ---- 冷启动/内存测量前确认没有正在运行的 LiteCut ----
# App.OnStartup 用单实例互斥 "LiteCut.SingleInstance.v1"：若用户正开着 LiteCut，
# 这里新起的测量进程会立刻退出（MainWindow 永不出现 → 白等 20 s 报错），
# 所以检测到已有实例时跳过测量，事后再用 -MeasureOnly 补测。
$running = @(Get-Process -Name 'LiteCut' -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    $pids = ($running | ForEach-Object { $_.Id }) -join ','
    Write-Warning "检测到 LiteCut 正在运行（PID $pids）：跳过冷启动/内存实测（单实例互斥会干扰测量）；关闭后再执行 pwsh -File scripts\make-package.ps1 -MeasureOnly 补测。"
    return
}

# ---- 冷启动测量：3 次，取每轮 MainWindow 出现的墙钟时间 ----
$runs = @()
for ($i = 1; $i -le 3; $i++) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $exe -PassThru
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 20
        $p.Refresh()
        if ($p.MainWindowHandle -ne 0 -and $p.MainWindowTitle -ne '') { break }
    }
    $sw.Stop()
    $runs += [pscustomobject]@{ Run = $i; WallMs = $sw.ElapsedMilliseconds; Pid = $p.Id }
    Start-Sleep -Milliseconds 600
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 600
}
$runs | Format-Table -AutoSize
$max = ($runs | Measure-Object WallMs -Maximum).Maximum
Write-Host "冷启动墙钟: 最大 $max ms（SPEC 要求 < 2000 ms）"
if ($max -ge 2000) { Write-Warning '未达 2 s 指标，见 issues.md I-02' }

# ---- 空闲内存：静置 6 s 后取 WorkingSet ----
$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 6
$p.Refresh()
Write-Host ("空闲内存: WorkingSet {0:N1} MB，Private {1:N1} MB（SPEC 要求 < 300 MB）" -f ($p.WorkingSet64/1MB), ($p.PrivateMemorySize64/1MB))
Stop-Process -Id $p.Id -Force
