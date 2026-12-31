# Builds CSI BastionBrowser with the C# compiler that ships with Windows (.NET Framework 4.8).
# No SDK, Node or Visual Studio required. Output: .\bin\CSI-BastionBrowser.exe
#
# Versioning (MAJOR.MINOR.PATCH, kept in the VERSION file):
#   .\build.ps1                    build the current version
#   .\build.ps1 -Bump major        big new features or changed defaults   2.3.1 -> 3.0.0
#   .\build.ps1 -Bump minor        new features / improvements             2.3.1 -> 2.4.0
#   .\build.ps1 -Bump patch        fixes only                              2.3.1 -> 2.3.2
#   .\build.ps1 -Package           also create dist\CSI-BastionBrowser-<version>-win-x64.zip
# -Bump also adds a section for the new version at the top of CHANGELOG.md for you to fill in.
# -Bump major / minor also creates the package: every release zip is a signed offline update (Menu > Install update
# from file), so a new zip appears in dist\ with every new version.
#
# Update signing: the first build creates an RSA-3072 key pair. The private key is stored DPAPI-encrypted for your
# Windows account in %APPDATA%\CSI-BastionBrowser-build\ and never leaves this PC; the public key is written to
# assets\update-signing-key.public.xml and compiled into the program, which uses it to verify release packages.
param([ValidateSet('major', 'minor', 'patch')][string]$Bump, [switch]$Package)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$utf8 = New-Object System.Text.UTF8Encoding($false)

# ---- version
$versionFile = Join-Path $root 'VERSION'
$version = [Version]((Get-Content $versionFile -Raw).Trim())
if ($Bump) {
    $version = switch ($Bump) {
        'major' { [Version]::new($version.Major + 1, 0, 0) }
        'minor' { [Version]::new($version.Major, $version.Minor + 1, 0) }
        'patch' { [Version]::new($version.Major, $version.Minor, $version.Build + 1) }
    }
    [IO.File]::WriteAllText($versionFile, "$version`n", $utf8)
    $log = Join-Path $root 'CHANGELOG.md'
    if (Test-Path $log) {
        $text = [IO.File]::ReadAllText($log)
        $i = $text.IndexOf("`n## ")
        $entry = "`n## $version - $(Get-Date -Format 'yyyy-MM-dd') ($Bump update)`n`n- (describe the changes)`n"
        if ($i -ge 0) { $text = $text.Insert($i, $entry) } else { $text += $entry }
        [IO.File]::WriteAllText($log, $text, $utf8)
    }
    Write-Host "Version bumped ($Bump) to $version" -ForegroundColor Cyan
}
$v = "$($version.Major).$($version.Minor).$($version.Build)"
if ($Bump -eq 'major' -or $Bump -eq 'minor') { $Package = $true }

# ---- update signing key
Add-Type -AssemblyName System.Security, System.Core
$keyDir  = Join-Path $env:APPDATA 'CSI-BastionBrowser-build'
$keyFile = Join-Path $keyDir 'update-signing-key.dpapi'
$pubFile = Join-Path $root 'assets\update-signing-key.public.xml'
$keyEntropy = [Text.Encoding]::UTF8.GetBytes('CSI-BastionBrowser.UpdateSigning.v1')
$signer = $null
if (Test-Path $keyFile) {
    $xml = [Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyFile), $keyEntropy, 'CurrentUser'))
    $signer = New-Object System.Security.Cryptography.RSACng; $signer.FromXmlString($xml)
    $pub = $signer.ToXmlString($false)
    if (-not (Test-Path $pubFile) -or ([IO.File]::ReadAllText($pubFile).Trim() -ne $pub)) {
        if (Test-Path $pubFile) { throw "assets\update-signing-key.public.xml doesn't match your private signing key in $keyFile. Restore the matching key, or delete the public key file to start a new key pair (copies with the old key then accept your packages only through GitHub updates)." }
        [IO.File]::WriteAllText($pubFile, $pub, $utf8)
    }
} elseif (Test-Path $pubFile) {
    Write-Warning "No private update-signing key on this PC ($keyFile). Packages will be built WITHOUT a signature; installed copies accept them only after a checksum warning. Restore the key file to sign."
} else {
    New-Item -ItemType Directory -Force $keyDir | Out-Null
    $signer = New-Object System.Security.Cryptography.RSACng 3072
    $protected = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($signer.ToXmlString($true)), $keyEntropy, 'CurrentUser')
    [IO.File]::WriteAllBytes($keyFile, $protected)
    [IO.File]::WriteAllText($pubFile, $signer.ToXmlString($false), $utf8)
    Write-Host "Created a new update-signing key pair. Private key (DPAPI-encrypted, keep a backup): $keyFile" -ForegroundColor Yellow
}
$pubXml = if (Test-Path $pubFile) { [IO.File]::ReadAllText($pubFile).Trim() } else { '' }

# ---- compile
$csc  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found at $csc" }
$bin = Join-Path $root 'bin'
$obj = Join-Path $root 'obj'
New-Item -ItemType Directory -Force $bin, $obj | Out-Null
Copy-Item (Join-Path $root 'lib\Microsoft.Web.WebView2.Core.dll'), (Join-Path $root 'lib\WebView2Loader.dll') $bin -Force

$versionInfo = Join-Path $obj 'VersionInfo.g.cs'
[IO.File]::WriteAllText($versionInfo, @"
// Generated by build.ps1 from the VERSION file - do not edit.
[assembly: System.Reflection.AssemblyVersion("$v.0")]
[assembly: System.Reflection.AssemblyFileVersion("$v.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("$v")]
// Targets .NET Framework 4.8, so the runtime turns on current behaviour (per-monitor DPI scaling, accessibility fixes).
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
"@, $utf8)

$keyInfo = Join-Path $obj 'UpdateKey.g.cs'
[IO.File]::WriteAllText($keyInfo, @"
// Generated by build.ps1 from assets\update-signing-key.public.xml - do not edit.
namespace BastionBrowser { public static partial class UpdateSigning { public const string PublicKeyXml = @"$($pubXml.Replace('"', '""'))"; } }
"@, $utf8)

# Start-page logo (made from assets\logo-source.png by tools\make-icon.ps1), embedded so pages need no files on disk.
$logoInfo = Join-Path $obj 'Logo.g.cs'
$logoPng = Join-Path $root 'assets\logo-256.png'
$logoB64 = if (Test-Path $logoPng) { [Convert]::ToBase64String([IO.File]::ReadAllBytes($logoPng)) } else { '' }
[IO.File]::WriteAllText($logoInfo, @"
// Generated by build.ps1 from assets\logo-256.png - do not edit.
namespace BastionBrowser { public static partial class Pages { public const string LogoPngBase64 = "$logoB64"; } }
"@, $utf8)

$sources = @(Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }) + $versionInfo + $keyInfo + $logoInfo
$refs = @('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Web.Extensions.dll','System.Security.dll','System.IO.Compression.dll','System.IO.Compression.FileSystem.dll',
          (Join-Path $root 'lib\Microsoft.Web.WebView2.Core.dll'))
$cscArgs = @('/nologo','/target:winexe','/platform:x64','/optimize+','/nowarn:1998,4014',
             "/out:$(Join-Path $bin 'CSI-BastionBrowser.exe')") + ($refs | ForEach-Object { "/reference:$_" }) + $sources
$icon = Join-Path $root 'assets\csi-bastionbrowser.ico'
if (Test-Path $icon) { $cscArgs += "/win32icon:$icon" }
# Per-monitor DPI awareness (sharp text and correct sizes on every screen), Windows 10/11 compatibility.
$cscArgs += "/win32manifest:$(Join-Path $root 'assets\app.manifest')"

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

# ---- advanced ad blocking extension (downloaded and SHA-256 verified on first build)
$ubol = Join-Path $root 'vendor\ubol'
if (-not (Test-Path (Join-Path $ubol 'manifest.json'))) { & (Join-Path $root 'tools\get-ubol.ps1') }
$ext = Join-Path $bin 'extensions\ubol'
if (Test-Path $ext) { Remove-Item $ext -Recurse -Force }
New-Item -ItemType Directory -Force (Split-Path $ext) | Out-Null
Copy-Item $ubol $ext -Recurse
Copy-Item (Join-Path $root 'CHANGELOG.md') $bin -Force
Copy-Item (Join-Path $root 'assets\app.config') (Join-Path $bin 'CSI-BastionBrowser.exe.config') -Force
if (Test-Path (Join-Path $root 'update-source.txt')) { Copy-Item (Join-Path $root 'update-source.txt') $bin -Force }
Write-Host "Built $(Join-Path $bin 'CSI-BastionBrowser.exe') - version $v" -ForegroundColor Green

# ---- package
if ($Package) {
    # Assembled in obj\ (never in dist\, where an unpacked copy may be running); dist\ gets the release zip.
    $dist = Join-Path $obj "package\CSI-BastionBrowser-$v"
    New-Item -ItemType Directory -Force (Join-Path $root 'dist') | Out-Null
    $zip  = Join-Path $root "dist\CSI-BastionBrowser-$v-win-x64.zip"
    if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
    New-Item -ItemType Directory -Force $dist | Out-Null
    Copy-Item (Join-Path $bin 'CSI-BastionBrowser.exe'), (Join-Path $bin 'CSI-BastionBrowser.exe.config'), (Join-Path $bin '*.dll'), (Join-Path $bin 'extensions') $dist -Recurse
    Copy-Item (Join-Path $root 'README.md'), (Join-Path $root 'CHANGELOG.md'), (Join-Path $root 'install.ps1'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $dist
    Copy-Item (Join-Path $root 'lib\WebView2-LICENSE.txt'), (Join-Path $root 'lib\WebView2-NOTICE.txt') $dist
    # Update source for the built-in updater (owner/repository); kept out of the source repository.
    if (Test-Path (Join-Path $root 'update-source.txt')) { Copy-Item (Join-Path $root 'update-source.txt') $dist }
    # Publisher signature: SHA-256 of every file, signed with the private key (checked by the updater before installing).
    if ($signer) {
        $base0 = (Resolve-Path $dist).Path.TrimEnd('\') + '\'
        $files = [ordered]@{}
        foreach ($f in Get-ChildItem $dist -Recurse -File | Sort-Object FullName) { $files[$f.FullName.Substring($base0.Length).Replace('\', '/')] = (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
        $manifest = [ordered]@{ format = 'csi-bastionbrowser-package/1'; product = 'CSI BastionBrowser'; version = $v; created = (Get-Date).ToUniversalTime().ToString('s') + 'Z'; files = $files }
        $mBytes = $utf8.GetBytes(($manifest | ConvertTo-Json -Depth 4 -Compress))
        [IO.File]::WriteAllBytes((Join-Path $dist 'update-manifest.json'), $mBytes)
        $sig = $signer.SignData($mBytes, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pss)
        [IO.File]::WriteAllText((Join-Path $dist 'update-manifest.sig'), [Convert]::ToBase64String($sig), $utf8)
    }
    if (Test-Path $zip) { Remove-Item $zip }
    # Standard zip entry names (forward slashes). Compress-Archive in Windows PowerShell 5.1 writes backslashes.
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $za = [System.IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        $base = (Resolve-Path $dist).Path.TrimEnd('\') + '\'
        foreach ($f in Get-ChildItem $dist -Recurse -File) {
            $entry = $f.FullName.Substring($base.Length).Replace('\', '/')
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($za, $f.FullName, $entry, 'Optimal')
        }
    } finally { $za.Dispose() }
    $zipHash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$zip.sha256", "$zipHash  $(Split-Path $zip -Leaf)`n", $utf8)
    Write-Host "Packaged $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB) - $(if ($signer) { 'signed' } else { 'NOT signed' }) - SHA-256 $zipHash" -ForegroundColor Green
}
