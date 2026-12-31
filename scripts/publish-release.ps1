param(
    [string]$Version = "0.5.0"
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$appProj = Join-Path $repoRoot 'src\GhostGal.App\GhostGal.App.csproj'
$outRoot = Join-Path $repoRoot "artifacts\release\v$Version"
$scStage = Join-Path $outRoot 'stage-standalone'
$fdStage = Join-Path $outRoot 'stage-framework-dependent'
$zipStage = Join-Path $outRoot 'stage-zip'

if (Test-Path $outRoot) { Remove-Item $outRoot -Recurse -Force }
New-Item -ItemType Directory -Path $scStage, $fdStage, $zipStage -Force | Out-Null

Write-Output "=== [1/3] Publishing win-x64 Self-Contained Single-File (v$Version) ==="
dotnet publish $appProj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:Version=$Version `
    -o $scStage `
    --disable-build-servers -m:1
if ($LASTEXITCODE -ne 0) { throw "Self-contained single-file publish failed (exit $LASTEXITCODE)." }

Write-Output "=== [2/3] Publishing win-x64 Framework-Dependent Single-File (v$Version) ==="
dotnet publish $appProj `
    -c Release `
    -r win-x64 `
    --self-contained false `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:Version=$Version `
    -o $fdStage `
    --disable-build-servers -m:1
if ($LASTEXITCODE -ne 0) { throw "Framework-dependent single-file publish failed (exit $LASTEXITCODE)." }

$scExe = Join-Path $outRoot "GhostGal-v$Version-win-x64-standalone.exe"
$fdExe = Join-Path $outRoot "GhostGal-v$Version-win-x64-framework-dependent.exe"
$scZip = Join-Path $outRoot "GhostGal-v$Version-win-x64-standalone.zip"
$sumsFile = Join-Path $outRoot 'SHA256SUMS.txt'

Copy-Item (Join-Path $scStage 'GhostGal.App.exe') $scExe -Force
Copy-Item (Join-Path $fdStage 'GhostGal.App.exe') $fdExe -Force

# Bundle portable ZIP with standalone executable + MITNC-1.1 LICENSE + README
Copy-Item $scExe (Join-Path $zipStage 'GhostGal.exe') -Force
Copy-Item (Join-Path $repoRoot 'LICENSE') (Join-Path $zipStage 'LICENSE') -Force
Copy-Item (Join-Path $repoRoot 'README.md') (Join-Path $zipStage 'README.md') -Force
Compress-Archive -Path (Join-Path $zipStage '*') -DestinationPath $scZip -CompressionLevel Optimal -Force

Write-Output "=== [3/3] Computing SHA-256 checksums ==="
$assets = @($scExe, $fdExe, $scZip)
$lines = foreach ($file in $assets) {
    $hash = (Get-FileHash -Path $file -Algorithm SHA256).Hash.ToLowerInvariant()
    $name = Split-Path -Leaf $file
    "$hash  $name"
}
[System.IO.File]::WriteAllLines($sumsFile, $lines, [System.Text.UTF8Encoding]::new($false))

# Clean temporary staging directories, leaving only final release assets
Remove-Item $scStage, $fdStage, $zipStage -Recurse -Force

Write-Output "=== Release Artifacts Ready in $outRoot ==="
Get-ChildItem $outRoot | Format-Table Name, @{Label='SizeMB';Expression={[Math]::Round($_.Length / 1MB, 2)}} -AutoSize
Get-Content $sumsFile
