# How Camtasia Cleanup works

Camtasia Cleanup reads a Camtasia project (`.tscproj`) of a narrated screen recording and writes a *new* project with the long
pauses shortened, mouth clicks and lip smacks gone, and the dead air at the start and end trimmed. The cuts are real clip
boundaries you can still drag. To do that it has to understand how a project is put together and what a pause or a click looks
like in the audio.

## Part 1: the project file

**It is JSON.** The tool reads it as a generic tree and edits only what it needs, so every field it does not understand is
written back exactly as it was (a test round-trips a project and compares every number and string).

**Time is in project frames.** `start`, `duration`, `mediaStart` and `mediaDuration` are whole numbers of *edit units* (the
project's `editRate`, typically 30 per second), not the recording's own frames. They must be integers: `1017.0` is not `1017` to
Camtasia.

**A clip is built from pieces.** A recording on the timeline is normally one `StitchedMedia` on the first track: a container of
`UnifiedMedia` segments, each pairing a video (`ScreenVMFile`) with an audio (`AMFile`). Splitting or deleting in Camtasia adds
and removes segments.

```
track 0
└─ StitchedMedia                    mediaStart = 1018, mediaDuration = 3695   ← the visible "window"
   ├─ parameters.volume.keyframes   (volume changes, in stitched-local frames)
   └─ medias
      ├─ UnifiedMedia   start 0     duration 923   video.mediaStart 0     audio.mediaStart 0
      ├─ UnifiedMedia   start 923   duration 368   video.mediaStart 991   audio.mediaStart 991
      └─ ...                                                    ↑ a jump in the recording = a cut was made here
```

- **Stitched-local** frames count along the stitched media from its first segment (`start`, `duration`).
- **Source** frames count along the original recording (`video.mediaStart`). If one segment ends at source frame 900 and the
  next starts at 991, those 91 frames were cut.
- `StitchedMedia.mediaStart` / `mediaDuration` is a **trim window**. Frames outside it are a head or tail *trim*: hidden but
  recoverable by dragging the clip edge. The tool keeps head and tail trims as trims.

**Volume is keyframes; mutes come in pairs.** `parameters.volume.keyframes` hold a `time` and a `value` (`1.0` full, `0.0`
silent). A sudden mute is two keyframes one frame apart (`1017 → 1.0`, `1018 → 0.0`, `1036 → 0.0`, `1037 → 1.0`). The tool reads
them as steps, moves them with the segments, and writes new mutes in the same paired form.

**A video with no sound.** A video imported on its own (an mp4) has no audio, so the voice-over is a separate audio clip from a
Camtasia recording, above the video or, once split, on the first track. When no first-track clip has sound of its own, the tool
cleans those audio clips and carries the video along like b-roll, cut at the same points. Music (audio that is not a Camtasia
recording) is never taken for narration. See `deviations.md` item 23.

**The output project.**

1. **The stitched media is rebuilt** from the kept frame ranges, laid end to end from frame 0 with fresh ids, each still pointing
   at its original source frames. The trim window is set around the kept speech.
2. **The cleaned audio is a new WAV** added to `sourceBin` and placed as one `AMFile` on **track 2**, directly above the clips
   (b-roll and callouts move up one track; Camtasia 2019 stayed silent when the audio sat above b-roll). A project with several
   clips gets one WAV per clip, and each later clip moves earlier by the time removed. When the narration is on separate audio
   clips *and* the clip has sound of its own, the two are cleaned and cut identically but written as `-narration` and `-system`
   WAVs on tracks 2 and 3 (items 14, 16).
3. **The original audio is silenced twice**: `trackAttributes[0].audioMuted = true` and the clip's `attributes.gain = 0.0`. The
   track flag alone was not honoured by Camtasia 2019 (item 13).
4. **Every `id` stays unique** (new ids start above the largest in the file).

A separate WAV, rather than volume keyframes, is needed because removing a click with a 3 ms fade is a sample-level edit and a
keyframe acts on whole 1/30 s frames. On every export the tool checks segments are contiguous and inside the recording, times
are whole numbers, ids are unique, and audio and video are the same length, and it refuses to write a project that fails.

## Part 2: finding what to cut

**Step 0: hear the clip as the timeline plays it.** The tool renders the audio *as heard on the timeline*: it walks the trim
window frame by frame, takes each frame's slice of the recording from the segment's source position, and applies the volume at
that frame. A cough you already muted in Camtasia is silent in this render and is never analysed. All detection runs on it.

**Rule 1: speech, noise and pauses.** The audio is high-passed at 70 Hz and measured in 30 ms frames every 10 ms. A frame is
*active* above **-60 dBFS**. Runs of active frames less than **60 ms** apart are joined. A joined run is *noise* if it is short
(**≤ 0.12 s**) and quiet (peak **≤ -35 dB**), or never rises above **-45 dB**; everything else is *speech*. A *pause* is the gap
between speech events.

**Rule 2: shortening a pause.** Pauses **longer than 0.8 s** are cut down, keeping **0.2 s after** the last word and **0.2 s
before** the next. Shorter pauses are the natural beat between sentences and are left alone. The start of the clip is trimmed to
**0.2 s before the first word** and the end to **0.5 s after the last**. Cuts snap to whole frames, and a cut under 0.1 s is
skipped.

**Rule 3: never cut something moving on screen.** The video is decoded at 10 fps, 480 px wide, greyscale. A frame is *moving* if
more than **0.3 %** of its pixels changed by more than **12 grey levels**. Inside a pause, anywhere something moves is protected
from **0.2 s before** to **0.5 s after**, and the pause is cut around it (shown as "screen change kept"). The 10 fps resampling
makes this independent of the recording's variable frame rate.

**Rule 4: mouth clicks and lip smacks.**

- *Quiet noise events* (Rule 1, outside speech) are silenced with a volume dip from 20 ms before to 30 ms after, unless the
  dip's one-frame ramps would touch speech.
- *Small clicks beside or between words* come from a finer detector working in **2 ms** slices. An *island* is sound above
  **-64 dB**; two islands are separate if at least **16 ms** of quiet lies between them. An island is left alone (probably
  speech) if it is longer than **150 ms**, has more than **12 ms** of energy above **-42 dB** in the **100-1000 Hz** voice band,
  peaks above **-30 dB**, or is longer than **30 ms** and not spiky in the high band. One that passes is removed if it is
  **≤ 30 ms**, or **≤ 120 ms** and spiky above 2 kHz. Steady "h" and "s" breaths are deliberately not touched.
- Removal fades to zero over **3 ms**, holds silence across the island, and fades back up over 3 ms.
- *Mouse clicks and keyboard taps* are the loud cousins the rules above skip. A tap jumps **20 dB or more within 10 ms** and
  falls **20 dB within 80 ms**; keystrokes up to 250 ms apart form a group. The group must have at least 80 ms of quiet on both
  sides and no pitch. It is removed with the same fades and listed as "mouse click / keyboard tap" (item 15).
- *Swallows and quiet mouth noise* in the gaps, and at the edges of words, have their own detector with two sensitivity sliders
  (item 12). A word's own final "s", "ks" or "ch" is kept as part of the word (items 17, 19).

**Rule 5: CHECK, what only a person can decide.** A cough and a single wanted word look alike: a short loud burst with silence
around it. Any speech event with more than **1 s** of pause before and after, at most **1.5 s** long and louder than **-30 dB**
is listed as a **CHECK** row, kept unless you tick it. The start and end of the clip count as pauses.

**Rule 6: inhales are listed, never removed for you.** An inhale is a steady quiet sound above **-72 dB**, **0.2 to 1.2 s** long,
never above **-40 dB**, in a gap and **ending within 0.25 s of the next word**. It is protected from the click, mute and swallow
rules and listed as a CHECK row, "possible inhale". Ticking it silences it with 3 ms fades. A breath inside a pause that is cut
goes with the pause (item 20).

**Rule 7: long quiet gaps (optional, off by default).** With *Silence long gaps between words* ticked, a gap of **0.7 s or more**
that is still in the cleaned audio is silenced from 50 ms after one word to 20 ms before the next, if its middle never rises
above **-55 dB**. Louder gaps (typing, a quiet remark, a played file) are left for you. Off by default because the rule was
learned from slide-deck recordings, and an IDE recording has long gaps with typing in them (item 21).

## Part 3: turning decisions into an edit

1. Pauses become holes; the kept ranges between them are converted to whole frames, rounding starts down and ends up so no
   speech is clipped.
2. The kept ranges are intersected with the original segments to give the new segment list.
3. Volume (your mutes plus the tool's noise dips) is carried to the new positions.
4. The cleaned audio is the heard render with the dips and click fades applied, cut to the kept ranges and joined. Its length
   must match the clip within 10 ms or the export stops.
5. A **cut list** CSV records every action with its time on the **original** timeline.
6. An optional **preview MP4** converts the recording to constant 30 fps once, cuts each segment in its own ffmpeg run (one big
   filter graph ran out of memory), joins them without re-encoding, adds the cleaned audio, and checks that video and audio
   last the same to within one frame.

**Why re-planning is instant.** Decoding and measuring do not depend on your settings, so they are done once and cached, keyed by
a hash of the project, the recording and the analysis version. Moving a slider or ticking a row only redoes steps 1-3.
