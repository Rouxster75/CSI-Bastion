# Downloads uBlock Origin Lite (MV3, GPL-3.0, https://github.com/uBlockOrigin/uBOL-home) for CSI BastionBrowser's
# advanced ad blocking, verifies its SHA-256 against the pinned value and unpacks it to vendor\ubol.
# build.ps1 runs this automatically when vendor\ubol is missing. To move to a newer release, update both values below
# from the release page (GitHub shows the sha256 digest of every asset).
param([switch]$Force)
$ErrorActionPreference = 'Stop'
$Version = '2026.1228.1533'
$Sha256  = 'df2da56b58a3322df722771caad81fdf334a482f44254f9f010956d978a7daf0'

$root   = Split-Path $PSScriptRoot -Parent
$dest   = Join-Path $root 'vendor\ubol'
$marker = Join-Path $dest '.csi-version'
if (-not $Force -and (Test-Path $marker) -and ((Get-Content $marker -Raw).Trim() -eq $Version)) { Write-Host "uBlock Origin Lite $Version already present."; return }

$url = "https://github.com/uBlockOrigin/uBOL-home/releases/download/$Version/uBOLite_$Version.chromium.zip"
$tmpDir = Join-Path ([IO.Path]::GetTempPath()) ("csi-ubol-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $tmpDir | Out-Null
try {
    $zip = Join-Path $tmpDir 'ubol.zip'
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 -bor [Net.SecurityProtocolType]12288
    Write-Host "Downloading uBlock Origin Lite $Version..."
    Invoke-WebRequest -UseBasicParsing $url -OutFile $zip
    $actual = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $Sha256) { throw "SHA-256 mismatch for uBlock Origin Lite: expected $Sha256, got $actual. Not installed." }
    $unpack = Join-Path $tmpDir 'x'
    Expand-Archive $zip $unpack
    if (-not (Test-Path (Join-Path $unpack 'manifest.json'))) { throw "The download doesn't look like an extension (no manifest.json)." }
    if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
    New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
    Move-Item $unpack $dest
    Set-Content $marker $Version -Encoding ascii
    Write-Host "uBlock Origin Lite $Version verified and unpacked to $dest" -ForegroundColor Green
}
finally { Remove-Item $tmpDir -Recurse -Force -ErrorAction SilentlyContinue }
