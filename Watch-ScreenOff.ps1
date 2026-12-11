# 息屏看守：屏幕关着期间每分钟看一次 explorer（资源管理器）和内核分页池。
# 背景：有些天关屏后 explorer 会在后台一直空转（每分钟几秒 CPU），同时显卡内核内存（分页池 Gpbm / VdPN）每小时涨约 200 MB，
#       漏掉的内存只有重启电脑才收得回；explorer 不忙的那些天关屏一整晚也不涨。
# 1. 第一次发现异常（连续 2 分钟 explorer 忙或分页池涨）：调用 Trace-Pool.ps1 录 2 分钟内核内存来源（每天最多一次），找出 explorer 里是哪个模块。
# 2. 兜底：explorer 连续 10 分钟都在忙、这 10 分钟分页池也涨了 10 MB 以上，就重启 explorer（只结束外壳那一个进程，Windows 会自动把它拉起来）。
#    每次关屏最多重启 2 次。影响：任务栏 / 桌面图标重新加载，开着的文件夹窗口会关掉；别的程序不受影响。用户已同意（2026-12-11）。
# 屏幕点亮就退出。由 Display-Power.ps1 在关屏时启动；同一时间只跑一个。需要管理员（录内核事件要用）。
# 设置：settings.json 的 explorerGuard=false 关掉兜底（只记录，不重启）。日志写 data\display-power.log。
# 测试：-NoScreenCheck -DryRun -BusyCpuSec 0 -PoolMB -9999 -GuardMin 2 -MaxMin 3（不看屏幕、只写日志不重启）
param([int]$MaxMin = 720, [int]$GuardMin = 10, [double]$BusyCpuSec = 3, [double]$PoolMB = 10, [switch]$NoScreenCheck, [switch]$DryRun, [switch]$NoTrace)
$data = Join-Path $PSScriptRoot 'data'
$log = Join-Path $data 'display-power.log'
function Log($m) {
    if ((Test-Path $log) -and (Get-Item $log).Length -gt 100KB) { Remove-Item $log -Force }
    Add-Content -Path $log -Value ('{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date), $m) -Encoding UTF8
}
function Test-ScreenOff {
    if ($NoScreenCheck) { return $true }
    $e = Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-Power'; Id = 566 } -MaxEvents 1 -ErrorAction SilentlyContinue
    if (-not $e) { return $false }
    foreach ($n in ([xml]$e.ToXml()).Event.EventData.Data) { if ($n.Name -eq 'NextSessionType') { return [int]$n.'#text' -eq 1 } }
    $false
}
if (-not ('ShellWin' -as [type])) {
    Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class ShellWin {
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public static int Pid() { IntPtr h = GetShellWindow(); if (h == IntPtr.Zero) return 0; uint p; GetWindowThreadProcessId(h, out p); return (int)p; }
}
'@
}
$mtx = New-Object Threading.Mutex($false, 'Global\WatchCatScreenOffWatch')
if (-not $mtx.WaitOne(0)) { exit 6 }

$guard = $true
try {
    $st = Get-Content (Join-Path $data 'settings.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($st.PSObject.Properties['explorerGuard'] -and -not $st.explorerGuard) { $guard = $false }
} catch { }

function Get-ExplorerCpu { (Get-Process explorer -ErrorAction SilentlyContinue | Measure-Object CPU -Sum).Sum }
function Get-Paged { (Get-CimInstance Win32_PerfRawData_PerfOS_Memory).PoolPagedBytes / 1MB }
$tp = Join-Path $PSScriptRoot 'Trace-Pool.ps1'
$c0 = Get-ExplorerCpu; $p0 = Get-Paged
$hist = New-Object System.Collections.Generic.List[object]   # 每分钟 {explorer CPU 秒, 分页池涨了多少 MB}
$traced = $NoTrace; $restarts = 0; $pStart = $p0
for ($i = 1; $i -le $MaxMin; $i++) {
    Start-Sleep -Seconds 60
    if (-not (Test-ScreenOff)) { break }
    $c1 = Get-ExplorerCpu; $p1 = Get-Paged
    $hist.Add(@(($c1 - $c0), ($p1 - $p0))); $c0 = $c1; $p0 = $p1
    $n = $hist.Count

    # 1. 第一次连续 2 分钟异常：录一次来源
    if (-not $traced -and $n -ge 2) {
        $a = $hist[$n - 2]; $b = $hist[$n - 1]
        if (($a[0] -ge $BusyCpuSec -or $a[1] -ge 2) -and ($b[0] -ge $BusyCpuSec -or $b[1] -ge 2)) {
            $traced = $true
            $why = '关屏期间：explorer 一分钟用了 {0:N1} 秒 CPU，内核分页池一分钟涨了 {1:N1} MB' -f $b[0], $b[1]
            Log ('息屏看守：发现异常（{0}），录 2 分钟内核内存来源' -f $why)
            if (Test-Path $tp) { & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $tp -Seconds 120 -ScreenOffOnly:(-not $NoScreenCheck) -Reason $why | Out-Null }
            $c0 = Get-ExplorerCpu; $p0 = Get-Paged   # 录制那 2 分钟不算进统计
            continue
        }
    }

    # 2. 兜底：最近 GuardMin 分钟 explorer 每分钟都忙，且分页池合计涨了 PoolMB 以上
    if ($guard -and $restarts -lt 2 -and $n -ge $GuardMin) {
        $win = $hist.GetRange($n - $GuardMin, $GuardMin)
        $busy = @($win | Where-Object { $_[0] -ge $BusyCpuSec }).Count -eq $GuardMin
        $rise = ($win | ForEach-Object { $_[1] } | Measure-Object -Sum).Sum
        if ($busy -and $rise -ge $PoolMB) {
            $shell = [ShellWin]::Pid()
            $msg = '息屏看守：explorer 连续 {0} 分钟在忙，分页池这段时间涨了 {1:N0} MB（现在 {2:N0} MB）' -f $GuardMin, $rise, $p1
            if ($shell -le 0) { Log ($msg + '，但找不到外壳进程，没有重启'); $hist.Clear(); continue }
            if ($DryRun) { Log ($msg + ('，测试模式：本该重启 explorer #{0}' -f $shell)); $hist.Clear(); $restarts++; continue }
            Log ($msg + ('，重启 explorer #{0}' -f $shell))
            Stop-Process -Id $shell -Force -ErrorAction SilentlyContinue
            $back = $false
            for ($k = 0; $k -lt 30; $k++) { Start-Sleep -Seconds 1; if ([ShellWin]::Pid() -gt 0) { $back = $true; break } }
            if (-not $back) { Start-Process explorer.exe; Start-Sleep -Seconds 5; $back = [ShellWin]::Pid() -gt 0 }
            Log ('息屏看守：explorer ' + $(if ($back) { ('已重新启动 #{0}' -f [ShellWin]::Pid()) } else { '没能重新启动，亮屏后请手动运行 explorer.exe' }))
            $restarts++; $hist.Clear(); $c0 = Get-ExplorerCpu; $p0 = Get-Paged
        }
    }
}
$pEnd = Get-Paged
if ($restarts -gt 0 -or $pEnd - $pStart -ge 50) { Log ('息屏看守结束：这次关屏分页池 {0:N0} → {1:N0} MB，重启 explorer {2} 次' -f $pStart, $pEnd, $restarts) }
