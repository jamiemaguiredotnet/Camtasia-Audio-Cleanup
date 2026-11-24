# Golden files

Produced by running the Python reference (`../../reference`) on a real sample project in `samples/` (see `TestPaths.cs`). Everything here except the driver scripts is generated from your own project and is **git-ignored**, so it is not in the repository: generate it before running the parity tests.

```powershell
.\make-golden.ps1
```

| File | What it is |
|---|---|
| `golden.json` | Kept intervals, pause cuts, noise mutes, declicked clicks, new segments, volume keyframes. Exact numbers. |
| `cleaned.wav` | The reference's cleaned audio (mono). |
| `cleaned.tscproj` | `edit.py`'s output project (before the cleaned WAV is added; that step is new in the .NET app). |
| `cutlist.csv`, `clicks.csv` | The reference's own CSVs (times rounded to 10 ms; the tests use `golden.json`). |
| `work/` | Scratch decode output. Not committed. |

The reference scripts are never edited; `golden_driver.py` runs patched *copies* (see `docs/deviations.md`):
`MANUAL_REMOVE` / `FLAG_ONLY` emptied, JSON dumps appended, audio extracted as mono.

The numpy / scipy / ffmpeg versions used are recorded in `golden.json` under `tools`.

The scipy vectors used by the DSP unit tests (`FilterTests.cs`) were generated separately with
`scipy.signal.butter(..., output='sos')`, `sosfilt` and `sosfiltfilt` and are pasted into the test source.
