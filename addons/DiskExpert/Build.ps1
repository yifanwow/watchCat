# Build the optional "磁盘专家" module: addons\DiskExpert\DiskExpert.exe (separate from WatchDog.exe, loaded only when switched on in settings).
# Uses the C# compiler that ships with Windows, like Build-Exe.ps1.
$here = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { Write-Host 'csc.exe (.NET Framework 4, 64-bit) not found'; exit 1 }
$exe = Join-Path $here 'DiskExpert.exe'
if (Test-Path $exe) { Start-Process $exe -ArgumentList '--stop' -Wait }   # it saves its data and exits; WatchCat starts it again within a minute
$ico = Join-Path $here '..\..\WatchDog.ico'
$icoArg = @(); if (Test-Path $ico) { $icoArg = @("/win32icon:$ico") }
& $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 $icoArg "/out:$exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Core.dll (Get-ChildItem (Join-Path $here 'src') -Filter *.cs | ForEach-Object FullName)
if ($LASTEXITCODE -ne 0) { Write-Host 'Build failed'; exit 1 }
Write-Host "Built: $exe ($([math]::Round((Get-Item $exe).Length / 1KB)) KB)"
