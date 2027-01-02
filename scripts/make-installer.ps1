# 生成 LiteCut 的 exe 安装程序（NSIS，随包 .tmp\tools\nsis）
# 用法：pwsh -NoProfile -File scripts\make-installer.ps1 [-Version Alpha_v0.9.6-01021644] [-Nsis <makensis.exe 路径>]

param(
    [string]$Version = 'Alpha_v0.9.6-01021644',
    [string]$Runtime = 'win-x64',
    [string]$Nsis = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$publishDir = Join-Path $root '.tmp\publish'
$distDir = Join-Path $root 'dist'
$outFile = Join-Path $distDir ("LiteCut-$Version-$Runtime-setup.exe")
$nsis = if ($Nsis) { $Nsis } else { Join-Path $root '.tmp\tools\nsis\Bin\makensis.exe' }
$icon = Join-Path $root 'src\LiteCut.App\Assets\litecut.ico'
$script = Join-Path $root 'scripts\installer.nsi'

if (-not (Test-Path (Join-Path $publishDir 'LiteCut.exe'))) { throw "缺少 $publishDir\LiteCut.exe，请先 publish（make-package.ps1）" }
if (-not (Test-Path $nsis)) { throw "缺少 NSIS 编译器 $nsis（可下载 NSIS 3.x 后用 -Nsis 指定 makensis.exe，或放到 .tmp\tools\nsis\Bin\）" }

# 安装目录里的 Config 是运行时生成的（偏好/日志/缓存/代理），不能打进安装包。
# make-package 的测量会在 publish 目录里生成 Config；重出安装程序前必须清掉。
$publishConfig = Join-Path $publishDir 'Config'
if (Test-Path $publishConfig) { Remove-Item $publishConfig -Recurse -Force }

# NSIS 3.05 的 SimpChinese 语言文件是 UTF-8 无 BOM；Unicode true 的脚本要求带 BOM，否则报 "Bad text encoding"。
$nsisRoot = Split-Path -Parent (Split-Path -Parent $nsis)
$langDir = Join-Path $nsisRoot 'Contrib\Language files'
if (Test-Path $langDir) {
    foreach ($langFile in @('SimpChinese.nlf', 'SimpChinese.nsh')) {
        $lf = Join-Path $langDir $langFile
        if (Test-Path $lf) {
            $bytes = [System.IO.File]::ReadAllBytes($lf)
            if ($bytes.Length -lt 3 -or $bytes[0] -ne 0xEF -or $bytes[1] -ne 0xBB -or $bytes[2] -ne 0xBF) {
                $text = [System.Text.Encoding]::UTF8.GetString($bytes)
                [System.IO.File]::WriteAllText($lf, $text, (New-Object System.Text.UTF8Encoding($true)))
            }
        }
    }
}

New-Item -ItemType Directory -Force $distDir | Out-Null
if (Test-Path $outFile) { Remove-Item $outFile -Force }

& $nsis /V2 "/DVERSION=$Version" "/DOUT_FILE=$outFile" "/DPUBLISH_DIR=$publishDir" "/DICON_FILE=$icon" $script
if ($LASTEXITCODE -ne 0) { throw "NSIS 打包失败（exit $LASTEXITCODE）" }
$mb = [math]::Round((Get-Item $outFile).Length / 1MB, 1)
Write-Host "安装程序: $outFile ($mb MB)"
