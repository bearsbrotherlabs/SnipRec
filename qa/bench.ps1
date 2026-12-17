<#
.SYNOPSIS
Benchmarks SnipRec capture performance, real FPS, A/V sync drift, resource usage, and MP4 compatibility.
.EXAMPLE
.\qa\bench.ps1
Runs the default 3-minute (180s) 1080p 60 fps benchmark with system audio and microphone enabled.
.EXAMPLE
.\qa\bench.ps1 -DurationSec 15
Runs a quick 15-second benchmark.
#>
param(
    [int]$DurationSec = 180,
    [int]$Fps = 60,
    [int]$Width = 1920,
    [int]$Height = 1080,
    [switch]$NoSystem,
    [switch]$NoMic,
    [switch]$KeepTemp
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path "$PSScriptRoot\..").Path
$workDir = Join-Path $env:TEMP ("SnipRec-bench-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
New-Item -ItemType Directory -Path $workDir | Out-Null
$outDir = Join-Path $workDir "output"
New-Item -ItemType Directory -Path $outDir | Out-Null

# 1. Sample idle SnipRec.exe tray footprint if running (read-only)
$idleFile = Join-Path $workDir "idle.json"
$trayProc = Get-Process -Name "SnipRec" -ErrorAction SilentlyContinue | Select-Object -First 1
if ($trayProc) {
    $cores = [Environment]::ProcessorCount
    $cpu0 = $trayProc.TotalProcessorTime.TotalMilliseconds
    Start-Sleep -Seconds 3
    $trayProc.Refresh()
    $cpu1 = $trayProc.TotalProcessorTime.TotalMilliseconds
    $idleObj = @{
        running = $true
        cpu_pct = [Math]::Round((($cpu1 - $cpu0) / (3000.0 * $cores)) * 100.0, 2)
        ram_mb  = [Math]::Round($trayProc.WorkingSet64 / 1MB, 1)
        handles = $trayProc.HandleCount
    }
} else {
    $idleObj = @{ running = $false }
}
$idleObj | ConvertTo-Json | Set-Content -Path $idleFile -Encoding UTF8

# 2. Build isolated Bench.exe against current Recorder.cs
Copy-Item (Join-Path $repoRoot "NAudio.dll") $workDir
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /r:System.Drawing.dll,System.Windows.Forms.dll,NAudio.dll `
    /out:"$workDir\Bench.exe" `
    (Join-Path $repoRoot "Recorder.cs") `
    (Join-Path $PSScriptRoot "Bench.cs")
if ($LASTEXITCODE) { throw "Bench.exe compile failed" }

# 3. Generate cue tone and run capture
Push-Location $workDir
try {
    ffmpeg -v error -f lavfi -i "sine=frequency=997:duration=0.26" -af volume=0.55 bench-tone.wav
    if ($LASTEXITCODE) { throw "Tone generation failed" }

    $benchArgs = @("--duration", $DurationSec, "--fps", $Fps, "--width", $Width, "--height", $Height, "--out", $outDir)
    if ($NoSystem) { $benchArgs += "--no-system" }
    if ($NoMic)    { $benchArgs += "--no-mic" }

    Write-Host "Running SnipRec benchmark: ${Width}x${Height} @ ${Fps}fps for ${DurationSec}s..."
    $metricsPath = & ".\Bench.exe" @benchArgs | Select-Object -Last 1
    if ($LASTEXITCODE) { throw "Bench.exe capture failed" }

    python (Join-Path $PSScriptRoot "bench-analyze.py") $metricsPath $idleFile
    if ($LASTEXITCODE) { throw "Analysis failed" }

    Write-Host "Artifacts folder: $workDir"
} finally {
    Pop-Location
}
