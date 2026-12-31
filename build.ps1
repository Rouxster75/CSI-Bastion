# Builds CSI Bastion with the C# compiler that ships with Windows (.NET Framework 4.8).
# No SDK, Node or Visual Studio required. Output: .\bin\CSI-Bastion.exe
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found at $csc" }
$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null
Copy-Item (Join-Path $root 'lib\Microsoft.Web.WebView2.Core.dll'), (Join-Path $root 'lib\WebView2Loader.dll') $bin -Force

$sources = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }
$refs = @('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Web.Extensions.dll','System.Security.dll',
          (Join-Path $root 'lib\Microsoft.Web.WebView2.Core.dll'))
$cscArgs = @('/nologo','/target:winexe','/platform:x64','/optimize+','/nowarn:1998,4014',
             "/out:$(Join-Path $bin 'CSI-Bastion.exe')") + ($refs | ForEach-Object { "/reference:$_" }) + $sources
$icon = Join-Path $root 'assets\csi-bastion.ico'
if (Test-Path $icon) { $cscArgs += "/win32icon:$icon" }

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed." }
Write-Host "Built $(Join-Path $bin 'CSI-Bastion.exe')" -ForegroundColor Green
