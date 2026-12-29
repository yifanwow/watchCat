# Build the download files for GitHub Releases:
#   release\WatchCat-Setup-v<version>.exe  installer (the package below embedded; installs per user, no admin, uninstalls from Windows Settings)
#   release\WatchCat-v<version>.zip        the same files as a plain zip, for people who'd rather unzip it themselves
# Contains the exe and the scripts it needs, nothing personal (no data\, logs, your rules, notes, avatar or profile).
#   .\Build-Release.ps1 -Version 1.2.0
param([string]$Version = '1.2.0')
$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot

# Fresh exe (Build-Exe.ps1 closes a running WatchDog first and reopens it afterwards)
& (Join-Path $dir 'Build-Exe.ps1')
if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne $null) { throw 'Build-Exe.ps1 failed' }

$name = "WatchCat-v$Version"
$out = Join-Path $dir 'release'
$stage = Join-Path $out $name
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage | Out-Null

# Only these files go into the package (an allow-list, so personal files can never slip in)
$files = 'WatchDog.exe', 'MemWatchdog.ps1', 'Install-Watchdog.ps1', 'Fix-NvTopps.ps1', 'Restart-ServiceHard.ps1', 'Capture-Handles.ps1', 'HandleProbe.cs', 'Analyze-Leak.ps1', 'LeakProbe.cs', 'Restart-Aura.ps1', 'Restart-GHub.ps1', 'Restart-SteamWeb.ps1', 'Restart-Group.ps1', 'Screen-State.ps1', 'Watch-ScreenOff.ps1', 'Run-Queued.ps1', 'Display-Power.ps1', 'Trace-Handles.ps1', 'EtwHandles.cs', 'WatchCatHandles.wprp', 'Trace-Pool.ps1', 'EtwPool.cs', 'WatchCatPool.wprp',
         'rules.json', 'rules.local.example.json', 'README.md', 'CHANGELOG.md'
foreach ($f in $files) { Copy-Item (Join-Path $dir $f) $stage }
# extras: only the files tracked in git (local experiments in extras\ never go in)
New-Item -ItemType Directory -Path (Join-Path $stage 'extras') | Out-Null
foreach ($f in @(git -C $dir ls-files extras)) { Copy-Item (Join-Path $dir $f) (Join-Path $stage 'extras') }
# Mascot (desk pet): only parts.json and the layer PNGs the app loads, not the big source SVGs
$pet = Join-Path $stage 'assets\mascot'
New-Item -ItemType Directory -Path (Join-Path $pet 'parts') -Force | Out-Null
Copy-Item (Join-Path $dir 'assets\mascot\parts.json') $pet
Copy-Item (Join-Path $dir 'assets\mascot\parts\*.png') (Join-Path $pet 'parts')
# Sequence-frame animations (idle, and later wave / talk / worried ...): every sub folder of assets\mascot that holds frames
foreach ($clip in 'idle', 'wave', 'talk', 'worried', 'happy') {
    $src = Join-Path $dir "assets\mascot\$clip"
    if (Test-Path $src) { New-Item -ItemType Directory -Path (Join-Path $pet $clip) -Force | Out-Null; Copy-Item (Join-Path $src '*.png') (Join-Path $pet $clip) }
}

@"
WatchCat v$Version  —  Windows 内存泄漏"体检 + 修复"工具
https://watchcat.yifanovo.com

推荐直接用安装程序 WatchCat-Setup-v$Version.exe（装在用户目录，不需要管理员，卸载在"设置 → 应用"里）。
用这个压缩包的话：
1. 把整个文件夹解压到一个固定的位置（比如 D:\Tools\WatchCat），以后不要再挪：
   后台检查任务会记住这个位置。
2. 双击 WatchDog.exe 打开 WatchCat。
   第一次打开时 Windows 可能提示"已保护你的电脑"（因为这个程序没有付费签名）：
   点"更多信息" → "仍要运行"。
3. 在"设置"里打开"后台看门猫"，确认一次管理员权限：之后每 10 分钟在后台检查一次。
4. 点关闭只是缩到托盘，在后台继续记录。要退出：右键托盘图标 → 退出。

需要 Windows 10 / 11（自带 .NET Framework 4.8 和 PowerShell，不用另外安装任何东西）。
所有记录都只存在这个文件夹的 data\ 里，不会上传。
详细说明见 README.md。
"@ | Set-Content (Join-Path $stage '先看我.txt') -Encoding UTF8

$zip = Join-Path $out "$name.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $stage -DestinationPath $zip
Write-Host "Package: $zip ($([math]::Round((Get-Item $zip).Length / 1KB)) KB)"
Get-ChildItem $stage -Recurse -File | ForEach-Object { Write-Host ('  ' + $_.FullName.Substring($stage.Length + 1)) }

# ---- Optional module "磁盘专家": its own small download, never inside the main package. Unzip into the WatchCat folder ----
& (Join-Path $dir 'addons\DiskExpert\Build.ps1')
$modStage = Join-Path $out 'module'
if (Test-Path $modStage) { Remove-Item $modStage -Recurse -Force }
New-Item -ItemType Directory -Path (Join-Path $modStage 'addons\DiskExpert') -Force | Out-Null
Copy-Item (Join-Path $dir 'addons\DiskExpert\DiskExpert.exe') (Join-Path $modStage 'addons\DiskExpert')
$modZip = Join-Path $out "WatchCat-DiskExpert-v$Version.zip"
if (Test-Path $modZip) { Remove-Item $modZip -Force }
Compress-Archive -Path (Join-Path $modStage 'addons') -DestinationPath $modZip
Remove-Item $modStage -Recurse -Force
Write-Host "Module: $modZip ($([math]::Round((Get-Item $modZip).Length / 1KB)) KB)"

# ---- Installer: setup\Setup.cs with the staged files embedded as payload.zip ----
Add-Type -AssemblyName System.IO.Compression.FileSystem
$payload = Join-Path $out 'payload.zip'
if (Test-Path $payload) { Remove-Item $payload -Force }
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $payload)   # entries relative to the install folder, forward slashes
$manifest = Join-Path $env:TEMP 'WatchCatSetup.manifest'
@'
<?xml version="1.0" encoding="utf-8"?>
<assembly manifestVersion="1.0" xmlns="urn:schemas-microsoft-com:asm.v1">
  <assemblyIdentity version="1.0.0.0" name="WatchCatSetup"/>
  <trustInfo xmlns="urn:schemas-microsoft-com:asm.v2"><security><requestedPrivileges xmlns="urn:schemas-microsoft-com:asm.v3">
    <requestedExecutionLevel level="asInvoker" uiAccess="false"/>
  </requestedPrivileges></security></trustInfo>
  <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1"><application>
    <supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}"/>
  </application></compatibility>
  <application xmlns="urn:schemas-microsoft-com:asm.v3"><windowsSettings>
    <dpiAware xmlns="http://schemas.microsoft.com/SMI/2005/WindowsSettings">true</dpiAware>
  </windowsSettings></application>
</assembly>
'@ | Set-Content $manifest -Encoding UTF8
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
$setup = Join-Path $out "WatchCat-Setup-v$Version.exe"
& $csc /nologo /target:winexe /optimize+ /codepage:65001 "/out:$setup" "/win32icon:$(Join-Path $dir 'WatchDog.ico')" "/win32manifest:$manifest" "/resource:$payload,payload.zip" /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll (Join-Path $dir 'setup\Setup.cs')
if ($LASTEXITCODE -ne 0) { throw 'Setup build failed' }
Remove-Item $payload -Force
Write-Host "Installer: $setup ($([math]::Round((Get-Item $setup).Length / 1KB)) KB)"
