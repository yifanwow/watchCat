# 屏幕现在是不是关着。两个来源，谁新听谁的：
#   data\display-state.txt        WatchCat 窗口直接听系统通知写的（off / on）
#   系统日志 Kernel-Power 566      NextSessionType=1 关屏，0 亮屏。Windows 有时会漏记
# 返回 $true 关着 / $false 亮着 / $null 不知道。由 Display-Power.ps1、Watch-ScreenOff.ps1、Trace-Pool.ps1 引用
function Get-ScreenOff {
    $off = $null; $when = [datetime]::MinValue
    $e = Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-Power'; Id = 566 } -MaxEvents 1 -ErrorAction SilentlyContinue
    if ($e) { foreach ($n in ([xml]$e.ToXml()).Event.EventData.Data) { if ($n.Name -eq 'NextSessionType') { $off = [int]$n.'#text' -eq 1; $when = $e.TimeCreated } } }
    $f = Join-Path $PSScriptRoot 'data\display-state.txt'
    if ((Test-Path $f) -and (Get-Item $f).LastWriteTime -ge $when) {
        $s = "$(Get-Content $f -TotalCount 1 -ErrorAction SilentlyContinue)".Trim()
        if ($s -eq 'off') { $off = $true } elseif ($s -eq 'on') { $off = $false }
    }
    $off
}
function Test-ScreenOff { [bool](Get-ScreenOff) }
