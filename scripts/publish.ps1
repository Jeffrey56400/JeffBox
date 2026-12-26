[CmdletBinding()]
param(
    [string]$OutputDir = (Join-Path $env:TEMP "jeffbox-publish"),
    [switch]$IncludeBuildServers,
    [string]$InstallerCompiler = "",
    [switch]$RefreshRepoArtifacts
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
$trimmedRepoRoot = $repoRoot.TrimEnd('\', '/')
if ($trimmedOut.Equals($trimmedRepoRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to write directly to repository root: $resolvedOut"
}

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
    @{ Profile = "FrameworkDependent"; OutName = "JeffBox.exe" },
    @{ Profile = "SelfContained"; OutName = "JeffBox-SelfContained.exe" },
    @{ Profile = "SelfContainedFast"; OutName = "JeffBox-SelfContainedFast.exe" }
)

$publishedArtifacts = New-Object System.Collections.Generic.List[string]


$version = ([xml](Get-Content -Raw -Encoding UTF8 -LiteralPath $csproj)).SelectSingleNode("/Project/PropertyGroup/Version").InnerText
if ($version -cnotmatch '^\d+\.\d+\.\d+$') { throw "Invalid product version." }
$archive = "JeffBox-SelfContainedFast.zip"
$fixedArtifacts = @($profiles | ForEach-Object { $_.OutName }) + @($archive, "JeffBox-Setup-$version.exe", "SHA256SUMS.txt", "latest.json")

# 清理固定产物：脚本开始时清掉上一轮遗留，失败时清掉本轮已拷贝的半成品。
# 否则中途失败时输出目录会新旧混装、SHA256SUMS.txt 与实际二进制不匹配
$cleanFixedArtifacts = {
    foreach ($name in $fixedArtifacts) {
        $artifactPath = Join-Path $resolvedOut $name
        if (Test-Path -LiteralPath $artifactPath) {
            Remove-Item -LiteralPath $artifactPath -Force -ErrorAction SilentlyContinue
        }
    }
}

& $cleanFixedArtifacts

try {
    foreach ($entry in $profiles) {
        $stageDir = Join-Path $stageRoot $entry.Profile
        New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

        Write-Host "==> Publishing profile: $($entry.Profile)"
        $args = @(
            "publish", $csproj,
            "-p:PublishProfile=$($entry.Profile)",
            "--artifacts-path", (Join-Path $stageRoot ("work-" + $entry.Profile)),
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

    # A portable Fast update downloads one compressed payload and verifies the inner binary too.
    Compress-Archive -LiteralPath (Join-Path $resolvedOut "JeffBox-SelfContainedFast.exe") -DestinationPath (Join-Path $resolvedOut $archive) -CompressionLevel Optimal
    $publishedArtifacts.Add($archive)

    if ($InstallerCompiler) {
        $iss = Join-Path $repoRoot "installer\JeffBox.iss"
        & $InstallerCompiler "/DMyAppVersion=$version" "/DSourceDir=$resolvedOut" "/DOutputDir=$resolvedOut" $iss
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed: $LASTEXITCODE" }
        $publishedArtifacts.Add("JeffBox-Setup-$version.exe")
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

    & (Join-Path $PSScriptRoot 'New-UpdateFeed.ps1') -OutputDir $resolvedOut

    if ($RefreshRepoArtifacts) {
        function Copy-WithLockedExeFallback([string]$SourcePath, [string]$DestPath) {
            try {
                Copy-Item -LiteralPath $SourcePath -Destination $DestPath -Force
            }
            catch [System.IO.IOException] {
                if (-not (Test-Path -LiteralPath $DestPath)) { throw }
                $destRoot = [System.IO.Path]::GetPathRoot($DestPath)
                $tempRoot = [System.IO.Path]::GetPathRoot($env:TEMP)
                $retireDir = if ($destRoot.Equals($tempRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
                    $env:TEMP
                } else {
                    Split-Path -Parent $DestPath
                }
                $retiredPath = Join-Path $retireDir ("JeffBox.retired-" + [guid]::NewGuid().ToString("N").Substring(0, 8) + ".exe.old")
                [System.IO.File]::Move($DestPath, $retiredPath)
                Copy-Item -LiteralPath $SourcePath -Destination $DestPath -Force
            }
        }

        $repoPublishDir = Join-Path $repoRoot "publish"
        $repoPublishScDir = Join-Path $repoRoot "publish-sc"
        New-Item -ItemType Directory -Force -Path $repoPublishDir | Out-Null
        New-Item -ItemType Directory -Force -Path $repoPublishScDir | Out-Null
        Copy-WithLockedExeFallback (Join-Path $resolvedOut "JeffBox-SelfContainedFast.exe") (Join-Path $repoPublishDir "JeffBox.exe")
        Copy-WithLockedExeFallback (Join-Path $resolvedOut "JeffBox-SelfContained.exe") (Join-Path $repoPublishScDir "JeffBox.exe")
        Write-Host "Refreshed repository binaries: publish\JeffBox.exe and publish-sc\JeffBox.exe"
    }

    Write-Host ""
    Write-Host "Output directory: $resolvedOut"
    $summary | Format-Table -AutoSize
    Write-Host "Checksums written to: $sumsPath"
}
catch {
    # 中途失败：不留下半套产物（旧产物已在开头清掉，这里清掉本轮已拷贝的部分）
    & $cleanFixedArtifacts
    throw
}
finally {
    if (Test-Path -LiteralPath $stageRoot) {
        $stageFull = [System.IO.Path]::GetFullPath($stageRoot)
        if ([System.IO.Path]::GetDirectoryName($stageFull).Equals($trimmedOut, [StringComparison]::OrdinalIgnoreCase) -and
            [System.IO.Path]::GetFileName($stageFull) -match '^_stage_[0-9a-f]{8}$') {
            Remove-Item -LiteralPath $stageFull -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
