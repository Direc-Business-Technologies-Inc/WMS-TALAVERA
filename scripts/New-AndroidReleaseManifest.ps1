[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ApkPath,
    [Parameter(Mandatory = $true)][uri]$ApkUrl,
    [Parameter(Mandatory = $true)][string]$ReleaseNotes,
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [Parameter(Mandatory = $true)][string]$AaptPath
)
$ErrorActionPreference = 'Stop'
if ($ApkUrl.Scheme -ne 'https' -or $ApkUrl.UserInfo -or -not $ApkUrl.AbsolutePath.EndsWith('.apk')) {
    throw 'ApkUrl must be an absolute HTTPS URL to an immutable versioned APK.'
}
if (-not (Test-Path -LiteralPath $ApkPath -PathType Leaf)) { throw "APK not found: $ApkPath" }
if (-not (Test-Path -LiteralPath $AaptPath -PathType Leaf)) { throw "aapt not found: $AaptPath" }
$parent = Split-Path -Parent ([IO.Path]::GetFullPath($OutputPath))
if (-not (Test-Path -LiteralPath $parent -PathType Container)) { throw "Output directory not found: $parent" }
$metadata = & $AaptPath dump badging $ApkPath
if ($LASTEXITCODE -ne 0) { throw 'aapt could not inspect the APK.' }
$packages = @($metadata | Where-Object { $_ -match '^package:' })
if ($packages.Count -ne 1) { throw 'Expected exactly one APK package identity.' }
$package = $packages[0]
if ($package -notmatch "versionCode='(\d+)'" ) { throw 'APK has no version code.' }
$code = [long]$Matches[1]
if ($code -le 0) { throw 'APK version code must be positive.' }
if ($package -notmatch "versionName='([^']+)'" ) { throw 'APK has no display version.' }
$version = $Matches[1]
$manifest = [ordered]@{
    Version = $version
    VersionCode = $code
    ApkUrl = $ApkUrl.AbsoluteUri
    Sha256 = (Get-FileHash -LiteralPath $ApkPath -Algorithm SHA256).Hash.ToLowerInvariant()
    ReleaseNotes = $ReleaseNotes
}
$json = $manifest | ConvertTo-Json
[IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputPath), $json, (New-Object Text.UTF8Encoding($false)))
Write-Output "Generated $OutputPath from APK version $version ($code)."
