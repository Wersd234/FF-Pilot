<#
.SYNOPSIS
    离线读取本机已安装 Dalamud / FFXIVClientStructs / Lumina 的真实 API 签名。

.DESCRIPTION
    用于替代「打开 IDE 手动翻元数据」，直接回答 docs/02-engineering.md 的待核实项。
    依赖 Dalamud 自带的 Mono.Cecil.dll，不需要 .NET SDK、不需要联网、不需要启动游戏。

.EXAMPLE
    .\Inspect-DalamudApi.ps1 -TypePattern 'IPlayerState','IObjectTable','IFramework'

.EXAMPLE
    .\Inspect-DalamudApi.ps1 -Assembly 'Lumina.Excel.dll' -TypePattern 'Sheets.ClassJob','Sheets.Status'

.EXAMPLE
    .\Inspect-DalamudApi.ps1 -MemberPattern 'ShieldValue','ExecuteSlotById','IsActionHighlighted'
#>
[CmdletBinding()]
param(
    [string]$HooksPath = "$env:APPDATA\XIVLauncherCN\addon\Hooks",
    [string[]]$Assembly = @('Dalamud.dll', 'FFXIVClientStructs.dll'),
    [string[]]$TypePattern = @(),
    [string[]]$MemberPattern = @(),
    [int]$MaxMembers = 60,
    [int]$MaxLine = 160
)

$ErrorActionPreference = 'Stop'

function Resolve-HooksDir([string]$root) {
    if (Test-Path (Join-Path $root 'Dalamud.dll')) { return $root }
    $ver = Get-ChildItem $root -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path (Join-Path $_.FullName 'Dalamud.dll') } |
        Sort-Object { [version]($_.Name) } -ErrorAction SilentlyContinue |
        Select-Object -Last 1
    if (-not $ver) { throw "在 $root 下找不到含 Dalamud.dll 的版本目录" }
    return $ver.FullName
}

$dir = Resolve-HooksDir $HooksPath
Write-Host "== Hooks: $dir" -ForegroundColor DarkGray

Add-Type -Path (Join-Path $dir 'Mono.Cecil.dll')

$mods = @()
foreach ($a in $Assembly) {
    $path = Join-Path $dir $a
    if (-not (Test-Path $path)) { Write-Host "!! 缺少程序集 $a" -ForegroundColor Yellow; continue }
    $mods += [Mono.Cecil.ModuleDefinition]::ReadModule($path)
    $v = $mods[-1].Assembly.Name.Version
    Write-Host ("== {0,-24} {1}" -f $a, $v) -ForegroundColor DarkGray
}
Write-Host ""

function Format-Sig($m) {
    $ps = @($m.Parameters | ForEach-Object { "$($_.ParameterType.FullName) $($_.Name)" }) -join ', '
    $s = "$($m.ReturnType.FullName) $($m.Name)($ps)"
    if ($s.Length -gt $script:MaxLine) { $s = $s.Substring(0, $script:MaxLine) + '…' }
    return $s
}

function Dump-Type($type) {
    Write-Host ("TYPE  {0}" -f $type.FullName) -ForegroundColor Cyan
    foreach ($p in @($type.Properties | Where-Object { $_.GetMethod -and $_.GetMethod.IsPublic })) {
        $acc = @()
        if ($p.GetMethod -and $p.GetMethod.IsPublic) { $acc += 'get' }
        if ($p.SetMethod -and $p.SetMethod.IsPublic) { $acc += 'set' }
        Write-Host ("  prop {0,-6} {1} {2}" -f ($acc -join '/'), $p.PropertyType.FullName, $p.Name)
    }
    foreach ($m in (@($type.Methods | Where-Object { $_.IsPublic -and -not $_.IsGetter -and -not $_.IsSetter }) | Select-Object -First $script:MaxMembers)) {
        Write-Host ("  meth " + (Format-Sig $m))
    }
    foreach ($f in (@($type.Fields | Where-Object { $_.IsPublic }) | Select-Object -First $script:MaxMembers)) {
        Write-Host ("  fld  {0} {1}" -f $f.FieldType.FullName, $f.Name)
    }
    Write-Host ""
}

$allTypes = @()
foreach ($m in $mods) { $allTypes += @($m.GetTypes()) }

foreach ($pat in $TypePattern) {
    $rx = [regex]::Escape($pat)
    $hits = @($allTypes | Where-Object { $_.FullName -match $rx } | Select-Object -First 6)
    if ($hits.Count -eq 0) { Write-Host "!! 没有类型匹配 '$pat'" -ForegroundColor Yellow; Write-Host ''; continue }
    foreach ($t in $hits) { Dump-Type $t }
}

if ($MemberPattern.Count -gt 0) {
    Write-Host "== 按成员名搜索 ==" -ForegroundColor Cyan
    foreach ($pat in $MemberPattern) {
        Write-Host ""
        Write-Host "-- '$pat'" -ForegroundColor Yellow
        $found = $false
        foreach ($t in $allTypes) {
            $mh = @($t.Methods | Where-Object { $_.IsPublic -and $_.Name -like "*$pat*" })
            $ph = @($t.Properties | Where-Object { $_.Name -like "*$pat*" })
            $fh = @($t.Fields | Where-Object { $_.IsPublic -and $_.Name -like "*$pat*" })
            if (($mh.Count + $ph.Count + $fh.Count) -eq 0) { continue }
            $found = $true
            Write-Host ("  {0}" -f $t.FullName) -ForegroundColor DarkGray
            foreach ($p in $ph) { Write-Host ("    prop {0} {1}" -f $p.PropertyType.FullName, $p.Name) }
            foreach ($m in ($mh | Select-Object -First 8)) { Write-Host ("    meth " + (Format-Sig $m)) }
            foreach ($f in ($fh | Select-Object -First 8)) { Write-Host ("    fld  {0} {1}" -f $f.FieldType.FullName, $f.Name) }
        }
        if (-not $found) { Write-Host "  （无匹配）" }
    }
}

Write-Host ""
Write-Host "== 完成：以上签名来自本机实际安装的程序集 ==" -ForegroundColor Green
