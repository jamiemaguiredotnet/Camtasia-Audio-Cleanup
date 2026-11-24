using System.Globalization;
using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Project;

namespace CamtasiaCleanup.Engine.Planning;

/// <summary>
/// Turns an analysis plus the user's settings into an edit. Port of the planning half of <c>edit.py</c>. This is pure
/// arithmetic on cached analysis data (no decoding, no I/O), so re-planning after a settings change is instant.
/// </summary>
public static class EditPlanner
{
    public static string CheckKey(CheckCandidate c) => $"check:{c.Start.ToString("F3", CultureInfo.InvariantCulture)}";
    public static string MuteKey(NoiseMute m) => $"mute:{m.Start.ToString("F3", CultureInfo.InvariantCulture)}";
    public static string ClickKey(ClickIsland c) => $"click:{c.SampleStart}";
    public static string SwallowKey(ClickIsland c) => $"swallow:{c.SampleStart}";
    public static string TapKey(ClickIsland c) => $"tap:{c.SampleStart}";
    public static string BreathKey(ClickIsland c) => $"breath:{c.SampleStart}";
    public static string GapKey(QuietGap g) => $"gap:{g.Start.ToString("F3", CultureInfo.InvariantCulture)}";
    public static string BleedKey(BleedSpan b) => $"bleed:{b.Start.ToString("F3", CultureInfo.InvariantCulture)}";

    /// <summary>A speech event this close to a tap (or inside it) is the tap itself: the detector's own -62 dB cut-off and the 30 ms analysis window differ a little.</summary>
    private const double TapSlopSeconds = 0.1;

    /// <summary>A plan that changes nothing: used for a clip with no speech in a project of several clips.</summary>
    public static EditPlan Unchanged(ClipModel clip)
    {
        int total = clip.TotalFrames;
        return new EditPlan
        {
            Clip = clip,
            Settings = PlanSettings.Default,
            Kept = [new KeptRange(0, total, 0)],
            Segments = clip.Segments.Select(s => new NewSegment(s, s.Start, s.Duration, s.VideoMediaStart, s.AudioMediaStart)).ToList(),
            OldWindowStart = clip.MediaStart,
            OldWindowEnd = clip.MediaStart + clip.MediaDuration,
            NewMediaStart = clip.MediaStart,
            NewMediaDuration = clip.MediaDuration,
            NewTotalFrames = total,
            Volume = clip.PerFrameVolume(),
            Actions = [],
            ActiveMutes = [],
            ActiveClicks = [],
            Unchanged = true,
        };
    }

    /// <param name="moving">
    /// Whether the picture is changing at a moment, in seconds into the clip's trim window. Leave null to use the clip's own
    /// recording (<paramref name="motion"/>); a project with b-roll above the clip supplies one that looks at what is on screen.
    /// </param>
    public static EditPlan Plan(ClipModel clip, AudioAnalysis audio, MotionAnalysis? motion, PlanSettings settings, PlanOverrides? overrides = null, Func<double, bool>? moving = null)
    {
        overrides ??= new PlanOverrides();
        int rate = clip.EditRate, s0 = clip.MediaStart, total = clip.TotalFrames;
        double length = audio.Length;
        var actions = new List<EditAction>();

        // CHECK items the user ticked are treated as not-speech, exactly like the reference's MANUAL_REMOVE did.
        // Mouse clicks and keyboard taps that will be silenced are not speech either: a pause with a click in the middle is
        // still a pause, and is not flagged as an isolated loud sound.
        var tapsOn = settings.RemoveTaps ? audio.Taps.Where(t => overrides.IsIncluded(TapKey(t), ActionKind.Click)).ToList() : [];
        bool IsTap(double start, double end) => tapsOn.Any(t => start >= t.Start - TapSlopSeconds && end <= t.End + TapSlopSeconds);

        // An inhale is never removed by the click, mute or swallow rules (they used to chop one up): it is listed as a CHECK
        // row below and goes only if ticked. Anything those rules found inside or touching one belongs to the breath.
        double slop = DetectionRules.BreathSlopSeconds;
        bool InBreath(double start, double end) => audio.Breaths.Any(b => end >= b.Start - slop && start <= b.End + slop);

        var checks = (settings.FlagChecks ? audio.Checks : []).Where(c => !IsTap(c.Start, c.End)).ToList();
        var removed = new HashSet<double>(checks.Where(c => overrides.IsIncluded(CheckKey(c), ActionKind.Check)).Select(c => c.Start));
        var speech = audio.Speech.Select((ev, i) => (Index: i, Ev: ev)).Where(x => !removed.Contains(x.Ev.Start) && !IsTap(x.Ev.Start, x.Ev.End)).ToList();
        if (speech.Count == 0) throw new NoSpeechException();

        foreach (var c in checks)
        {
            string key = CheckKey(c);
            bool remove = overrides.IsIncluded(key, ActionKind.Check);
            string why = c.Voicing >= CheckDetector.VoicedThreshold
                ? "isolated loud voiced sound, kept: check it is a wanted word"
                : "isolated loud sound, kept: possibly a cough or throat clear";
            actions.Add(new EditAction(key, ActionKind.Check, c.Start, c.End, remove ? "isolated loud sound, removed at your request" : why, remove, c.PeakDb));
        }

        bool Moving(double t)
        {
            if (!settings.ProtectScreenChanges) return false;
            if (moving is not null) return moving(t);
            if (motion is null) return false;
            var src = clip.TimelineToSourceSeconds(t);
            return src is not null && motion.IsMoving(src.Value);
        }

        // ---- head and tail ---------------------------------------------------------------------------------
        double startKeepRaw = Math.Max(0.0, speech[0].Ev.Start - settings.KeepBefore);
        double endKeepRaw = Math.Min(length, speech[^1].Ev.End + DetectionRules.EndPadSeconds);
        bool trimStart = false, trimEnd = false;
        if (settings.TrimStartEnd)
        {
            if (startKeepRaw > 0.01)
            {
                trimStart = overrides.IsIncluded("trim:start", ActionKind.Trim);
                actions.Add(new EditAction("trim:start", ActionKind.Trim, 0, startKeepRaw, "trimmed start: lead-in noise before first word", trimStart));
            }
            if (endKeepRaw < length - 0.01)
            {
                trimEnd = overrides.IsIncluded("trim:end", ActionKind.Trim);
                actions.Add(new EditAction("trim:end", ActionKind.Trim, endKeepRaw, length, "trimmed end: trailing silence + clicks after last word (drag clip end to restore)", trimEnd));
            }
        }
        double startKeep = trimStart ? startKeepRaw : 0.0;
        double endKeep = trimEnd ? endKeepRaw : length;

        // ---- pauses ----------------------------------------------------------------------------------------
        var keep = new List<(double A, double B)>();
        double cur = startKeep;
        for (int k = 0; k < speech.Count - 1; k++)
        {
            double e = speech[k].Ev.End, s = speech[k + 1].Ev.Start;
            if (s - e <= settings.PauseThreshold) continue;

            // Always keep the tail of the last word and the lead-in of the next, plus anything moving on screen.
            var windows = new List<(double A, double B)> { (e, e + settings.KeepAfter) };
            double t = e;
            while (t < s)
            {
                if (Moving(t))
                {
                    double t2 = t;
                    while (t2 < s && Moving(t2)) t2 += DetectionRules.MotionStepSeconds;
                    windows.Add((Math.Max(e, t - DetectionRules.MotionPreSeconds), Math.Min(s, t2 + DetectionRules.MotionPostSeconds)));
                    t = t2;
                }
                else t += DetectionRules.MotionStepSeconds;
            }
            windows.Add((s - settings.KeepBefore, s));

            var sorted = windows.OrderBy(w => w.A).ThenBy(w => w.B).ToList();
            var merged = new List<(double A, double B)>();
            foreach (var w in sorted)
            {
                if (merged.Count > 0 && w.A <= merged[^1].B) merged[^1] = (merged[^1].A, Math.Max(merged[^1].B, w.B));
                else merged.Add(w);
            }

            // Whatever lies between two kept windows is removed.
            int hole = 0;
            for (int i = 0; i + 1 < merged.Count; i++)
            {
                double a1 = merged[i].B, b0 = merged[i + 1].A;
                if (b0 - a1 < DetectionRules.MinHoleSeconds) continue;
                string key = $"cut:{speech[k].Index}.{hole++}";
                bool on = overrides.IsIncluded(key, ActionKind.Cut);
                string gap = Math.Round(s - e, 2).ToString("0.##", CultureInfo.InvariantCulture);
                string why = $"pause (was {gap}s{(merged.Count > 2 ? ", screen change kept" : "")})";
                actions.Add(new EditAction(key, ActionKind.Cut, a1, b0, why, on));
                if (on) { keep.Add((cur, a1)); cur = b0; }
            }
        }
        keep.Add((cur, endKeep));

        // ---- seconds -> stitched frames --------------------------------------------------------------------
        int FLo(double t) => (int)Math.Floor(t * rate + 1e-6);
        int FHi(double t) => (int)Math.Ceiling(t * rate - 1e-6);

        int a0 = s0 + FLo(startKeep), b1 = s0 + FHi(endKeep);
        var keepS = new List<(int A, int B)> { (0, a0) };
        foreach (var (a, b) in keep)
        {
            int fa = s0 + FLo(a), fb = s0 + FHi(b);
            fa = Math.Max(fa, keepS[^1].B);
            if (fb > fa)
            {
                if (fa == keepS[^1].B) keepS[^1] = (keepS[^1].A, fb);
                else keepS.Add((fa, fb));
            }
        }
        if (b1 < total)
        {
            if (keepS[^1].B >= b1) keepS[^1] = (keepS[^1].A, total);
            else keepS.Add((b1, total));                    // tail kept as a trim, so it can be dragged back
        }

        var kept = new List<KeptRange>();
        int pos = 0;
        foreach (var (a, b) in keepS)
        {
            if (b <= a) continue;
            kept.Add(new KeptRange(a, b, pos));
            pos += b - a;
        }

        // ---- rebuilt segments ------------------------------------------------------------------------------
        var segments = new List<NewSegment>();
        foreach (var r in kept)
            foreach (var seg in clip.Segments)
            {
                int a = Math.Max(r.OldStart, seg.Start), b = Math.Min(r.OldEnd, seg.End);
                if (b <= a) continue;
                segments.Add(new NewSegment(seg, r.NewStart + (a - r.OldStart), b - a,
                    seg.VideoMediaStart + (a - seg.Start), seg.AudioMediaStart + (a - seg.Start)));
            }

        int NewPos(int oldFrame)
        {
            foreach (var r in kept)
                if (oldFrame >= r.OldStart && oldFrame < r.OldEnd) return r.NewStart + (oldFrame - r.OldStart);
            throw new InvalidOperationException($"Frame {oldFrame} was not kept; the plan is inconsistent.");
        }
        int newMediaStart = NewPos(a0);
        int newMediaEnd = NewPos(b1 - 1) + 1;

        // ---- volume: the user's own mutes + noise events we silence ----------------------------------------
        var isKept = new bool[total];
        foreach (var r in kept) for (int f = r.OldStart; f < r.OldEnd && f < total; f++) isKept[f] = true;

        var vol = clip.PerFrameVolume();
        var activeMutes = new List<NoiseMute>();
        if (settings.RemoveClicks)
        {
            foreach (var m in audio.Mutes.Where(m => !InBreath(m.Start, m.End)))
            {
                int fa = Math.Clamp(m.FrameStart, 0, total), fb = Math.Clamp(m.FrameEnd, 0, total);
                bool effective = false;
                for (int f = Math.Max(fa, a0); f < Math.Min(fb, b1); f++) if (isKept[f]) { effective = true; break; }
                if (!effective) continue;
                string key = MuteKey(m);
                bool on = overrides.IsIncluded(key, ActionKind.Click);
                actions.Add(new EditAction(key, ActionKind.Click, m.Start, m.End, $"mouth click / lip smack ({m.PeakDb.ToString("0", CultureInfo.InvariantCulture)} dB)", on, m.PeakDb));
                if (!on) continue;
                for (int f = fa; f < fb; f++) vol[f] = 0.0;
                activeMutes.Add(m);
            }
        }

        // ---- clicks found by the declicker -----------------------------------------------------------------
        var activeClicks = new List<ClickIsland>();
        if (settings.RemoveClicks)
        {
            foreach (var c in audio.Clicks.Where(c => !c.WordEnd && !InBreath(c.Start, c.End)))   // the end of a word is not a click; a piece of a breath is not either
            {
                int fa = s0 + FLo(c.Start), fb = s0 + FHi(c.End);
                bool effective = false;
                for (int f = Math.Max(fa, a0); f < Math.Min(Math.Max(fb, fa + 1), b1) && f < total; f++) if (isKept[f]) { effective = true; break; }
                if (!effective) continue;
                string key = ClickKey(c);
                bool on = overrides.IsIncluded(key, ActionKind.Click);
                actions.Add(new EditAction(key, ActionKind.Click, c.Start, c.End,
                    $"mouth click / lip smack ({c.PeakDb.ToString("0", CultureInfo.InvariantCulture)} dB, {c.LengthMs.ToString("0", CultureInfo.InvariantCulture)} ms)", on, c.PeakDb));
                if (on) activeClicks.Add(c);
            }
        }

        // ---- mouse clicks and keyboard taps ------------------------------------------------------------------
        // Removed like clicks (sample range, 3 ms fades). A tap inside a pause that is cut simply disappears with it, so only
        // the ones that stay in the cleaned audio are listed.
        if (settings.RemoveTaps)
        {
            foreach (var c in audio.Taps)
            {
                int fa = s0 + FLo(c.Start), fb = s0 + FHi(c.End);
                bool effective = false;
                for (int f = Math.Max(fa, a0); f < Math.Min(Math.Max(fb, fa + 1), b1) && f < total; f++) if (isKept[f]) { effective = true; break; }
                if (!effective) continue;
                string key = TapKey(c);
                bool on = overrides.IsIncluded(key, ActionKind.Click);
                actions.Add(new EditAction(key, ActionKind.Click, c.Start, c.End,
                    $"mouse click / keyboard tap ({c.PeakDb.ToString("0", CultureInfo.InvariantCulture)} dB, {c.LengthMs.ToString("0", CultureInfo.InvariantCulture)} ms)", on, c.PeakDb));
                if (on) activeClicks.Add(c);
            }
        }

        // ---- swallows and other quiet mouth noise between words ---------------------------------------------
        // They are removed exactly like clicks (sample range, 3 ms fades), so they share the active list.
        if (settings.RemoveSwallows)
        {
            foreach (var c in audio.Swallows.Where(c => !InBreath(c.Start, c.End)))
            {
                bool atWord = c.BelowWordDb is not null;
                // A possible smack (high-frequency, could be a final t or s) must be 6 dB further below the word than a
                // plain swallow, because a final t, s or k looks similar. Still removed by default, but listed so it can be unticked.
                double drop = settings.EdgeSwallowDropDb + (c.Review ? DetectionRules.EdgeReviewExtraDropDb : 0);
                if (atWord ? c.BelowWordDb < drop : c.PeakDb < settings.SwallowThresholdDb) continue;

                int fa = s0 + FLo(c.Start), fb = s0 + FHi(c.End);
                bool effective = false;
                for (int f = Math.Max(fa, a0); f < Math.Min(Math.Max(fb, fa + 1), b1) && f < total; f++) if (isKept[f]) { effective = true; break; }
                if (!effective) continue;
                string key = SwallowKey(c);
                const ActionKind kind = ActionKind.Click;                                // on by default; untick if it is really a word ending
                bool on = overrides.IsIncluded(key, kind);
                string what = c.Review ? "possible lip smack next to a word"
                            : atWord ? "swallow next to a word" : "swallow / quiet mouth noise";
                actions.Add(new EditAction(key, kind, c.Start, c.End,
                    $"{what} ({c.PeakDb.ToString("0", CultureInfo.InvariantCulture)} dB, {c.LengthMs.ToString("0", CultureInfo.InvariantCulture)} ms)", on, c.PeakDb));
                if (on) activeClicks.Add(c);
            }
        }

        // ---- inhales -------------------------------------------------------------------------------------------
        // Kept by default and listed as CHECK rows; ticking one silences it like a click (sample range, 3 ms fades).
        // Only the ones that stay in the cleaned audio are listed: a breath inside a pause that is cut goes with it.
        if (settings.FlagChecks)
        {
            foreach (var c in audio.Breaths)
            {
                int fa = s0 + FLo(c.Start), fb = s0 + FHi(c.End);
                bool effective = false;
                for (int f = Math.Max(fa, a0); f < Math.Min(Math.Max(fb, fa + 1), b1) && f < total; f++) if (isKept[f]) { effective = true; break; }
                if (!effective) continue;
                string key = BreathKey(c);
                bool on = overrides.IsIncluded(key, ActionKind.Check);
                string detail = $"{c.PeakDb.ToString("0", CultureInfo.InvariantCulture)} dB, {c.LengthMs.ToString("0", CultureInfo.InvariantCulture)} ms";
                actions.Add(new EditAction(key, ActionKind.Check, c.Start, c.End,
                    on ? $"inhale, removed at your request ({detail})" : $"possible inhale, kept: tick it to remove ({detail})", on, c.PeakDb));
                if (on) activeClicks.Add(c);
            }
        }

        // ---- long quiet gaps between words ---------------------------------------------------------------------
        // Opt-in (SilenceGaps). Silenced like a click (sample range, 3 ms fades), so it uses the same proven path and is a row the
        // user can untick. A gap only counts if the cleaned audio still holds at least 0.7 s of it (a pause that was shortened is
        // not a long gap any more), and only if its middle is really quiet: typing, a mouse click, a quiet word or a played file
        // make it louder, and those are left for a person to judge. An inhale inside it is left out of the silence, so it stays a CHECK row.
        if (settings.SilenceGaps)
        {
            foreach (var g in audio.Gaps)
            {
                if (g.PeakDb > DetectionRules.GapMaxPeakDb) continue;
                int fa = s0 + FLo(g.Start), fb = s0 + FHi(g.End), keptFrames = 0;
                for (int f = Math.Max(fa, a0); f < Math.Min(fb, b1) && f < total; f++) if (isKept[f]) keptFrames++;
                double keptSeconds = (double)keptFrames / rate;
                if (keptSeconds < DetectionRules.GapMinSeconds) continue;

                double from = g.Start + DetectionRules.GapAfterWordSeconds, to = g.End - DetectionRules.GapBeforeWordSeconds;
                var pieces = new List<(double A, double B)> { (from, to) };
                foreach (var br in audio.Breaths.Where(br => br.End >= from - slop && br.Start <= to + slop))
                {
                    var next = new List<(double A, double B)>();
                    foreach (var (a, b) in pieces)
                    {
                        if (br.End + slop <= a || br.Start - slop >= b) { next.Add((a, b)); continue; }
                        if (br.Start - slop > a) next.Add((a, br.Start - slop));
                        if (br.End + slop < b) next.Add((br.End + slop, b));
                    }
                    pieces = next;
                }
                pieces = pieces.Where(p => p.B - p.A >= 0.05).ToList();
                if (pieces.Count == 0) continue;

                string key = GapKey(g);
                bool on = overrides.IsIncluded(key, ActionKind.Click);
                actions.Add(new EditAction(key, ActionKind.Click, g.Start, g.End,
                    $"silence in a long gap between words ({keptSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s kept, quiet: {g.PeakDb.ToString("0", CultureInfo.InvariantCulture)} dB)", on, g.PeakDb));
                if (!on) continue;
                int sr = audio.SampleRate;
                foreach (var (a, b) in pieces)
                    activeClicks.Add(new ClickIsland(a, b, (b - a) * 1000.0, g.PeakDb, 0, 0, (int)Math.Round(a * sr), (int)Math.Round(b * sr)));
            }
        }

        // ---- the microphone hearing the played file ----------------------------------------------------------
        // Silenced in the narration only (see CleanedAudio), so the played file is heard once, from its own track.
        var activeBleed = new List<BleedSpan>();
        if (settings.SilenceMicBleed)
        {
            foreach (var b in audio.Bleed)
            {
                int fa = s0 + FLo(b.Start), fb = s0 + FHi(b.End);
                bool effective = false;
                for (int f = Math.Max(fa, a0); f < Math.Min(Math.Max(fb, fa + 1), b1) && f < total; f++) if (isKept[f]) { effective = true; break; }
                if (!effective) continue;
                string key = BleedKey(b);
                bool on = overrides.IsIncluded(key, ActionKind.Click);
                actions.Add(new EditAction(key, ActionKind.Click, b.Start, b.End,
                    $"microphone picking up the played file ({(b.SystemDb - b.NarrationDb).ToString("0", CultureInfo.InvariantCulture)} dB below it): narration silenced", on, b.NarrationDb));
                if (on) activeBleed.Add(b);
            }
        }

        return new EditPlan
        {
            Clip = clip,
            Settings = settings,
            ActiveBleed = activeBleed,
            Kept = kept,
            Segments = segments,
            OldWindowStart = a0,
            OldWindowEnd = b1,
            NewMediaStart = newMediaStart,
            NewMediaDuration = newMediaEnd - newMediaStart,
            NewTotalFrames = pos,
            Volume = vol,
            Actions = actions.OrderBy(a => a.Start).ThenBy(a => a.Key, StringComparer.Ordinal).ToList(),
            ActiveMutes = activeMutes,
            ActiveClicks = activeClicks,
        };
    }
}
