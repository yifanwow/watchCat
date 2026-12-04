# 记录句柄来源：某个程序在持续漏句柄时，用系统自带的 wpr（Windows Performance Recorder，内置的 Handle 配置）录一小段
# "句柄创建 / 关闭 + 创建时的调用栈"，再用 EtwHandles.cs 读出来：跟踪期间它新开了哪些句柄、哪些一直没关、
# 是哪个模块的代码打开的（按调用栈合并，标出第一个不属于 Windows 的模块）。结果写成 data\incidents\时间-trace-程序名.txt。
# 看门狗（管理员权限）发现句柄稳定上涨、内核内存也跟着涨时自动调用；也可以手动运行：
#   Trace-Handles.ps1 -Name NVDisplay.Container            （同名的取句柄最多的那个进程）
#   Trace-Handles.ps1 -Id 4648 -Seconds 90 -Reason "句柄 10 分钟 +200"
# 需要管理员权限。只读：只是录事件，不改动任何进程。录的 .etl 读完就删。
param([string]$Name, [int]$Id = 0, [int]$Seconds = 30, [string]$Reason = '手动记录', [switch]$Open, [switch]$KeepEtl)   # -KeepEtl：录的 .etl 另存为 data\trace-debug.etl（调试用）
$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot 'data\incidents'
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { Write-Host '需要管理员权限'; exit 1 }
if ([IntPtr]::Size -ne 8) { Write-Host '需要 64 位 PowerShell'; exit 1 }
$Seconds = [math]::Max(15, [math]::Min(300, $Seconds))

$p = if ($Id -gt 0) { Get-Process -Id $Id } else { Get-Process -Name $Name | Sort-Object HandleCount -Descending | Select-Object -First 1 }
$wpr = Join-Path $env:WINDIR 'System32\wpr.exe'
if (-not (Test-Path $wpr)) { Write-Host '这台电脑没有 wpr.exe'; exit 1 }
# 已经有别的 wpr 在录（比如用户自己在录），不去打断它
$st = & $wpr -status 2>&1 | Out-String
if ($st -match 'WPR is recording|正在录制') { Write-Host 'wpr 已经在录制，这次跳过'; exit 2 }

# 全系统的句柄事件都会录进来（没法只录一个进程），30 秒约 500 MB，读完就删；临时盘空间不够就不录
$drive = [IO.Path]::GetPathRoot($env:TEMP)
$free = (New-Object IO.DriveInfo($drive)).AvailableFreeSpace
if ($free -lt 3GB) { Write-Host ('{0} 剩余空间不到 3 GB，这次不录' -f $drive); exit 3 }
$tmp = Join-Path $env:TEMP ('watchcat-handles-{0:yyyyMMddHHmmss}.etl' -f (Get-Date))
$h0 = $p.HandleCount
$t0 = Get-Date
$k0 = Get-CimInstance Win32_PerfRawData_PerfOS_Memory
try {
    # 自己的精简配置（WatchCatHandles.wprp）；找不到就用系统自带的 Handle 配置（文件大很多）
    $prof = Join-Path $PSScriptRoot 'WatchCatHandles.wprp'
    if (Test-Path $prof) { & $wpr -start "$prof!WatchCatHandles" -filemode | Out-Null } else { & $wpr -start Handle -filemode | Out-Null }
    if ($LASTEXITCODE -ne 0) { throw "wpr 启动失败（$LASTEXITCODE）" }
    Start-Sleep -Seconds $Seconds
    & $wpr -stop $tmp -skipPdbGen | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $tmp)) { throw "wpr 停止失败（$LASTEXITCODE）" }
} catch {
    & $wpr -cancel 2>&1 | Out-Null
    Remove-Item $tmp -ErrorAction SilentlyContinue
    throw
}
$p.Refresh(); $h1 = $p.HandleCount
$k1 = Get-CimInstance Win32_PerfRawData_PerfOS_Memory

if (-not ('EtwHandles' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'EtwHandles.cs') -ReferencedAssemblies System.Core }
if ($KeepEtl) { Copy-Item $tmp (Join-Path $PSScriptRoot 'data\trace-debug.etl') -Force }
$culprit = $null; $leakedN = 0
try { $body = [EtwHandles]::Analyze($tmp, $p.Id, [ref]$culprit); $leakedN = [EtwHandles]::LeakedCount }
finally {
    Remove-Item $tmp -ErrorAction SilentlyContinue
    Remove-Item ($tmp -replace '\.etl$', '.etl.NGENPDB') -Recurse -ErrorAction SilentlyContinue
}

$path = try { $p.MainModule.FileName } catch { (Get-CimInstance Win32_Process -Filter "ProcessId=$($p.Id)").ExecutablePath }
$ver = if ($path -and (Test-Path $path)) { (Get-Item $path).VersionInfo.ProductVersion } else { '' }
$svc = @(Get-CimInstance Win32_Service -Filter "ProcessId=$($p.Id)" | ForEach-Object { $_.Name }) -join ', '
$o = New-Object Text.StringBuilder
function L($s) { [void]$o.AppendLine($s) }
L '=== WatchCat 句柄来源记录 ==='
L ('记录时间  {0:yyyy-MM-dd HH:mm:ss}    跟踪 {1} 秒' -f $t0, $Seconds)
L ('为什么记录  {0}' -f $Reason)
L ('程序  {0}  #{1}    句柄 {2:N0} → {3:N0}    内核分页池 {4:N0} → {5:N0} MB' -f $p.ProcessName, $p.Id, $h0, $h1, ($k0.PoolPagedBytes / 1MB), ($k1.PoolPagedBytes / 1MB))
L ('路径  {0}    版本 {1}' -f $path, $ver)
if ($svc) { L ('服务  {0}' -f $svc) }
L ''
L '--- 自动解读 ---'
# 句柄确实涨了、没关的也够多，才下结论；否则只是正常的开开关关（结束那一刻还没来得及关的几个）
$grew = $h1 - $h0
if ($grew -le 0 -or $leakedN -lt 5) { L ('  · 跟踪期间句柄 {0:+#,0;-#,0;0}，没关的 {1} 个：这次没抓到在漏（可能只在关屏、睡眠唤醒这类特定情况下漏），下面的调用栈仅供参考。' -f $grew, $leakedN) }
elseif ($culprit) { L ("  · 跟踪期间句柄 +{0:N0}。没关的句柄主要是 {1} 里的代码打开的（调用栈里第一个不属于 Windows 的模块），漏洞多半在这个模块里：可以查它属于哪个功能 / 插件、试着关掉那个功能，或换个版本。" -f $grew, $culprit) }
else { L ('  · 跟踪期间句柄 +{0:N0}，但调用栈里没有 Windows 以外的模块：多半是 Windows 自己的组件在漏（看下面是哪个系统 DLL）。' -f $grew) }
L ''
L $body
$safe = ($p.ProcessName -replace '[^\w\.\-]', '_')
$file = Join-Path $dir ('{0:yyyyMMdd-HHmmss}-trace-{1}.txt' -f $t0, $safe)
[IO.File]::WriteAllText($file, $o.ToString(), (New-Object Text.UTF8Encoding($true)))
Write-Host $file
if ($Open) { Start-Process notepad.exe -ArgumentList "`"$file`"" }
