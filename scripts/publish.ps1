<#
.SYNOPSIS
  Publishes Camtasia Cleanup as a single self-contained win-x64 executable in .\publish

.DESCRIPTION
  One command:   .\scripts\publish.ps1

  ffmpeg.exe and ffprobe.exe are copied next to the app so it works without anything else installed. They are looked for
  in -FfmpegDir, $env:CAMTASIA_CLEANUP_FFMPEG, tools\ffmpeg, then PATH. If they cannot be found the app is still published
  and a warning says what the user will need to install (the app shows the same message at run time).

  Licensing: ffmpeg builds from gyan.dev are GPL. Redistributing the app together with them means following the GPL for
  ffmpeg. Use -NoFfmpeg to publish the app alone.
#>
[CmdletBinding()]
param(
    [string]$FfmpegDir,
    [switch]$NoFfmpeg,
    [string]$Output
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $Output) { $Output = Join-Path $repo 'publish' }

Write-Host "Publishing to $Output"
& dotnet publish (Join-Path $repo 'src\CamtasiaCleanup.App\CamtasiaCleanup.App.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -p:DebugSymbols=false `
    -o $Output
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit code $LASTEXITCODE)" }

if (-not $NoFfmpeg) {
    function Test-Dir([string]$d) { $d -and (Test-Path (Join-Path $d 'ffmpeg.exe')) -and (Test-Path (Join-Path $d 'ffprobe.exe')) }
    $candidates = @($FfmpegDir, $env:CAMTASIA_CLEANUP_FFMPEG, (Join-Path $repo 'tools\ffmpeg'))
    $onPath = Get-Command ffmpeg.exe -ErrorAction SilentlyContinue
    if ($onPath) { $candidates += (Split-Path $onPath.Source) }
    $found = $candidates | Where-Object { Test-Dir $_ } | Select-Object -First 1
    if ($found) {
        Copy-Item (Join-Path $found 'ffmpeg.exe') $Output -Force
        Copy-Item (Join-Path $found 'ffprobe.exe') $Output -Force
        Write-Host "Copied ffmpeg.exe and ffprobe.exe from $found"
    } else {
        Write-Warning "ffmpeg.exe / ffprobe.exe were not found, so they are NOT in the published folder. Users must install ffmpeg (winget install Gyan.FFmpeg) or you can re-run with -FfmpegDir."
    }
}

$exe = Join-Path $Output 'CamtasiaCleanup.exe'
Write-Host ''
Write-Host ("Done: {0} ({1:N1} MB)" -f $exe, ((Get-Item $exe).Length / 1MB))
