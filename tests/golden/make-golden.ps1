<#
.SYNOPSIS
  Regenerates the golden outputs the .NET parity tests compare against, by running the Python reference.

.DESCRIPTION
  Needs: uv (https://docs.astral.sh/uv/), ffmpeg + ffprobe, and the sample project's recording on disk.
  Writes tests/golden/golden.json, cleaned.wav, cleaned.tscproj, cutlist.csv, clicks.csv.
  The reference scripts in ./reference are never modified; see golden_driver.py for the three small patches applied
  to copies of them (also listed in docs/deviations.md).

.PARAMETER Project
  The sample project (default: the one in samples/ that TestPaths.cs names).
.PARAMETER Recording
  Path to the recording if the one stored in the project is not where it used to be.
.PARAMETER FfmpegDir
  Folder containing ffmpeg and ffprobe. Default: $env:CAMTASIA_CLEANUP_FFMPEG, then tools/ffmpeg, then PATH.
#>
[CmdletBinding()]
param(
    [string]$Project,
    [string]$Recording,
    [string]$FfmpegDir
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $Project) { $Project = Join-Path $repo 'samples\M1-Clip-1.tscproj' }
if (-not $Recording -and $env:CAMTASIA_CLEANUP_SAMPLE_RECORDING) { $Recording = $env:CAMTASIA_CLEANUP_SAMPLE_RECORDING }

# ---- find ffmpeg ------------------------------------------------------------------------------------------------
function Test-FfmpegDir([string]$dir) {
    return $dir -and (Test-Path (Join-Path $dir 'ffmpeg.exe')) -and (Test-Path (Join-Path $dir 'ffprobe.exe'))
}
if (-not (Test-FfmpegDir $FfmpegDir)) {
    $candidates = @($env:CAMTASIA_CLEANUP_FFMPEG, (Join-Path $repo 'tools\ffmpeg'))
    $onPath = Get-Command ffmpeg.exe -ErrorAction SilentlyContinue
    if ($onPath) { $candidates += (Split-Path $onPath.Source) }
    $FfmpegDir = $candidates | Where-Object { Test-FfmpegDir $_ } | Select-Object -First 1
}
if (-not $FfmpegDir) {
    throw @"
ffmpeg/ffprobe not found. Install it (for example:  winget install Gyan.FFmpeg ), or put ffmpeg.exe and ffprobe.exe in
tools\ffmpeg, or set CAMTASIA_CLEANUP_FFMPEG to the folder that holds them, then run this script again.
"@
}
if (-not (Get-Command uv -ErrorAction SilentlyContinue)) {
    throw 'uv was not found. Install it from https://docs.astral.sh/uv/ and run this script again.'
}

$driver = Join-Path $PSScriptRoot 'golden_driver.py'
$arguments = @('run', '--no-project', '--with', 'numpy', '--with', 'scipy', 'python', $driver,
               '--project', $Project, '--ffmpeg-dir', $FfmpegDir, '--out', $PSScriptRoot)
if ($Recording) { $arguments += @('--recording', $Recording) }

Write-Host "Project : $Project"
Write-Host "ffmpeg  : $FfmpegDir"
& uv @arguments
if ($LASTEXITCODE -ne 0) { throw "golden_driver.py failed (exit code $LASTEXITCODE)" }

Write-Host ''
Write-Host 'Golden files written to tests\golden. Run:  dotnet test --filter Parity'
