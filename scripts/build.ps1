$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $repoRoot

$platform = [Environment]::OSVersion.Platform
if ($platform -ne [PlatformID]::Win32NT) {
    throw 'FrameForge X is a WPF Windows application. Run this build on Windows 10/11 x64.'
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    throw '.NET 10 SDK is missing. Install the .NET 10 SDK, then run this script again.'
}

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

$sdkVersion = (& dotnet --version 2>&1 | Out-String).Trim()
if ($LASTEXITCODE -ne 0) {
    throw "Unable to query .NET SDK version: $sdkVersion"
}
if (-not $sdkVersion.StartsWith('10.')) {
    throw "This project pins .NET SDK 10.0.100 (global.json). Detected: $sdkVersion"
}

$logsDir = Join-Path $repoRoot 'build-logs'
New-Item -ItemType Directory -Force -Path $logsDir | Out-Null
$runLog = Join-Path $logsDir ("build-{0}.log" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))

function Invoke-DotNetStep {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][string[]]$DotNetArgs
    )

    Write-Host "`n=== $Name ===" -ForegroundColor Cyan
    "`n=== $Name ===" | Out-File -FilePath $runLog -Append -Encoding utf8
    & dotnet @DotNetArgs 2>&1 | Tee-Object -FilePath $runLog -Append
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        throw "'$Name' failed with exit code $exitCode. Full output: $runLog"
    }
}

Write-Host "Repository: $repoRoot"
Write-Host "SDK: $sdkVersion"
Write-Host "Log: $runLog"

Invoke-DotNetStep -Name 'Restore solution' -DotNetArgs @('restore', 'FrameForge.slnx')
Invoke-DotNetStep -Name 'Build Release' -DotNetArgs @('build', 'FrameForge.slnx', '-c', 'Release', '--no-restore')
Invoke-DotNetStep -Name 'Unit tests' -DotNetArgs @('test', 'tests/FrameForge.Tests/FrameForge.Tests.csproj', '-c', 'Release', '--no-build')
Invoke-DotNetStep -Name 'Windows integration tests' -DotNetArgs @('test', 'tests/FrameForge.Tests.Windows/FrameForge.Tests.Windows.csproj', '-c', 'Release', '--no-build')

$distDir = Join-Path $repoRoot 'dist'
if (Test-Path $distDir) {
    $resolvedDist = (Resolve-Path $distDir).Path
    if (-not $resolvedDist.StartsWith($repoRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean output directory outside repository: $resolvedDist"
    }
    Remove-Item -LiteralPath $resolvedDist -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

Invoke-DotNetStep -Name 'Publish self-contained Windows x64 EXE' -DotNetArgs @(
    'publish', 'src/FrameForge.App/FrameForge.App.csproj',
    '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-o', 'dist'
)

$exePath = Join-Path $distDir 'FrameForgeX.exe'
if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    throw "Publish completed but FrameForgeX.exe was not created. Inspect $runLog"
}

$stream = [System.IO.File]::OpenRead($exePath)
try {
    $signature = New-Object byte[] 2
    [void]$stream.Read($signature, 0, 2)
}
finally {
    $stream.Dispose()
}
if ($signature[0] -ne 0x4D -or $signature[1] -ne 0x5A) {
    throw 'Output file does not have a Windows PE MZ signature; refusing to mark the build successful.'
}

$hash = (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash
$size = (Get-Item -LiteralPath $exePath).Length
@(
    'BUILD RESULT: SUCCESS',
    "EXE: $exePath",
    "SIZE_BYTES: $size",
    "SHA256: $hash",
    "SDK: $sdkVersion"
) | Tee-Object -FilePath $runLog -Append | Write-Host

Write-Host "`nBuild completed. EXE: $exePath" -ForegroundColor Green
Write-Host "Full log: $runLog"
