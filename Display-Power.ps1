# 屏幕关闭时暂停 NVIDIA 的两个后台服务，屏幕点亮后恢复：
#   NvContainerLocalSystem          NVIDIA App 后台
#   NVDisplay.ContainerLocalSystem  NVIDIA 显示容器（控制面板、颜色设置等；画面本身由显卡驱动负责，停掉它屏幕照常）
# 原因：屏幕关着、电脑开着时，驱动的显示组件（nvxdapix.dll，两个服务里都有）不停开线程查显示配置：
#   线程打开的桌面句柄（\Default）不关，显示容器关屏一晚能漏上万个句柄；
#   还在显卡内核 / 图形子系统里留下数据（分页池 Gpbm / VdPN），关屏一晚能涨 2–3 GB，重启服务也收不回，只能重启电脑。
# 由计划任务 'WatchCatDisplay' 在 Kernel-Power 566（显示会话切换）时运行，需要管理员。
# 只看最新一条 566：NextSessionType=1 是屏幕关闭，=0 是屏幕点亮。每个服务只恢复自己暂停的那次（data\*-paused.flag）。
# 设置里关掉（settings.json 的 nvPauseScreenOff=false）后：不再暂停，已经暂停的照样恢复。
# 日志：data\display-power.log
param([string]$Test)   # -Test off / on：不看事件，直接按关屏 / 亮屏处理（测试用）

# 关屏按这个顺序停，亮屏倒过来启动（先显示容器，再 NVIDIA App）
$svcs = @(
    @{ Name = 'NvContainerLocalSystem'; Flag = 'nvapp-paused.flag'; Label = 'NVIDIA App 后台' },
    @{ Name = 'NVDisplay.ContainerLocalSystem'; Flag = 'nvdisplay-paused.flag'; Label = 'NVIDIA 显示容器' }
)
$data = Join-Path $PSScriptRoot 'data'
$log = Join-Path $data 'display-power.log'
function Log($m) {
    if ((Test-Path $log) -and (Get-Item $log).Length -gt 100KB) { Remove-Item $log -Force }
    Add-Content -Path $log -Value ('{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date), $m) -Encoding UTF8
}
function Status($n) { $x = Get-Service $n -ErrorAction SilentlyContinue; if ($x) { [string]$x.Status } else { '' } }
# 等服务到某个状态，最多 $sec 秒（服务卡住时不让这个脚本一直挂着）
function WaitFor($n, $want, $sec) { for ($i = 0; $i -lt $sec; $i++) { if ((Status $n) -eq $want) { return $true }; Start-Sleep -Seconds 1 }; (Status $n) -eq $want }

# 标记早于这次开机：重启电脑时服务已经按"自动"重新启动了，旧标记作废（否则下次亮屏会多记一条"已恢复"）
try {
    $boot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime
    foreach ($v in $svcs) {
        $flag = Join-Path $data $v.Flag
        if ((Test-Path $flag) -and (Get-Item $flag).LastWriteTime -lt $boot) { Remove-Item $flag -Force; Log ('开机后清掉了重启前留下的暂停标记（{0}）' -f $v.Label) }
    }
} catch { }

if ($Test) { $next = if ($Test -eq 'off') { 1 } else { 0 } }
else {
    $e = Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-Power'; Id = 566 } -MaxEvents 1 -ErrorAction SilentlyContinue
    if (-not $e) { exit }
    $d = @{}; foreach ($n in ([xml]$e.ToXml()).Event.EventData.Data) { $d[$n.Name] = $n.'#text' }
    $next = [int]$d['NextSessionType']
}

$on = $true
try {
    $st = Get-Content (Join-Path $data 'settings.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($st.PSObject.Properties['nvPauseScreenOff'] -and -not $st.nvPauseScreenOff) { $on = $false }
} catch { }

if ($next -eq 1) {
    if (-not $on) { exit }
    $done = @(); $fail = @()
    foreach ($v in $svcs) {
        if ((Status $v.Name) -ne 'Running') { continue }   # 没装或本来就没在运行：不动，也不记标记（亮屏时就不会去启动它）
        & sc.exe stop $v.Name | Out-Null
        if (WaitFor $v.Name 'Stopped' 20) { Set-Content (Join-Path $data $v.Flag) (Get-Date -Format s); $done += $v.Label }
        else { $fail += $v.Label }
    }
    if ($done) { Log ('屏幕关闭：已暂停 ' + ($done -join '、')) }
    if ($fail) { Log ('屏幕关闭：没能停下 ' + ($fail -join '、')) }
    # 内核内存来源：关屏 5 分钟后屏幕还关着，就录 2 分钟内核池（Trace-Pool.ps1），找出关屏时内核分页池在涨的源头。
    # 每天最多录一次：真正开录时 Trace-Pool.ps1 才写标记（5 分钟内又亮屏的不算）
    $mark = Join-Path $data 'incidents\.trace-kernel-pool'
    $tp = Join-Path $PSScriptRoot 'Trace-Pool.ps1'
    if ((Test-Path $tp) -and (-not (Test-Path $mark) -or (Get-Item $mark).LastWriteTime -lt (Get-Date).AddHours(-20))) {
        Start-Process powershell.exe -WindowStyle Hidden -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -File "{0}" -Delay 120 -WaitBusyMin 360 -Seconds 120 -ScreenOffOnly' -f $tp)
        Log '屏幕关闭：开始盯 explorer / 内核分页池，一出现异常就自动记录来源'
    }
} elseif ($next -eq 0) {
    $done = @(); $fail = @()
    for ($i = $svcs.Count - 1; $i -ge 0; $i--) {
        $v = $svcs[$i]; $flag = Join-Path $data $v.Flag
        if (-not (Test-Path $flag)) { continue }
        Remove-Item $flag -Force
        if ((Status $v.Name) -ne 'Running') { Start-Service $v.Name -ErrorAction SilentlyContinue }
        if (WaitFor $v.Name 'Running' 20) { $done += $v.Label } else { $fail += $v.Label }
    }
    if ($done) { Log ('屏幕点亮：已恢复 ' + ($done -join '、')) }
    if ($fail) { Log ('屏幕点亮：没能启动 ' + ($fail -join '、')) }
}
