# Camtasia Cleanup

A Windows desktop app that removes long pauses, mouth clicks, lip smacks, swallows, and loud mouse clicks and keyboard taps
from a Camtasia project. It writes a **new** project (`<name>-cleaned.tscproj`) that opens in Camtasia with the edits already
applied. Your project and recording are never modified.

![Camtasia Cleanup after analysing a clip](docs/screenshots/1-analysed-original.png)

## Status

It works on the author's own screen-recorded course videos, in **Camtasia 2019** (project version 19.0). Other Camtasia versions
are untested.

- The detection thresholds were tuned on one speaker, one microphone and one room. Treat them as defaults: another voice may
  need the sliders moved or a row unticked.
- Audio playback inside the app (Space, row audition) has not been exercised by the author.
- The silent-video layout (below) passes the tool's own checks but has not been opened in Camtasia yet.

## Install and run

You need the **.NET 9 SDK** and **ffmpeg + ffprobe** (for example `winget install Gyan.FFmpeg`). The app looks for ffmpeg in
the folder named by `CAMTASIA_CLEANUP_FFMPEG`, then next to the exe, then in `tools\ffmpeg`, then on `PATH`.

```powershell
dotnet build
dotnet run --project src/CamtasiaCleanup.App
.\scripts\publish.ps1          # single-file build (-NoFfmpeg to skip copying ffmpeg next to it)
```

## Using the app

1. **Open project…** (or drag a `.tscproj` onto the window). If the recording has moved, **Locate recording…** appears.
2. **Analyse.** The slow part (decoding, measuring levels) runs once and is cached under `%LOCALAPPDATA%\CamtasiaCleanup\cache`.
3. Move the sliders or tick/untick rows under **Actions**. Re-planning is instant. Selecting a row boxes it on the waveform and
   plays it.
4. Flip **Original / Cleaned** to see and hear the result.
5. **Export cleaned project** writes `<name>-cleaned.tscproj` and `<name>-cleaned-audio.wav`, plus an optional cut-list CSV and
   preview MP4.

![The same clip in the Cleaned view](docs/screenshots/2-cleaned-view.png)

A project this tool already wrote cannot be opened again; open the original instead.

## What it removes

| Setting | What it does | Default |
|---|---|---|
| Shorten pauses longer than | Cuts a pause down to the "keep" margins either side of speech | 0.8 s |
| Keep after / before speech | Breathing room left around words | 0.2 s each |
| Protect screen changes | Leaves a pause alone while something on screen is moving | on |
| Trim start and end | Removes dead air at the very start and end | on |
| Remove mouth clicks and lip smacks | The quiet ones | on |
| Remove mouse clicks and keyboard taps | Loud, sharp, short sounds that sit alone in quiet | on |
| Remove swallows and quiet mouth noise | With **Swallow sensitivity** and **Word-edge sensitivity** sliders | on |
| Flag isolated loud sounds | Coughs and one-word sounds are listed as CHECK and kept unless you tick them | on |
| (same checkbox) Inhales | Listed as CHECK ("possible inhale"), never removed for you | on |
| Silence long gaps between words | Silences a still-long gap that is really quiet | **off** |

Every edit is a row under **Actions** with its time, length, type and reason. Untick anything you disagree with. Word endings
("six", "speech") are protected from the click rules, but check the "possible lip smack next to a word" rows if you hear a word
clipped. How each rule works: [docs/how-it-works.md](docs/how-it-works.md).

## Project layouts it handles

- **One or several clips on the first track**, from one or several recordings, with b-roll and callouts above. One tab per
  clip; one export writes one project and one cleaned WAV per clip (`-cleaned-audio-1.wav`, …). Time removed from the first
  track is removed from every track, like a ripple delete. Clips on the first track must not overlap.
- **Narration on separate audio clips** (microphone and desktop sound recorded as two streams). The cleaned audio is built from
  what you hear, with each clip at its own timing, and the separate clips are muted (Gain 0) in the output. If both the
  narration and the clip's own sound have content, you get `-cleaned-audio-narration.wav` and `-cleaned-audio-system.wav` on
  two tracks. When a played file is also picked up by the microphone, that copy is silenced in the narration.
- **A video with no sound, and the voice-over as a separate audio clip** (an mp4 imported on its own). The voice-over audio
  clips from a Camtasia recording (`.trec`) are cleaned, above the video or split on the first track, and the video is cut at
  the same points. Music is never treated as narration. No preview MP4 for this layout.

In the output, the original clip is muted (Gain 0) and the cleaned audio is a new clip on the track directly above the clips,
with other tracks moved up one. Camtasia 2019 only plays it there. Details and Camtasia's requirements:
[docs/deviations.md](docs/deviations.md) (items 14, 16, 23).

## Test

```powershell
dotnet test
```

Some tests, and the parity tests against the Python reference, need real projects and recordings. Those are client work and are
**not in this repository** (`samples\` and `tests\golden\cleaned.*` are git-ignored), so they are skipped on a fresh clone, each
with a reason. To run them, put a project of your own in `samples\` under the names in
`tests\CamtasiaCleanup.Tests\TestPaths.cs`, then:

```powershell
.\tests\golden\make-golden.ps1    # runs the Python reference with uv; writes tests\golden\*
dotnet test --filter Parity
```

## Environment variables

| Variable | Effect |
|---|---|
| `CAMTASIA_CLEANUP_FFMPEG` | Folder holding `ffmpeg.exe` and `ffprobe.exe` |
| `CAMTASIA_CLEANUP_NO_AUDIO=1` | Selecting a row or pressing play makes no sound (for driving the app where sound must stay off) |
| `CAMTASIA_CLEANUP_SAMPLE_RECORDING` | Recording path for the parity tests, if different from the one stored in the project |
| `CAMTASIA_CLEANUP_FULL_PROJECT=1` | Runs the slow whole-project export test |

## Layout

```
src/CamtasiaCleanup.Engine/   no WPF references: Dsp, Audio, Project, Analysis, Planning, Rendering, Export, Media, Session
src/CamtasiaCleanup.App/      WPF: main window, timeline control, dark theme
tests/CamtasiaCleanup.Tests/  xUnit
tests/golden/                 Python reference driver + golden outputs
reference/                    the Python reference this was ported from (unmodified)
docs/                         how-it-works.md, deviations.md
scripts/                      publish.ps1
```

The engine can be used without the app:

```csharp
var session = CleanupSession.Open(@"C:\path\clip.tscproj");   // throws UnsupportedProjectException if it can't be cleaned
await session.AnalyzeAsync(new Progress<Progress>(p => Console.WriteLine(p.Stage)));   // slow, cached
var plan = session.PlanProject(PlanSettings.Default);                                   // instant
var result = await session.ExportAsync(plan, new ExportOptions());
```

## Licence

MIT, see `LICENSE`. ffmpeg is a separate program with its own licence.
