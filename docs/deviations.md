# Deviations from the reference

This tool is a .NET port of a small Python reference (`reference/`, unmodified) extended to handle more real projects. This
file lists where it departs from the reference, or where the written brief and the reference disagreed, and why. Items 1-11 are
port decisions; 12-23 are additions that are **not in the reference**. Thresholds in the additions come from one speaker, one
microphone and a few projects; none has been tuned beyond that. When detection changes, `AnalysisVersion` is bumped so saved
analyses are redone.

## Where the brief and the reference disagree

**1. The band-pass filter is four biquads, not two.** The brief says "4th-order Butterworth band-pass as two cascaded biquads".
`declick.py` calls `scipy.signal.butter(4, [100, 1000], 'bp')`, where 4 is the order of the low-pass *prototype*; the band-pass
has twice the poles, which is **four** biquads. Two would be gentler and change the "voice band" measurement.
`Butterworth.BandPass` matches scipy's coefficients to 1e-9. (The 4th-order high-pass is two biquads.)

**2. The click test has a 120 ms branch.** The reference removes an island if `dur <= 30 or (dur <= 120 and spiky)`, so a spiky
island must also be 120 ms or shorter. The brief omitted that bound; the code is the spec and the port keeps it.

## Where the reference had a latent bug

**3. Envelope index to time.** Every index-to-seconds conversion goes through `index * hop / sampleRate` (no rounded constant),
so click times do not drift late in a long recording. Covered by regression tests.

**4. NumPy negative-index wraparound.** `edit.py` slices with `S0 + f_lo(a - 0.02)`; for a sound in the first frame of a clip
that starts at frame 0 this is `-1`, which NumPy reads as "from the end". The port clamps to zero.

## Decisions the brief left open

**5. Click detection runs once, on the heard render, after the noise mutes.** The reference ran `declick.py` on the *output*
timeline. Running all detection on the heard render is also what makes re-planning from a cache possible. Order: find noise
events and their dips, apply them to a copy of the signal, then run the declicker on that copy, so a sound is never both a
"mute" and a "click". Clicks inside a removed pause are dropped from the list. On the parity sample the declicker finds the
reference's 23 clicks exactly (0.000 ms difference) when given the reference's own rendered audio. The remaining differences are
islands within ~0.1 dB of the -64 dB threshold that the reference's 16-bit rounding decides; that artefact is not reproduced.
The parity test uses the brief's criteria: counts within ±3 and times within 5 ms.

**6. Two kinds of click, one label.** Quiet noise (a volume keyframe, "muted" in the reference) and declicker removals both show
as `click` in the UI and CSV. Internally they keep separate keys (`mute:`, `click:`) because only the first becomes a keyframe.

**7. CHECK replaces `MANUAL_REMOVE` and `FLAG_ONLY`.** The brief defines CHECK only as "isolated loud events (between two pauses
longer than 1 s)". Chosen values (`DetectionRules`): gap before and after > 1.0 s; length ≤ 1.5 s; peak ≥ -30 dB; clip start and
end count as pauses. CHECK items default to *kept*; ticking one treats it as not-speech, so the pause around it grows. The
"voiced" reason text uses the autocorrelation measure from `feat.py` (70-400 Hz).

**8. Scene duration is updated.** The reference left `scene.duration` at the old length. Camtasia recomputes it on load, but the
writer sets it to the real end so the file is consistent.

**9. The new audio source gets the next free id in the whole file** (`max(id) + 1`), because ids must stay unique and the
reference's choice collided with `timeline.id`.

**10. A lone `UnifiedMedia`.** The clip's own `mediaStart` / `mediaDuration` describe the whole recording; the visible part is in
its video and audio children. The writer wraps it in a new `StitchedMedia`. Confirmed against a real Camtasia file.

**11. Effects and animations are kept but not re-timed**, and a warning is shown. Re-timing them across arbitrary cuts is out of
scope.

## Additions (not in the reference)

**12. Swallows and quiet mouth noise.** The reference's rules cannot see bumps in the gaps between words that are below the -60 dB
"active" threshold, longer than the declicker's 150 ms limit, or too close to a word for a whole-frame volume dip.
`SwallowDetector` runs on the heard audio after the mutes and clicks are out. In gaps (more than 70 ms from speech) it finds
stretches above the gap's noise floor (at least -75 dB, or 9 dB above the gap median), 50 ms to 2 s long; each becomes a
removable row with 3 ms fades. Settings: "Remove swallows and quiet mouth noise" and "Swallow sensitivity" (default -68 dB,
range -75 to -45; the slider filters at plan time, so no re-analysis).

`DetectAtWordEdges` also looks at the first and last 300 ms of each speech event for a bump stuck to a word: a dip at least 12 dB
below both the word and the bump, a bump at least 10 dB below the word's peak and no quieter than -65 dB, and little energy above
2 kHz (which excludes final t, s, f, k bursts). Only the part from the dip outwards is removed (at most 45 ms past the word).
"Word-edge sensitivity" (default 18 dB, range 10-30) sets how far below the word the bump must be. A high-frequency bump after a
dip is listed as "possible lip smack next to a word", removed by default, and only when it is 6 dB further below the word than
the slider value. **Word endings were being cut** (a final "ks" of "six" looked like a lip smack), so such a bump is a candidate
only if it begins less than 20 ms inside the word's event or after it (`EdgeWordTailSeconds`). A few real word endings can
still be removed: check those rows. A quiet pitched decay at the end of a word is deliberately left alone.

**13. The original clip's Gain is set to 0 as well as the track flagged muted.** The brief mutes with
`trackAttributes[0].audioMuted = true`, but in Camtasia 2019 the original still played until its Gain was set to 0%. The writer
also sets the clip's `attributes.gain` to `0.0`, leaving the user's volume keyframes untouched so the original can be restored
by raising Gain. The cleaned audio clip keeps gain 1.0. The cause is inferred from a saved project, not reproduced.
`OutputVerifier` checks both.

**14. Several clips, several recordings, other tracks.** The reference handled one clip. This tool also cleans a first track of
several clips from different recordings, with b-roll, callouts and audio above. Built for a real 13-minute project and opened in
Camtasia 2019 (all clips and b-roll loaded; a copy with the cleaned audio on track 2 played). Camtasia 2019 turned out to need two
things, found by opening exports (undocumented): a stitched clip's **first piece must start at frame 0 of the recording** (a
trimmed clip's hidden head goes in the stitched clip's own `mediaStart`), or Camtasia silently drops that clip and every clip
after it; and the **cleaned audio must sit on track 2**, directly above the clips, or it stays silent.

- Each clip with sound is cleaned on its own, from its own recording and trim window. Settings apply to all clips; ticks belong
  to the clip shown. Each recording is decoded once.
- **Time removed from the first track is removed from the whole timeline** (a ripple delete), so later clips move earlier and
  every gap the user left keeps its length. Head and tail trims count as removed time.
- **Clips on other tracks follow.** A clip that plays a recording is cut where time was removed, so it can become several
  pieces. A callout, title or image is moved and shortened as one piece. A clip entirely inside removed time is dropped. Cuts
  are not avoided around b-roll.
- Clips on the first track without sound are carried like clips on other tracks.
- Screen changes are looked for in what is on screen (the recording of the topmost clip at each moment), not in the clip's own
  recording.
- Cleaned audio is one WAV per clip on the first track above the clips that is empty, or a new one, never on b-roll.
- A pause that spans a split is not one pause: each side follows its own head or tail rule. A clip with no speech is left as it
  is (a lone clip with no speech is an error).
- No preview video when the project has several recordings, audio-only clips or b-roll. The cut list gets a `clip` column;
  times are on the original project timeline.
- **Limits:** keyframes on b-roll are kept but not re-timed (warned); speed changes on first-track clips and overlapping
  first-track clips are refused.

**15. Mouse clicks and keyboard taps.** The reference only removes quiet noise (peak ≤ -30 dB, ≤ 150 ms, almost no voiced
energy). A mouse click (about -20 dB, with a ringing tail) or a run of keystrokes fails all three and stayed in. `TapDetector`
accepts a group only if every test passes:

- each keystroke jumps **20 dB or more within 10 ms** and falls **20 dB within 80 ms**; keystrokes up to **250 ms** apart are
  tried as one group (at most 1 s), and if that group is not alone, again in tighter groups **150 ms** apart;
- the loudest block is **-45 dB or more** (quieter belongs to the mouth-click rules);
- the group is **alone**: at least 80 ms of quiet before and after (25 dB below its peak, but between -58 and -50 dB);
- it is **not pitched**: strongest autocorrelation peak at 70-400 Hz below 0.45 (words measured 0.5-0.85, clicks 0.1-0.42);
  a run of three or more separate hits is allowed up to 0.55.

It runs after the mouth-click detector on audio with those clicks already out, so the reference's click list is untouched. A tap
is silenced with 3 ms fades and listed as "mouse click / keyboard tap"; the checkbox `RemoveTaps` switches it. While on, the
planner no longer counts a tap as speech, so a pause with a click in the middle is still one pause. Not found, on purpose: loud
typing that runs straight into speech, and clicks next to a word.

**16. Narration on separate audio clips, and recordings with two audio streams.** The reference assumed the narration is the
first audio stream of the first-track clip. A project recorded with the microphone **and** the desktop sound has two streams: the
video clips play the system stream and the microphone is a separate audio-only clip above, at its own position and offset. Cleaning
only the first-track clip put the narration on the wrong timing, left the originals audible (heard twice) and lost the system
sound.

Now `ClipModel.Companions` lists the audible (Gain not 0) audio-only clips on other tracks that overlap the clip and play either
its own recording or any Camtasia recording (`.trec`). Music and other files are left alone, and a clip set to Gain 0 is respected.
`ClipAudioRenderer` renders the clip's own stream **plus** each companion at its own timeline position, offset and stream
(Camtasia's `trackNumber`), applying a stitched companion's own volume keyframes (a plain audio clip's are not, and a warning
says so). Everything downstream works on that mix. In the output the companions are cut in step and set to Gain 0. The analysis
runs on the sum, but `HeardAudio.Stems` keeps the narration and the clip's own sound apart, and if both have content (peak above
-60 dBFS after cleaning) they are exported as two WAVs on tracks 2 and 3, cleaned identically. `OutputVerifier` refuses a project
in which one of these clips would still be heard. The window notes a layout like this and warns about any stretch the audio clips
do not cover.

Not handled: a companion outside the clip's window (a J-cut), a separate clip made of pieces of different recordings, and
different sample rates between streams (refused with a message).

**17. A word's own final "s" / "ks" after a closure joins the word.** The vowel of "six" stops, a closure of about 110 ms follows,
then 160 ms of "s" hiss at -47 dB. In the reference that hiss is a *noise* event, so it was silenced, and the pause after the word
began 0.2 s after the vowel, cutting through it. `WordTailDetector` (run right after the faithful `SpeechAnalyzer`) joins such an
event to the word before it when it is **80-300 ms**, **hissy** (more energy above 2 kHz than at 100-1000 Hz) and starts **at most
200 ms** after the word, never over another word. Other quiet events that closely follow speech are 10-40 ms clicks. A gulp
(low-frequency) is not a word ending and stays noise. The pause after the hiss is measured from its end, so a pause that falls
under 0.8 s is no longer shortened. A hiss that is really a mouth noise and fits these limits would now be kept.

**18. The microphone's copy of a played file is silenced.** When a file plays through the speakers during a recording, the
microphone hears it too, a little quieter and offset, so it ends up twice. `BleedDetector` (only for clips with both stems) finds
stretches where the system stream is audible (above -50 dBFS) for at least 1 s (gaps up to 0.5 s), the narration's 10 ms loudness
envelope follows the system's within ±1 s with correlation of at least 0.3, and block by block (100 ms) the narration is at least
10 dB below the played file. Each is a row, "microphone picking up the played file: narration silenced", on by default (setting
`SilenceMicBleed`). The silencing applies to the narration stem only. Speech as loud as the file is left alone, but speech more
than 10 dB under it that follows its loudness would be silenced too: untick the row. The limits come from one clip.

**19. A final "ch" / "sh" / "s" in the reference's click list is a word ending, not a click.** The declicker lists any unvoiced
island up to 150 ms quieter than -30 dB, which includes the "ch" of "speech". `WordTailDetector.MarkWordEndClicks` flags an entry
as `ClickIsland.WordEnd` when it lasts at least 60 ms, begins inside a speech event within 150 ms of the event's end, and is
clearly hissy (more than 10 dB more energy above 2 kHz than at 100-1000 Hz). The entry stays in the reference's click list (parity
unchanged) but the planner skips it. A real lip smack that is long, hissy and in the last 150 ms of a word would be kept.

**20. Inhales are CHECK rows, never removed automatically.** In the reference a breath's fate was chance (muted as noise, chopped
by the click detector, or kept as speech). `BreathDetector` finds, in a gap clear of speech by 40 ms plus the 30 ms window, a
stretch above -72 dB, 200 ms to 1.2 s long, peaking at -40 dB or lower, that **ends within 250 ms of the next word**. The planner
skips any mute, click or swallow that touches one (30 ms slop) and lists it as a CHECK row, "possible inhale", off by default. Pitch
is not tested: faint breaths and room hum score as pitched, and a real inhale was rejected for it. Position right before a word is
what marks it. Limits: some rows will be swallows; a very faint or noise-gated inhale is not found; a breath 250 ms or more
before the next word, or after the last word, is not flagged and the swallow rules may still remove it.

**21. Silence long quiet gaps between words (opt-in).** Learned from the author's own manual edits: every gap of 0.7 s or longer
that the tool left in was muted by hand, from about 50 ms after a word to about 20 ms before the next. `GapDetector` records every
gap between speech events of at least 0.7 s with how loud its middle gets (70 ms clear of each word, after the tool's own edits).
With the setting on (**off by default**), a gap is silenced with 3 ms fades from 50 ms after the previous word to 20 ms before the
next, when at least 0.7 s of it is still in the cleaned audio, its middle never rises above -55 dB, and an inhale inside it is left
out. Each gap is an unticked-able row. The silence is written into the WAV, so it is undone by re-exporting, not by dragging in
Camtasia. Off by default because it was learned from slide recordings; an IDE recording has long gaps with typing in them, so read the
rows first.

**22. Cursor settings of a wrapped clip follow Camtasia's own layout.** Cursor opacity could not be set in Camtasia on a cleaned
clip. Comparing project files, a clip Camtasia split itself keeps `cursorOpacity` 0 and `cursorScale` 1 on the stitched clip,
`default-cursor-opacity` in the stitched clip's metadata, and neither in the pieces. `ProjectWriter` now writes that layout. The
cause is inferred from the file difference and not confirmed by opening a re-export in Camtasia.

**23. A video with no sound: the voice-over audio clips are what gets cleaned.** A video imported on its own (an mp4) has no audio,
so the old rule "look for sound in first-track clips" failed with "None of the clips on the first track has audio". In
`CamtasiaProject.GetClips`, when no first-track clip has sound, the clips to clean are the audio-only clips (a plain `AMFile`, or a
`StitchedMedia` of audio pieces) on any track that play a Camtasia recording (`.trec`). Everything else, including the video, is
carried along (`GetOverlays`) and cut together with the audio. Audio that is not a `.trec` is never picked (it could be music); if
that is all there is, the error says so.

- **Model of a plain audio clip.** Camtasia keeps a cut audio clip as a `StitchedMedia` whose first piece begins at frame 0, the head
  hidden by the stitched clip's own `mediaStart`. A lone `AMFile` is read as that, and `ProjectWriter` wraps the pieces in a
  `StitchedMedia` laid out the same way (cursor settings 1, no cursor-opacity metadata).
- **Where things land.** The original voice-over is muted (Gain 0) in place. The cleaned audio goes on the first empty track, then
  directly above the first track as for every export. The video is split at the cuts and moved in step (`ApplyOverlay`, as for
  b-roll). A voice-over split into several plain clips on the first track is several clips (several tabs, one WAV each), cleaned
  independently; all their cuts shorten the video.
- **Limits.** A video past the end of the narration keeps its tail. Volume keyframes on a plain audio clip are not applied (warned).
  Overlapping voice-over clips are refused. No preview MP4.
- **Not verified in Camtasia 2019.** The export passes `OutputVerifier` and was read back; tests are in `SilentVideoLayoutTests`.

## Numeric details

- `filtfilt` follows `scipy.signal.sosfiltfilt` (odd extension, steady-state initial conditions), verified to 1e-9. The 70 Hz
  high-pass for the pause detector is causal `sosfilt`, as in `feat.py`.
- Audio is held as float (`int16 / 32768`) and written back with `round(x * 32768)`, so untouched samples round-trip bit-exactly.
  The reference scaled by 32767 and truncated, which differs by at most one LSB.
- Source sample positions use round-half-to-even like Python's `round`.
- Loudness is BS.1770-4 (libebur128 formulation); at 48 kHz it reproduces the standard's coefficients.

## How the golden files are produced

`tests/golden/golden_driver.py` runs the reference scripts from copies, so `reference/` is never edited. The copies differ in three
mechanical ways: `MANUAL_REMOVE` and `FLAG_ONLY` are emptied (replaced by CHECK, item 7) and a hard-coded import path is fixed;
a few lines dump internal variables as JSON so the tests compare exact numbers; and the recording's audio is extracted as **mono**,
because `feat.py` cannot process stereo (identical to the engine's channel mean for dual-mono recordings).

## Visual design

Colours, sizes, fonts and control templates live in `src/CamtasiaCleanup.App/Themes/Dark.xaml`; views reference them by key.
Choices the spec and `docs/mockup.png` did not pin down: derived shades for hover, pressed and links are marked "derived" in the
theme; screen-change and CHECK overlays use their colours at 28 % and 45 % opacity so the waveform stays visible; panel-heading
letter-spacing uses hair spaces (WPF has none); the title bar uses `DwmSetWindowAttribute` dark mode (file dialogs are Windows'
own and cannot be themed); the selection box is a pink 2 px outline with a 14 % fill, never narrower than 12 px; the waveform is
220 px high in 3 px bars; the font is Segoe UI Variable falling back to Segoe UI.
