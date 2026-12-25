#requires -Version 5.1
<#
.SYNOPSIS
    Live end-to-end verification of the real VirtualPathCore.CameraBridge (virtual-path-core).

.DESCRIPTION
    Locates (and builds when missing) the sibling Core repository's
    VirtualPathCore.CameraBridge, launches it headless with
    `--serve --scene inspection-line --port <free> --width 640 --height 480`,
    waits for /cam1/intrinsics and then verifies:
      * intrinsics JSON (width/height match, fx/fy/cx/cy > 0, mm depth unit, camera pose)
      * /cam1/depth 16-bit PNG (signature + size)
      * /cam1/rgb JPEG (SOI marker + size)
      * /cam1 MJPEG stream (>= 3 frames within -StreamSeconds)
    and stops the process in a finally block.

    The HTTP requests use the same bare request-line framing the Vision
    CameraBridgeClient transport falls back to, because Core's hand-rolled
    MjpegServer closes the socket with the request headers still unread (which
    resets the connection and truncates .NET HttpClient responses on Windows).

    The C# test suite (VirtualPathVision.Tests / LiveCameraBridgeTests) performs
    the same validation plus full OpenCV depth decoding, stream pairing, reconnect
    and POST /api/v1/feasibility with cameraSource=cameraBridge.
    Run it with:  dotnet run --project VirtualPathVision.Tests

.PARAMETER CoreRepo
    Path to the virtual-path-core repository. Defaults to VIRTUAL_PATH_CORE_REPO
    or the sibling ..\virtual-path-core folder.

.PARAMETER Port
    TCP port on 127.0.0.1. 0 (default) picks a free ephemeral port.

.PARAMETER NoBuild
    Do not run `dotnet build` when no CameraBridge binary exists.

.EXAMPLE
    pwsh -File scripts\verify-live-camerabridge.ps1
#>
[CmdletBinding()]
param(
    [string]$CoreRepo = "",
    [string]$Scene = "inspection-line",
    [int]$Port = 0,
    [int]$Width = 640,
    [int]$Height = 480,
    [int]$Fps = 20,
    [int]$StreamSeconds = 4,
    [switch]$NoBuild
)

$ErrorActionPreference = "Stop"

function Write-Step([string]$Message) { Write-Host "[verify-live-camerabridge] $Message" }

function Resolve-CoreRepo {
    $candidates = @()
    if ($CoreRepo) { $candidates += $CoreRepo }
    if ($env:VIRTUAL_PATH_CORE_REPO) { $candidates += $env:VIRTUAL_PATH_CORE_REPO }
    $candidates += (Join-Path (Split-Path -Parent $PSScriptRoot) "..\virtual-path-core")
    $candidates += (Join-Path (Get-Location).Path "..\virtual-path-core")
    foreach ($candidate in $candidates) {
        if (-not $candidate) { continue }
        $full = [IO.Path]::GetFullPath($candidate)
        if (Test-Path (Join-Path $full "VirtualPathCore.CameraBridge\VirtualPathCore.CameraBridge.csproj")) { return $full }
    }
    throw "virtual-path-core repository not found. Pass -CoreRepo <path> or set VIRTUAL_PATH_CORE_REPO."
}

function Find-BridgeBinary([string]$Core) {
    $projectDir = Join-Path $Core "VirtualPathCore.CameraBridge"
    $exeName = if ($env:OS -eq "Windows_NT") { "VirtualPathCore.CameraBridge.exe" } else { "VirtualPathCore.CameraBridge" }
    $candidates = @(
        (Join-Path $projectDir "bin\Release\net8.0\win-x64\$exeName"),
        (Join-Path $projectDir "bin\Release\net8.0\$exeName"),
        (Join-Path $projectDir "bin\Debug\net8.0\win-x64\$exeName"),
        (Join-Path $projectDir "bin\Debug\net8.0\$exeName")
    )
    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) { return $candidate }
    }
    # framework-dependent build launched through the dotnet host
    foreach ($rid in @("win-x64", "")) {
        foreach ($config in @("Release", "Debug")) {
            $dir = if ($rid) { Join-Path $projectDir "bin\$config\net8.0\$rid" } else { Join-Path $projectDir "bin\$config\net8.0" }
            $dll = Join-Path $dir "VirtualPathCore.CameraBridge.dll"
            if (Test-Path $dll) { return $dll }
        }
    }
    return $null
}

function Get-FreePort {
    $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
    $listener.Stop()
    return $port
}

# Sends "GET <path> HTTP/1.0\r\n" (request line only) and reads until the server closes
# or <TimeoutMs> elapses. Returns Status, Headers, Body bytes and whether a read error/timeout ended the read.
function Invoke-RawGet([int]$Port, [string]$Path, [int]$TimeoutMs) {
    $client = New-Object System.Net.Sockets.TcpClient
    $client.NoDelay = $true
    try {
        $iar = $client.BeginConnect("127.0.0.1", $Port, $null, $null)
        if (-not $iar.AsyncWaitHandle.WaitOne($TimeoutMs)) { throw "connect timeout" }
        $client.EndConnect($iar)
        $stream = $client.GetStream()
        $stream.ReadTimeout = $TimeoutMs
        $stream.WriteTimeout = $TimeoutMs
        $request = [Text.Encoding]::ASCII.GetBytes("GET $Path HTTP/1.0`r`n")
        $stream.Write($request, 0, $request.Length)
        $stream.Flush()

        $buffer = New-Object byte[] 65536
        $memory = New-Object IO.MemoryStream
        $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
        $incomplete = $false
        try {
            while ($true) {
                $read = $stream.Read($buffer, 0, $buffer.Length)
                if ($read -le 0) { break }
                $memory.Write($buffer, 0, $read)
                if ([DateTime]::UtcNow -ge $deadline) { $incomplete = $true; break }
            }
        }
        catch [System.IO.IOException] {
            $incomplete = $true
        }

        $all = $memory.ToArray()
        $sep = -1
        for ($i = 3; $i -lt $all.Length; $i++) {
            if ($all[$i - 3] -eq 13 -and $all[$i - 2] -eq 10 -and $all[$i - 1] -eq 13 -and $all[$i] -eq 10) { $sep = $i; break }
        }
        if ($sep -lt 0) {
            return [pscustomobject]@{ Status = 0; Headers = ""; Body = [byte[]]@(); Incomplete = $true }
        }

        $head = [Text.Encoding]::ASCII.GetString($all, 0, $sep - 3)
        $statusLine = ($head -split "`r`n")[0]
        $status = 0
        [void][int]::TryParse(($statusLine -split " ")[1], [ref]$status)
        $bodyLength = $all.Length - ($sep + 1)
        $body = New-Object byte[] $bodyLength
        if ($bodyLength -gt 0) { [Array]::Copy($all, $sep + 1, $body, 0, $bodyLength) }
        return [pscustomobject]@{ Status = $status; Headers = $head; Body = $body; Incomplete = $incomplete }
    }
    finally {
        $client.Close()
    }
}

function Test-BytesStartWith([byte[]]$Bytes, [int[]]$Prefix) {
    if ($Bytes.Length -lt $Prefix.Length) { return $false }
    for ($i = 0; $i -lt $Prefix.Length; $i++) {
        if ($Bytes[$i] -ne $Prefix[$i]) { return $false }
    }
    return $true
}

function Count-Pattern([byte[]]$Bytes, [byte[]]$Pattern) {
    $count = 0
    $limit = $Bytes.Length - $Pattern.Length
    for ($i = 0; $i -le $limit; $i++) {
        if ($Bytes[$i] -ne $Pattern[0]) { continue }
        $match = $true
        for ($j = 1; $j -lt $Pattern.Length; $j++) {
            if ($Bytes[$i + $j] -ne $Pattern[$j]) { $match = $false; break }
        }
        if ($match) { $count++; $i += $Pattern.Length - 1 }
    }
    return $count
}

$script:passed = 0
$script:failed = 0
function Check([string]$Name, [bool]$Condition, [string]$Detail = "") {
    if ($Condition) {
        $script:passed++
        Write-Host "  PASS  $Name$(if ($Detail) { "  ($Detail)" })"
    }
    else {
        $script:failed++
        Write-Host "  FAIL  $Name$(if ($Detail) { "  ($Detail)" })"
    }
}

$process = $null
$stdoutLog = Join-Path ([IO.Path]::GetTempPath()) ("vp-cb-" + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".out.log")
$stderrLog = Join-Path ([IO.Path]::GetTempPath()) ("vp-cb-" + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".err.log")
$exitCode = 1

try {
    $core = Resolve-CoreRepo
    $bridge = Find-BridgeBinary $core
    if (-not $bridge -and -not $NoBuild) {
        Write-Step "No CameraBridge binary found; building VirtualPathCore.CameraBridge (Debug)..."
        $csproj = Join-Path $core "VirtualPathCore.CameraBridge\VirtualPathCore.CameraBridge.csproj"
        & dotnet build $csproj -c Debug --nologo -v q | Out-Null
        $bridge = Find-BridgeBinary $core
    }
    if (-not $bridge) { throw "VirtualPathCore.CameraBridge binary not found under $core (build it first or omit -NoBuild)." }
    if ($Port -le 0) { $Port = Get-FreePort }

    $fileName = $bridge
    $argList = @()
    if ([IO.Path]::GetExtension($bridge) -ieq ".dll") { $fileName = "dotnet"; $argList += $bridge }
    $argList += @("--serve", "--scene", $Scene, "--port", "$Port", "--fps", "$Fps", "--width", "$Width", "--height", "$Height")

    Write-Step "Launching $bridge"
    Write-Step "  args: $($argList -join ' ')"
    $process = Start-Process -FilePath $fileName -ArgumentList $argList -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput $stdoutLog -RedirectStandardError $stderrLog

    $baseUrl = "http://127.0.0.1:$Port"
    $ready = $false
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt 45) {
        if ($process.HasExited) { break }
        try {
            $probe = Invoke-RawGet -Port $Port -Path "/cam1/intrinsics" -TimeoutMs 1500
            if ($probe.Status -eq 200 -and $probe.Body.Length -gt 0) { $ready = $true; break }
        }
        catch { }
        Start-Sleep -Milliseconds 250
    }

    if (-not $ready) {
        $stderrText = if (Test-Path $stderrLog) { (Get-Content $stderrLog -Raw) } else { "" }
        $stdoutText = if (Test-Path $stdoutLog) { (Get-Content $stdoutLog -Raw) } else { "" }
        Write-Host "  CameraBridge did not become ready (exited=$($process.HasExited))."
        Write-Host "  stdout: $stdoutText"
        Write-Host "  stderr: $stderrText"
        throw "CameraBridge did not answer /cam1/intrinsics within 45 s."
    }

    Write-Step "CameraBridge is ready on $baseUrl (scene=$Scene, ${Width}x${Height})"
    Check "process launched and /cam1/intrinsics answered" $true "$bridge on port $Port"

    # ── intrinsics ──
    $intrResponse = Invoke-RawGet -Port $Port -Path "/cam1/intrinsics" -TimeoutMs 5000
    $intrJson = [Text.Encoding]::UTF8.GetString($intrResponse.Body)
    $intr = $intrJson | ConvertFrom-Json
    Check "intrinsics HTTP 200 with matching resolution" ($intrResponse.Status -eq 200 -and $intr.width -eq $Width -and $intr.height -eq $Height) "$($intr.width)x$($intr.height)"
    Check "intrinsics fx/fy/cx/cy positive and centred" ($intr.fx -gt 0 -and $intr.fy -gt 0 -and $intr.cx -gt 0 -and $intr.cy -gt 0 -and [Math]::Abs($intr.cx - $Width / 2) -lt 1 -and [Math]::Abs($intr.cy - $Height / 2) -lt 1) "fx=$($intr.fx) fy=$($intr.fy) cx=$($intr.cx) cy=$($intr.cy)"
    Check "intrinsics depthUnit=mm, near/far and camera pose present" ($intr.depthUnit -eq "mm" -and $intr.near -gt 0 -and $intr.far -gt $intr.near -and $null -ne $intr.camera) "near=$($intr.near) far=$($intr.far)"

    # ── depth PNG ──
    $depth = Invoke-RawGet -Port $Port -Path "/cam1/depth" -TimeoutMs 8000
    Check "/cam1/depth returns 16-bit PNG payload" ($depth.Status -eq 200 -and $depth.Body.Length -gt 1000 -and (Test-BytesStartWith $depth.Body @(0x89, 0x50, 0x4E, 0x47))) "$($depth.Body.Length) bytes"

    # ── RGB JPEG ──
    $rgb = Invoke-RawGet -Port $Port -Path "/cam1/rgb" -TimeoutMs 8000
    Check "/cam1/rgb returns JPEG payload" ($rgb.Status -eq 200 -and $rgb.Body.Length -gt 1000 -and (Test-BytesStartWith $rgb.Body @(0xFF, 0xD8))) "$($rgb.Body.Length) bytes"

    # ── MJPEG stream ──
    $stream = Invoke-RawGet -Port $Port -Path "/cam1" -TimeoutMs ($StreamSeconds * 1000)
    $boundary = "vpframe"
    if ($stream.Headers -match "boundary=([^;\r\n]+)") { $boundary = $Matches[1].Trim().Trim('"') }
    $frameCount = Count-Pattern $stream.Body ([Text.Encoding]::ASCII.GetBytes("--$boundary"))
    $jpegCount = Count-Pattern $stream.Body ([byte[]]@(0xFF, 0xD8, 0xFF))
    Check "MJPEG stream yields >= 3 JPEG frames within $StreamSeconds s" ($stream.Status -eq 200 -and $frameCount -ge 3 -and $jpegCount -ge 3) "boundary=$boundary frames=$frameCount jpegSOI=$jpegCount bytes=$($stream.Body.Length)"

    if ($script:failed -eq 0) { $exitCode = 0 }
}
catch {
    Write-Host "  ERROR  $($_.Exception.Message)"
    $exitCode = 1
}
finally {
    if ($process) {
        try {
            if (-not $process.HasExited) {
                Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
                [void]$process.WaitForExit(3000)
            }
        }
        catch { }
        try { $process.Dispose() } catch { }
    }
    foreach ($log in @($stdoutLog, $stderrLog)) {
        try { if (Test-Path $log) { Remove-Item $log -Force -ErrorAction SilentlyContinue } } catch { }
    }
}

Write-Host "=== verify-live-camerabridge: $($script:passed) passed, $($script:failed) failed ==="
exit $exitCode
