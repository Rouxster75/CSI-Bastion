# Installs CSI BastionBrowser for the current user (no admin rights needed) and creates shortcuts.
#   powershell -ExecutionPolicy Bypass -File install.ps1            install / update
#   powershell -ExecutionPolicy Bypass -File install.ps1 -Uninstall  remove app and shortcuts (keeps your settings)
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$name    = 'CSI BastionBrowser'
$exe     = 'CSI-BastionBrowser.exe'
$target  = Join-Path $env:LOCALAPPDATA 'Programs\CSI-BastionBrowser'
$desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) "$name.lnk"
$start   = Join-Path ([Environment]::GetFolderPath('Programs')) "$name.lnk"
# Earlier releases: "Bastion Secure Browser" (1.0) and "CSI Bastion" (1.1 - 2.0). They are cleaned up on install and uninstall.
$desk = [Environment]::GetFolderPath('Desktop'); $menu = [Environment]::GetFolderPath('Programs')
$oldTargets = @((Join-Path $env:LOCALAPPDATA 'Programs\BastionSecureBrowser'), (Join-Path $env:LOCALAPPDATA 'Programs\CSI-Bastion'))
$oldLinks   = @('Bastion Secure Browser', 'CSI Bastion') | ForEach-Object { (Join-Path $desk "$_.lnk"), (Join-Path $menu "$_.lnk") }

Get-Process 'CSI-BastionBrowser', 'CSI-Bastion', 'Bastion' -ErrorAction SilentlyContinue |
    Where-Object { $p = $_.Path; $p -and (($p -like "$target\*") -or ($oldTargets | Where-Object { $p -like "$_\*" })) } | ForEach-Object {
    Write-Host "Closing running $($_.ProcessName)..."; $_.CloseMainWindow() | Out-Null; if (-not $_.WaitForExit(8000)) { $_.Kill() }
}
Remove-Item $oldLinks -ErrorAction SilentlyContinue
foreach ($o in $oldTargets) { if (Test-Path $o) { Remove-Item $o -Recurse -Force; Write-Host "Removed the previous version ($o)." } }
if ($Uninstall) {
    Remove-Item $desktop, $start -ErrorAction SilentlyContinue
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
    Write-Host "$name removed. Your settings remain in $env:LOCALAPPDATA\BastionBrowser" -ForegroundColor Green
    return
}

# Use the files next to this script: a portable package folder, or the source tree's bin folder.
$src = $PSScriptRoot
if (-not (Test-Path (Join-Path $src $exe))) { $src = Join-Path $PSScriptRoot 'bin' }
foreach ($f in $exe, 'Microsoft.Web.WebView2.Core.dll', 'WebView2Loader.dll') {
    if (-not (Test-Path (Join-Path $src $f))) { throw "Missing $f in $src - run build.ps1 first." }
}

New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item (Join-Path $src $exe), (Join-Path $src '*.dll') $target -Force
if (Test-Path (Join-Path $src "$exe.config")) { Copy-Item (Join-Path $src "$exe.config") $target -Force }   # per-monitor DPI support
# Bundled uBlock Origin Lite (advanced ad blocking); replaced as a whole so an update never mixes versions.
$ext = Join-Path $src 'extensions'
if (Test-Path $ext) {
    if (Test-Path (Join-Path $target 'extensions')) { Remove-Item (Join-Path $target 'extensions') -Recurse -Force }
    Copy-Item $ext $target -Recurse -Force
} else { Write-Warning "extensions folder not found - advanced ad blocking will be unavailable." }
foreach ($doc in 'README.md', 'CHANGELOG.md', 'THIRD-PARTY-NOTICES.md', 'update-source.txt') {
    foreach ($dir in $src, $PSScriptRoot) { if (Test-Path (Join-Path $dir $doc)) { Copy-Item (Join-Path $dir $doc) $target -Force; break } }
}

$shell = New-Object -ComObject WScript.Shell
foreach ($lnk in $desktop, $start) {
    $s = $shell.CreateShortcut($lnk)
    $s.TargetPath = Join-Path $target $exe
    $s.WorkingDirectory = $target
    $s.IconLocation = (Join-Path $target $exe) + ',0'
    $s.Description = 'CSI BastionBrowser - secure, self-healing web browser'
    $s.Save()
}

# WebView2 runtime is built into Windows 11; warn if it's missing (e.g. some Windows 10 PCs).
$wv = 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
if (-not (Test-Path $wv) -and -not (Test-Path 'HKCU:\Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}')) {
    Write-Warning "Microsoft Edge WebView2 Runtime not found. Install it from https://developer.microsoft.com/microsoft-edge/webview2/"
}
Write-Host "$name installed to $target" -ForegroundColor Green
Write-Host "Shortcuts created on the Desktop and in the Start menu."
