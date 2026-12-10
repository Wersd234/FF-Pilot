# 一键打包：生成发布用 exe + 插件 zip
# 用法：pwsh -File tools\pack.ps1            （默认 Release）
#       pwsh -File tools\pack.ps1 -SkipPlugin（只打 exe）

param(
    [string]$Configuration = 'Release',
    [switch]$SkipPlugin
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$env:DALAMUD_HOME = "$env:APPDATA\XIVLauncherCN\addon\Hooks\dev"

Write-Host "== 1/3 编译橋接插件 ($Configuration) ==" -ForegroundColor Cyan
Push-Location (Join-Path $root 'CockpitBridge')
dotnet build -c $Configuration --nologo -v q
Pop-Location

if (-not $SkipPlugin) {
    Write-Host "== 2/3 打包插件 zip ==" -ForegroundColor Cyan
    $built = Join-Path $root 'CockpitBridge\bin' $Configuration
    $stage = Join-Path $dist 'plugin-stage'
    Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Path (Join-Path $stage 'ui') -Force | Out-Null

    Copy-Item (Join-Path $built 'CockpitBridge.dll') $stage
    Copy-Item (Join-Path $built 'CockpitBridge.deps.json') $stage -ErrorAction SilentlyContinue
    Copy-Item (Join-Path $root 'CockpitBridge\CockpitBridge.json') $stage
    Copy-Item (Join-Path $root 'CockpitBridge\ui\*') (Join-Path $stage 'ui') -Recurse -Force

    $zip = Join-Path $dist 'CockpitBridge-0.1.0.zip'
    Remove-Item $zip -Force -ErrorAction SilentlyContinue
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
    Remove-Item $stage -Recurse -Force
    Write-Host "   插件包: $zip" -ForegroundColor Green
}

Write-Host "== 3/3 发布外壳 exe（自包含单文件）==" -ForegroundColor Cyan
Get-Process CockpitShell -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.Id -Force }
Start-Sleep -Milliseconds 500

Push-Location (Join-Path $root 'CockpitShell')
dotnet publish -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false `
    -o (Join-Path $dist 'CockpitShell') --nologo -v q
Pop-Location

Remove-Item (Join-Path $dist 'CockpitShell\*.xml') -ErrorAction SilentlyContinue
$exe = Join-Path $dist 'CockpitShell\CockpitShell.exe'
$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "   exe: $exe ($size MB)" -ForegroundColor Green
Write-Host "完成。" -ForegroundColor Cyan
