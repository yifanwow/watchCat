# 记录内核内存池的来源：内核分页池在涨、又看不出是哪个进程时，用系统自带的 wpr 只录几个池标签
# （默认 Gpbm = win32k 的 GDI 位图，VdPN = 显卡内核驱动的显示拓扑对象）的分配 / 释放和分配时的调用栈，
# 再用 EtwPool.cs 读出来：哪些还没释放、是哪个进程的线程在分配、是哪个驱动 / 模块的代码（按调用栈合并）。
# 结果写成 data\incidents\时间-trace-kernel-pool.txt。
# 息屏任务（Display-Power.ps1）在屏幕关闭时自动调用：等 5 分钟、屏幕还关着才录（-Delay 300 -ScreenOffOnly）。也可以手动运行：
#   Trace-Pool.ps1 -Seconds 120 -Open
# 需要管理员权限。只读：只是录事件，不改动任何进程。录的 .etl 读完就删。
param([int]$Seconds = 120, [string]$Reason = '手动记录', [int]$Delay = 0, [switch]$ScreenOffOnly, [switch]$Open, [switch]$KeepEtl)   # -KeepEtl：.etl 另存为 data\pool-debug.etl（调试用）
$ErrorActionPreference = 'Stop'
$tags = 'Gpbm,VdPN'
$dir = Join-Path $PSScriptRoot 'data\incidents'
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { Write-Host '需要管理员权限'; exit 1 }
if ([IntPtr]::Size -ne 8) { Write-Host '需要 64 位 PowerShell'; exit 1 }
$Seconds = [math]::Max(15, [math]::Min(600, $Seconds))

# 屏幕现在是不是关着：看最新一条 Kernel-Power 566（NextSessionType=1 关屏，0 亮屏）
function Test-ScreenOff {
    $e = Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-Power'; Id = 566 } -MaxEvents 1 -ErrorAction SilentlyContinue
    if (-not $e) { return $false }
    foreach ($n in ([xml]$e.ToXml()).Event.EventData.Data) { if ($n.Name -eq 'NextSessionType') { return [int]$n.'#text' -eq 1 } }
    $false
}
if ($Delay -gt 0) { Start-Sleep -Seconds ([math]::Min(3600, $Delay)) }
if ($ScreenOffOnly) {
    if (-not (Test-ScreenOff)) { Write-Host '屏幕已经点亮，这次不录'; exit 4 }
    # 息屏任务自动调用的：每天最多录一次（这期间又关屏触发的几个只有第一个录）
    $mark = Join-Path $dir '.trace-kernel-pool'
    if ((Test-Path $mark) -and (Get-Item $mark).LastWriteTime -gt (Get-Date).AddHours(-20)) { Write-Host '今天已经录过'; exit 5 }
    Set-Content $mark (Get-Date -Format s)
}

$wpr = Join-Path $env:WINDIR 'System32\wpr.exe'
if (-not (Test-Path $wpr)) { Write-Host '这台电脑没有 wpr.exe'; exit 1 }
$st = & $wpr -status 2>&1 | Out-String
if ($st -match 'WPR is recording|正在录制') { Write-Host 'wpr 已经在录制，这次跳过'; exit 2 }
$drive = [IO.Path]::GetPathRoot($env:TEMP)
if ((New-Object IO.DriveInfo($drive)).AvailableFreeSpace -lt 2GB) { Write-Host ('{0} 剩余空间不到 2 GB，这次不录' -f $drive); exit 3 }

$tmp = Join-Path $env:TEMP ('watchcat-pool-{0:yyyyMMddHHmmss}.etl' -f (Get-Date))
$t0 = Get-Date
$k0 = Get-CimInstance Win32_PerfRawData_PerfOS_Memory
$off0 = Test-ScreenOff
try {
    & $wpr -start ((Join-Path $PSScriptRoot 'WatchCatPool.wprp') + '!WatchCatPool') -filemode | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "wpr 启动失败（$LASTEXITCODE）" }
    Start-Sleep -Seconds $Seconds
    & $wpr -stop $tmp -skipPdbGen | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $tmp)) { throw "wpr 停止失败（$LASTEXITCODE）" }
} catch {
    & $wpr -cancel 2>&1 | Out-Null
    Remove-Item $tmp -ErrorAction SilentlyContinue
    throw
}
$k1 = Get-CimInstance Win32_PerfRawData_PerfOS_Memory
$off1 = Test-ScreenOff

if (-not ('EtwPool' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'EtwPool.cs') -ReferencedAssemblies System.Core }
if ($KeepEtl) { Copy-Item $tmp (Join-Path $PSScriptRoot 'data\pool-debug.etl') -Force }
$names = New-Object 'System.Collections.Generic.Dictionary[int,string]'
foreach ($p in Get-Process) { $names[$p.Id] = $p.ProcessName }
$culprit = $null
try { $body = [EtwPool]::Analyze($tmp, $tags, $names, [ref]$culprit) }
finally {
    Remove-Item $tmp -ErrorAction SilentlyContinue
    Remove-Item ($tmp -replace '\.etl$', '.etl.NGENPDB') -Recurse -ErrorAction SilentlyContinue
}

$o = New-Object Text.StringBuilder
function L($s) { [void]$o.AppendLine($s) }
L '=== WatchCat 内核内存来源记录 ==='
L ('记录时间  {0:yyyy-MM-dd HH:mm:ss}    跟踪 {1} 秒    屏幕：{2}' -f $t0, $Seconds, $(if ($off0 -and $off1) { '一直关着' } elseif (-not $off0 -and -not $off1) { '亮着' } else { '中途开 / 关过' }))
L ('为什么记录  {0}' -f $Reason)
L ('看的标签  {0}（Gpbm = win32k 的 GDI 位图，VdPN = 显卡内核驱动 dxgkrnl 的显示拓扑对象）' -f $tags)
L ('内核分页池  {0:N0} → {1:N0} MB' -f ($k0.PoolPagedBytes / 1MB), ($k1.PoolPagedBytes / 1MB))
L ''
L '--- 自动解读 ---'
$mb = [EtwPool]::OutstandingBytes / 1MB
$big = [EtwPool]::BigAddedBytes / 1MB
if ($big -ge 0.5) { L ('  · 大块分配（一页以上）跟踪期间净增 {0:N1} MB：这些没有逐次的分配事件，只能从开始 / 结束快照看出来；下面小块分配的进程和调用栈可以作为线索。' -f $big) }
if ($mb -lt 0.5) { L ('  · 小块分配跟踪期间只留下 {0:N2} MB（{1} 次）没释放：这次没抓到小块在涨，下面仅供参考。' -f $mb, [EtwPool]::OutstandingCount) }
elseif ($culprit) { L ("  · 跟踪期间留下 {0:N1} MB 没释放。调用栈里第一个不属于 Windows 内核 / 图形框架的是 {1}：多半是它在反复分配。看下面「按进程」那一段，是哪个程序的线程在调用。" -f $mb, $culprit) }
else { L ("  · 跟踪期间留下 {0:N1} MB 没释放，调用栈里只有 Windows 内核 / 图形框架自己的模块：看下面「按进程」那一段，是哪个程序的线程在调用（多半就是触发它的程序）。" -f $mb) }
L ''
L $body
L ('（事件计数：{0}）' -f [EtwPool]::Debug)
$file = Join-Path $dir ('{0:yyyyMMdd-HHmmss}-trace-kernel-pool.txt' -f $t0)
[IO.File]::WriteAllText($file, $o.ToString(), (New-Object Text.UTF8Encoding($true)))
Write-Host $file
if ($Open) { Start-Process notepad.exe -ArgumentList "`"$file`"" }
