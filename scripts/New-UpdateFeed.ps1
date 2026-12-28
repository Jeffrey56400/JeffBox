[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)]
    [string]$OutputDir,
    [string]$Tag = ""
)
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$project = [xml](Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $repoRoot "TodoApp.csproj"))
$version = $project.SelectSingleNode("/Project/PropertyGroup/Version").InnerText
if ($version -cnotmatch '^\d+\.\d+\.\d+$') { throw "Expected a stable version." }
if ($Tag -and $Tag -cne "v$version") { throw "Tag $Tag does not match project version $version." }
$Tag = "v$version"
$checksums = @{}
foreach ($line in (Get-Content -Encoding UTF8 -LiteralPath (Join-Path $OutputDir "SHA256SUMS.txt"))) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    if ($line -notmatch '^([0-9a-f]{64})  ([A-Za-z0-9.-]+\.(?:exe|zip))$') { throw "Invalid checksum record." }
    if ($checksums.ContainsKey($Matches[2])) { throw "Repeated filename." }
    $checksums[$Matches[2]] = $Matches[1]
}
$archive = "JeffBox-SelfContainedFast.zip"
$fast = "JeffBox-SelfContainedFast.exe"
$expected = @("JeffBox.exe", "JeffBox-SelfContained.exe", $fast, $archive)
$setup = "JeffBox-Setup-$version.exe"
if ($checksums.ContainsKey($setup)) { $expected += $setup }
if ($expected.Count -ne $checksums.Count) { throw "Unexpected release assets." }
$assets = foreach ($file in $expected) {
    $path = Join-Path $OutputDir $file
    $digest = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($checksums[$file] -ne $digest) { throw "Mismatched hash for $file" }
    $item = Get-Item -LiteralPath $path
    if ($file -eq $archive) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($path)
        try {
            if ($zip.Entries.Count -ne 1 -or $zip.Entries[0].FullName -cne $fast -or
                $zip.Entries[0].Length -ne (Get-Item -LiteralPath (Join-Path $OutputDir $fast)).Length) {
                throw "Unexpected compressed update payload."
            }
            $stream = $zip.Entries[0].Open()
            try {
                if ((Get-FileHash -Algorithm SHA256 -InputStream $stream).Hash -ne $checksums[$fast]) { throw "Incorrect inner executable." }
            } finally { $stream.Dispose() }
        } finally { $zip.Dispose() }
    }
    elseif ($item.VersionInfo.ProductVersion.Trim().Split('+')[0] -cne $version -or
            $item.VersionInfo.FileVersion.Trim() -cne "$version.0") {
        throw "Expected product version $version and file version $version.0 for $file"
    }
    [ordered]@{ name = $file; size = $item.Length; digest = "sha256:$digest" }
}
$feed = [ordered]@{
    tag_name = $Tag
    html_url = "https://github.com/Jeffrey56400/JeffBox/releases/tag/$Tag"
    assets = @($assets)
}
$json = ConvertTo-Json -Depth 5 -InputObject $feed
[IO.File]::WriteAllText((Join-Path $OutputDir "latest.json"), $json, [Text.UTF8Encoding]::new($false))
Write-Host "Verified update feed for $Tag, $($assets.Count) assets."
