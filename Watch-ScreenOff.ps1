# 息屏看守：屏幕关着期间看两件事，只记录，不动任何程序。
# 1. 显示器掉线：有的显示器关屏后会反复断开重连（每次系统都要重建显示配置，NVIDIA App、雷蛇、explorer 会跟着漏句柄 / GDI / 显卡内核内存）。
#    亮屏时把每台掉线的次数写进日志。来源：Kernel-PnP/Device Management 日志的 1010 事件。
#    2026-12 本机查明：V277U（DisplayPort）关屏后每 17 秒掉线一次；掉线多的日子就是泄漏的日子。
# 2. 内核分页池第一次连续 2 分钟在涨：调用 Trace-Pool.ps1 录 2 分钟来源（每天最多一次）。
# 以前会自动重启 explorer，已去掉：重启会点亮屏幕，之后的关屏 Windows 没有记录，反而漏了一整天（2026-12-24）。
# 由 Display-Power.ps1 在关屏时启动；同一时间只跑一个，屏幕点亮就退出。日志 data\display-power.log。
# 测试：-NoScreenCheck -NoTrace -MaxMin 1 -Since '2026-12-24 04:03'
param([int]$MaxMin = 2880, [switch]$NoScreenCheck, [switch]$NoTrace, [string]$Since)
$data = Join-Path $PSScriptRoot 'data'
$log = Join-Path $data 'display-power.log'
. (Join-Path $PSScriptRoot 'Screen-State.ps1')
function Log($m) {
    if ((Test-Path $log) -and (Get-Item $log).Length -gt 100KB) { Remove-Item $log -Force }
    Add-Content -Path $log -Value ('{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date), $m) -Encoding UTF8
}
$mtx = New-Object Threading.Mutex($false, 'Global\WatchCatScreenOffWatch')
try { if (-not $mtx.WaitOne(0)) { exit 6 } } catch [Threading.AbandonedMutexException] { }
$t0 = if ($Since) { [datetime]$Since } else { Get-Date }
function Get-ExplorerCpu { (Get-Process explorer -ErrorAction SilentlyContinue | Measure-Object CPU -Sum).Sum }
function Get-Paged { (Get-CimInstance Win32_PerfRawData_PerfOS_Memory).PoolPagedBytes / 1MB }
# 从 $t0 起每台显示器掉线几次："V277U 210 次、..."；没有就是空字符串
function Get-Dropouts {
    $u = $t0.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffZ')
    $c = @{}
    Get-WinEvent -LogName 'Microsoft-Windows-Kernel-PnP/Device Management' -FilterXPath "*[System[(EventID=1010) and TimeCreated[@SystemTime>='$u']]]" -ErrorAction SilentlyContinue |
        ForEach-Object { $id = [string]$_.Properties[0].Value; if ($id -like 'DISPLAY\*') { $c[$id] = 1 + $c[$id] } }
    @($c.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object {
        $d = Get-PnpDevice -InstanceId $_.Key -ErrorAction SilentlyContinue
        $n = if ($d.FriendlyName -match '\((.+)\)') { $matches[1] } elseif ($d.FriendlyName) { $d.FriendlyName } else { $_.Key.Split('\')[1] }
        '{0} {1} 次' -f $n, $_.Value }) -join '、'
}
Log '屏幕关闭：息屏看守已启动（记录显示器掉线和内核分页池）'
$tp = Join-Path $PSScriptRoot 'Trace-Pool.ps1'
$c0 = Get-ExplorerCpu; $p0 = Get-Paged; $pStart = $p0
$traced = [bool]$NoTrace; $hits = 0
for ($i = 1; $i -le $MaxMin; $i++) {
    Start-Sleep -Seconds 60
    if (-not $NoScreenCheck -and -not (Test-ScreenOff)) { break }
    if ($traced) { continue }
    $c1 = Get-ExplorerCpu; $p1 = Get-Paged
    $dc = $c1 - $c0; $dp = $p1 - $p0; $c0 = $c1; $p0 = $p1
    if ($dp -ge 2) { $hits++ } else { $hits = 0 }
    if ($hits -lt 2 -or -not (Test-Path $tp)) { continue }
    $traced = $true
    $why = '关屏期间：内核分页池一分钟涨了 {0:N1} MB，explorer 一分钟用了 {1:N1} 秒 CPU' -f $dp, $dc
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $tp, '-Seconds', '120', '-Reason', $why)
    if (-not $NoScreenCheck) { $a += '-ScreenOffOnly' }   # 开关不能写成 -ScreenOffOnly:True，-File 方式传不进去
    $out = @(& powershell.exe @a) | Select-Object -Last 1
    Log ('息屏看守：{0}；录来源结果 {1}：{2}' -f $why, $LASTEXITCODE, $out)
}
$drop = Get-Dropouts
Log ('息屏看守结束：关屏 {0:N0} 分钟，分页池 {1:N0} → {2:N0} MB；显示器掉线：{3}' -f ((Get-Date) - $t0).TotalMinutes, $pStart, (Get-Paged), $(if ($drop) { $drop } else { '没有' }))
