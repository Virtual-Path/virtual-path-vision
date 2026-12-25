#requires -Version 5.1
<#
.SYNOPSIS
    CameraBridge sustain (soak) and multi-camera load verification.

.DESCRIPTION
    Runs the CameraBridgeLoadTests suite (VirtualPathVision.Tests --only load):

      1. SOAK against the real VirtualPathCore.CameraBridge --serve process from the
         sibling virtual-path-core repository (auto-discovered/built exactly like
         LiveCameraBridgeTests and verify-live-camerabridge.ps1):
           - consumes GET /cam1 (MJPEG) through CameraBridgeClient with per-frame
             /cam1/depth + /cam1/intrinsics pairing
           - periodically issues one-shot GET /cam1/depth and /cam1/intrinsics
           - asserts frame delivery >= 50% of the requested fps, valid JPEG/depth/
             intrinsics payloads, strictly increasing sequence numbers, zero stream
             errors/reconnects, bounded peak frame gap, successful probes and
             <= 30 MB managed heap growth
           - prints PASS [SKIP] when the Core repo/binary or a headless GL context is
             unavailable (so the script stays green on machines without Core).

      2. MULTI-CAMERA LOAD with N in-process fake CameraBridge HTTP servers driven by
         MultiCameraManager (one supervised session per camera):
           - every camera must reach and stay Online with zero error/reconnect flaps
           - every camera must receive >= 50% of the configured fps, valid frames
           - registry snapshots must report Online/FPS/recent frame/cached intrinsics
           - managed heap growth <= 60 MB and StopAsync must finish in < 5 s
           - prints per-camera frame counts and the measured aggregate FPS.

    Defaults (long run for release evidence):
        soak 300 s @ 640x480 20 fps, load 60 s x 8 cameras @ 1280x720 10 fps.
    The regression runner uses shorter defaults (45 s soak, 20 s x 4 cameras @ 640x480 15 fps).

    Every value can be supplied by parameter or by environment variable:
        VPV_SOAK_SECONDS, VPV_SOAK_WIDTH, VPV_SOAK_HEIGHT, VPV_SOAK_FPS,
        VPV_LOAD_SECONDS, VPV_LOAD_CAMERAS, VPV_LOAD_WIDTH, VPV_LOAD_HEIGHT, VPV_LOAD_FPS.
    Explicit parameters win; environment variables win over the script defaults.

    Core bridge discovery: VIRTUAL_PATH_CORE_REPO or VIRTUAL_PATH_CORE_CAMERABRIDGE_EXE
    or the sibling ..\virtual-path-core folder (built with `dotnet build` when no binary
    exists yet).

.PARAMETER SoakSeconds
    Duration of the real-Core soak in seconds (0 = use env/default).

.PARAMETER LoadSeconds
    Duration of the multi-camera load window in seconds (0 = use env/default).

.PARAMETER Cameras
    Number of fake cameras for the multi-camera load (1..16; 0 = use env/default 8).

.PARAMETER SoakWidth, SoakHeight, SoakFps
    Real Core bridge stream geometry/fps (0 = use env/default 640/480/20).

.PARAMETER LoadWidth, LoadHeight, LoadFps
    Fake camera stream geometry/fps (0 = use env/default 1280/720/10).

.PARAMETER Configuration
    Build configuration passed to `dotnet run -c` (default Debug).

.PARAMETER NoBuild
    Pass --no-build to `dotnet run` (requires a previous build).

.PARAMETER CoreRepo
    Path to virtual-path-core (sets VIRTUAL_PATH_CORE_REPO for the child process).

.EXAMPLE
    powershell -File scripts\verify-camerabridge-load.ps1
    # full default run: 300 s soak + 60 s x 8 cameras @ 1280x720

.EXAMPLE
    $env:VPV_SOAK_SECONDS = "30"; $env:VPV_LOAD_SECONDS = "15"; $env:VPV_LOAD_CAMERAS = "4"
    powershell -File scripts\verify-camerabridge-load.ps1
    # short run driven by environment variables

.EXAMPLE
    powershell -File scripts\verify-camerabridge-load.ps1 -SoakSeconds 900 -LoadSeconds 120 -Cameras 8
    # extended soak / 8-camera 720p load
#>
[CmdletBinding()]
param(
    [int]$SoakSeconds = 0,
    [int]$LoadSeconds = 0,
    [int]$Cameras = 0,
    [int]$SoakWidth = 0,
    [int]$SoakHeight = 0,
    [int]$SoakFps = 0,
    [int]$LoadWidth = 0,
    [int]$LoadHeight = 0,
    [int]$LoadFps = 0,
    [string]$Configuration = "Debug",
    [string]$CoreRepo = "",
    [switch]$NoBuild
)

$ErrorActionPreference = "Stop"

function Write-Step([string]$Message) { Write-Host "[verify-camerabridge-load] $Message" }

function Get-ConfiguredInt([int]$Parameter, [string]$EnvName, [int]$Default, [int]$Min, [int]$Max) {
    if ($Parameter -gt 0) {
        if ($Parameter -lt $Min -or $Parameter -gt $Max) { throw "$Parameter is outside $Min..$Max." }
        return $Parameter
    }
    if ($envName) {
        $raw = [Environment]::GetEnvironmentVariable($EnvName)
        $parsed = 0
        if ($raw -and [int]::TryParse($raw.Trim(), [ref]$parsed) -and $parsed -ge $Min -and $parsed -le $Max) {
            return $parsed
        }
    }
    return $Default
}

$soakSecondsValue = Get-ConfiguredInt $SoakSeconds "VPV_SOAK_SECONDS" 300 1 7200
$soakWidthValue = Get-ConfiguredInt $SoakWidth "VPV_SOAK_WIDTH" 640 64 3840
$soakHeightValue = Get-ConfiguredInt $SoakHeight "VPV_SOAK_HEIGHT" 480 48 2160
$soakFpsValue = Get-ConfiguredInt $SoakFps "VPV_SOAK_FPS" 20 1 120
$loadSecondsValue = Get-ConfiguredInt $LoadSeconds "VPV_LOAD_SECONDS" 60 2 7200
$camerasValue = Get-ConfiguredInt $Cameras "VPV_LOAD_CAMERAS" 8 1 16
$loadWidthValue = Get-ConfiguredInt $LoadWidth "VPV_LOAD_WIDTH" 1280 16 3840
$loadHeightValue = Get-ConfiguredInt $LoadHeight "VPV_LOAD_HEIGHT" 720 16 2160
$loadFpsValue = Get-ConfiguredInt $LoadFps "VPV_LOAD_FPS" 10 1 120

$repoRoot = Split-Path -Parent $PSScriptRoot
$testsProject = Join-Path $repoRoot "VirtualPathVision.Tests\VirtualPathVision.Tests.csproj"
if (-not (Test-Path $testsProject)) {
    throw "VirtualPathVision.Tests.csproj not found under $repoRoot."
}

if ($CoreRepo) { $env:VIRTUAL_PATH_CORE_REPO = [IO.Path]::GetFullPath($CoreRepo) }

# Export effective settings so the suite reports exactly what the script requested.
$env:VPV_SOAK_SECONDS = "$soakSecondsValue"
$env:VPV_SOAK_WIDTH = "$soakWidthValue"
$env:VPV_SOAK_HEIGHT = "$soakHeightValue"
$env:VPV_SOAK_FPS = "$soakFpsValue"
$env:VPV_LOAD_SECONDS = "$loadSecondsValue"
$env:VPV_LOAD_CAMERAS = "$camerasValue"
$env:VPV_LOAD_WIDTH = "$loadWidthValue"
$env:VPV_LOAD_HEIGHT = "$loadHeightValue"
$env:VPV_LOAD_FPS = "$loadFpsValue"

Write-Step "repo: $repoRoot"
Write-Step "soak: ${soakSecondsValue}s ${soakWidthValue}x${soakHeightValue}@${soakFpsValue} (real VirtualPathCore.CameraBridge; SKIP-style pass when Core/GL is unavailable)"
Write-Step "load: ${loadSecondsValue}s x ${camerasValue} cameras ${loadWidthValue}x${loadHeightValue}@${loadFpsValue} (in-process fake CameraBridge servers)"
Write-Step "running: dotnet run --project VirtualPathVision.Tests -c $Configuration$(if ($NoBuild) { ' --no-build' }) -- --only load"

$dotnetArgs = @("run", "--project", $testsProject, "-c", $Configuration)
if ($NoBuild) { $dotnetArgs += "--no-build" }
$dotnetArgs += @("--", "--only", "load")

$exitCode = 1
$watch = [Diagnostics.Stopwatch]::StartNew()
try {
    & dotnet @dotnetArgs
    $exitCode = $LASTEXITCODE
}
catch {
    Write-Host "  ERROR  $($_.Exception.Message)"
    $exitCode = 1
}
$watch.Stop()

Write-Step ("finished in {0:F1}s, exit code {1}" -f $watch.Elapsed.TotalSeconds, $exitCode)
exit $exitCode
