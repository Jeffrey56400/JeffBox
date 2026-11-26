[CmdletBinding()]
param(
    [string]$OutputDir = (Join-Path $env:TEMP "jeffbox-publish"),
    [switch]$IncludeBuildServers
)

$ErrorActionPreference = "Stop"

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$csproj = Join-Path $repoRoot "TodoApp.csproj"
if (-not (Test-Path $csproj)) {
    throw "Cannot locate TodoApp.csproj at $csproj"
}

$resolvedOut = if ([System.IO.Path]::IsPathRooted($OutputDir)) {
    [System.IO.Path]::GetFullPath($OutputDir)
} else {
    [System.IO.Path]::GetFullPath((Join-Path (Get-Location).Path $OutputDir))
}

$trimmedOut = $resolvedOut.TrimEnd('\', '/')
$forbiddenDirs = @(
    [System.IO.Path]::GetFullPath((Join-Path $repoRoot "publish")).TrimEnd('\', '/'),
    [System.IO.Path]::GetFullPath((Join-Path $repoRoot "publish-sc")).TrimEnd('\', '/'),
    "D:\JeffBox\publish",
    "D:\JeffBox\publish-sc"
)
foreach ($forbidden in $forbiddenDirs) {
    if ($trimmedOut.Equals($forbidden, [System.StringComparison]::OrdinalIgnoreCase) -or
        $trimmedOut.StartsWith($forbidden + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to write to forbidden output directory: $resolvedOut"
    }
}

New-Item -ItemType Directory -Force -Path $resolvedOut | Out-Null

$stageRoot = Join-Path $resolvedOut ("_stage_" + [guid]::NewGuid().ToString("N").Substring(0, 8))
$profiles = @(
    @{ Profile = "FrameworkDependent"; OutName = "JeffBox.exe"; CleanReleaseObj = $true },
    @{ Profile = "SelfContained"; OutName = "JeffBox-SelfContained.exe"; CleanReleaseObj = $true },
    @{ Profile = "SelfContainedFast"; OutName = "JeffBox-SelfContainedFast.exe"; CleanReleaseObj = $false }
)

$publishedArtifacts = New-Object System.Collections.Generic.List[string]
$releaseObjDir = Join-Path $repoRoot "obj\Release"

try {
    foreach ($entry in $profiles) {
        if ($entry.CleanReleaseObj -and (Test-Path $releaseObjDir)) {
            Remove-Item -Path $releaseObjDir -Recurse -Force -ErrorAction SilentlyContinue
        }

        $stageDir = Join-Path $stageRoot $entry.Profile
        New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

        Write-Host "==> Publishing profile: $($entry.Profile)"
        $args = @(
            "publish", $csproj,
            "-p:PublishProfile=$($entry.Profile)",
            "-m:1",
            "-p:PublishReadyToRunCrossgen2ExtraArgs=--parallelism:2",
            "-o", $stageDir,
            "-nologo",
            "-v", "minimal"
        )
        if (-not $IncludeBuildServers) {
            $args += "--disable-build-servers"
        }

        & dotnet @args
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish failed for profile $($entry.Profile) (exit code $LASTEXITCODE)"
        }

        $srcExe = Join-Path $stageDir "JeffBox.exe"
        if (-not (Test-Path $srcExe)) {
            throw "Expected output executable not found: $srcExe"
        }

        $destExe = Join-Path $resolvedOut $entry.OutName
        Copy-Item -Path $srcExe -Destination $destExe -Force
        $publishedArtifacts.Add($entry.OutName)
    }

    $sumLines = New-Object System.Collections.Generic.List[string]
    $summary = New-Object System.Collections.Generic.List[object]
    foreach ($name in $publishedArtifacts) {
        $filePath = Join-Path $resolvedOut $name
        $item = Get-Item $filePath
        $hash = (Get-FileHash -Path $filePath -Algorithm SHA256).Hash.ToLowerInvariant()
        $sumLines.Add("$hash  $name")
        $summary.Add([PSCustomObject]@{
            File   = $name
            Bytes  = $item.Length
            SizeMB = [math]::Round($item.Length / 1MB, 2)
            SHA256 = $hash
        })
    }

    $sumsPath = Join-Path $resolvedOut "SHA256SUMS.txt"
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($sumsPath, (($sumLines -join "`n") + "`n"), $utf8NoBom)

    Write-Host ""
    Write-Host "Output directory: $resolvedOut"
    $summary | Format-Table -AutoSize
    Write-Host "Checksums written to: $sumsPath"
}
finally {
    if (Test-Path $stageRoot) {
        Remove-Item -Path $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
