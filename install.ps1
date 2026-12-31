# Installs Bastion Secure Browser for the current user (no admin rights needed) and creates shortcuts.
#   powershell -ExecutionPolicy Bypass -File install.ps1            install / update
#   powershell -ExecutionPolicy Bypass -File install.ps1 -Uninstall  remove app and shortcuts (keeps your settings)
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$name    = 'Bastion Secure Browser'
$target  = Join-Path $env:LOCALAPPDATA 'Programs\BastionSecureBrowser'
$desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) "$name.lnk"
$start   = Join-Path ([Environment]::GetFolderPath('Programs')) "$name.lnk"

Get-Process Bastion -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$target*" } | ForEach-Object {
    Write-Host "Closing running Bastion..."; $_.CloseMainWindow() | Out-Null; if (-not $_.WaitForExit(8000)) { $_.Kill() }
}

if ($Uninstall) {
    Remove-Item $desktop, $start -ErrorAction SilentlyContinue
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
    Write-Host "$name removed. Your settings remain in $env:LOCALAPPDATA\BastionBrowser" -ForegroundColor Green
    return
}

# Use the files next to this script: a portable package folder, or the source tree's bin folder.
$src = $PSScriptRoot
if (-not (Test-Path (Join-Path $src 'Bastion.exe'))) { $src = Join-Path $PSScriptRoot 'bin' }
foreach ($f in 'Bastion.exe', 'Microsoft.Web.WebView2.Core.dll', 'WebView2Loader.dll') {
    if (-not (Test-Path (Join-Path $src $f))) { throw "Missing $f in $src - run build.ps1 first." }
}

New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item (Join-Path $src '*.exe'), (Join-Path $src '*.dll') $target -Force
if (Test-Path (Join-Path $PSScriptRoot 'README.md')) { Copy-Item (Join-Path $PSScriptRoot 'README.md') $target -Force }

$shell = New-Object -ComObject WScript.Shell
foreach ($lnk in $desktop, $start) {
    $s = $shell.CreateShortcut($lnk)
    $s.TargetPath = Join-Path $target 'Bastion.exe'
    $s.WorkingDirectory = $target
    $s.IconLocation = (Join-Path $target 'Bastion.exe') + ',0'
    $s.Description = 'Secure, self-healing web browser'
    $s.Save()
}

# WebView2 runtime is built into Windows 11; warn if it's missing (e.g. some Windows 10 PCs).
$wv = 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
if (-not (Test-Path $wv) -and -not (Test-Path 'HKCU:\Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}')) {
    Write-Warning "Microsoft Edge WebView2 Runtime not found. Install it from https://developer.microsoft.com/microsoft-edge/webview2/"
}
Write-Host "$name installed to $target" -ForegroundColor Green
Write-Host "Shortcuts created on the Desktop and in the Start menu."
