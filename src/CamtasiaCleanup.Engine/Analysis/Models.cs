namespace CamtasiaCleanup.Engine.Analysis;

/// <summary>A stretch of sound above the activity threshold. Times are seconds into the clip's trim window.</summary>
public sealed record SoundEvent(double Start, double End, double PeakDb)
{
    public double Length => End - Start;
}

/// <summary>
/// A short, quiet noise event that will be silenced with a volume keyframe (mouth click / lip smack).
/// Frames are stitched-local frame indices, half-open.
/// </summary>
public sealed record NoiseMute(double Start, double End, double PeakDb, int FrameStart, int FrameEnd);

/// <summary>
/// A click found by the declicker: an island of low-level, short, non-voiced sound. Times are seconds into the
/// trim window; samples are positions in the rendered "heard" audio, <c>SampleStart..SampleEnd</c> being the island
/// itself (the 3 ms fades extend beyond it).
/// </summary>
public sealed record ClickIsland(
    double Start, double End, double LengthMs, double PeakDb, double GapBeforeMs, double GapAfterMs,
    int SampleStart, int SampleEnd)
{
    /// <summary>
    /// Set on an entry of the reference's click list that is really the end of a word (a final "ch", "sh", "s": long, hissy and
    /// starting in the last stretch of the word). It stays in the list, so the reference's list is unchanged, but is never removed.
    /// </summary>
    public bool WordEnd { get; init; }

    /// <summary>Only for swallows stuck to a word: how many dB below that word's peak the bump is. Null for everything else.</summary>
    public double? BelowWordDb { get; init; }
    /// <summary>
    /// True for a blip next to a word that is mostly high-frequency: it may be a lip smack (remove) or the burst of a final
    /// t, s or k (keep). Only a person can tell, so it is flagged as a CHECK and kept unless ticked.
    /// </summary>
    public bool Review { get; init; }
}

/// <summary>The stretch between two words, with how loud its middle gets. Only gaps long enough to matter are recorded.</summary>
public sealed record QuietGap(double Start, double End, double PeakDb)
{
    public double Length => End - Start;
}

/// <summary>An isolated loud event between two long pauses. Flagged for review, never removed automatically.</summary>
public sealed record CheckCandidate(double Start, double End, double PeakDb, double GapBefore, double GapAfter, double Voicing)
{
    public double Length => End - Start;
}

/// <summary>Everything about the audio that does not depend on the user's settings.</summary>
public sealed class AudioAnalysis
{
    public int SampleRate { get; set; }
    public double Length { get; set; }
    public List<SoundEvent> Speech { get; set; } = [];
    public List<SoundEvent> Noise { get; set; } = [];
    public List<NoiseMute> Mutes { get; set; } = [];
    public List<ClickIsland> Clicks { get; set; } = [];
    /// <summary>Quiet swallows and mouth noises left in the gaps between words (see <see cref="SwallowDetector"/>).</summary>
    public List<ClickIsland> Swallows { get; set; } = [];
    /// <summary>Mouse clicks and keyboard taps: loud, sharp, short sounds standing alone in quiet (see <see cref="TapDetector"/>).</summary>
    public List<ClickIsland> Taps { get; set; } = [];
    public List<CheckCandidate> Checks { get; set; } = [];
    /// <summary>Inhales in the gaps: kept, never removed automatically, listed as CHECK rows (see <see cref="BreathDetector"/>).</summary>
    public List<ClickIsland> Breaths { get; set; } = [];
    /// <summary>Long gaps between words and how loud their middles get (see <see cref="GapDetector"/>).</summary>
    public List<QuietGap> Gaps { get; set; } = [];
    /// <summary>Stretches where the microphone also picked up the sound the clip plays (see <see cref="BleedDetector"/>). Times are on the narration's timeline.</summary>
    public List<BleedSpan> Bleed { get; set; } = [];
}

/// <summary>A stretch of the narration that is only the microphone hearing the played file. Seconds into the trim window.</summary>
/// <param name="SystemDb">Average level of the played file over the stretch.</param>
/// <param name="NarrationDb">Average level of the narration there (the copy).</param>
/// <param name="Correlation">How well the narration's loudness follows the played file's (-1..1).</param>
/// <param name="LagMs">How far the copy is shifted on the timeline (negative = the narration is early).</param>
public sealed record BleedSpan(double Start, double End, double SystemDb, double NarrationDb, double Correlation, double LagMs)
{
    public double Length => End - Start;
}

/// <summary>Per-frame fraction of changed pixels (percent) at <see cref="Fps"/> frames per second.</summary>
public sealed class MotionAnalysis
{
    public const int Fps = 10;
    public float[] Percent { get; set; } = [];

    /// <summary>True if the source frame covering <paramref name="sourceSeconds"/> moved more than the threshold.</summary>
    public bool IsMoving(double sourceSeconds, double thresholdPercent = DetectionRules.MotionPercent)
    {
        if (Percent.Length == 0) return false;
        int i = Math.Min((int)(sourceSeconds * Fps), Percent.Length - 1);
        return i >= 0 && Percent[i] > thresholdPercent;
    }
}

/// <summary>Numbers from the reference implementation. Change them only with a test that proves the change.</summary>
public static class DetectionRules
{
    // pauses (feat.py / edit.py)
    public const double HighPassHz = 70;
    public const double FrameHopSeconds = 0.01;
    public const double FrameWindowSeconds = 0.03;
    public const double ActiveDb = -60;
    public const int MergeFrames = 6;                 // runs closer than 60 ms are one event
    public const double ShortEventSeconds = 0.12;
    public const double QuietPeakDb = -35;            // "quiet" for short events
    public const double NoisePeakDb = -45;            // anything peaking below this is noise
    public const double MuteLeadSeconds = 0.02;       // volume dip starts this long before the noise
    public const double MuteTailSeconds = 0.03;       // ...and ends this long after it
    public const double SpeechGuardSeconds = 0.02;    // speech protection margin around real speech

    // motion
    public const double MotionPercent = 0.3;          // % of pixels that must change
    public const int MotionLevels = 12;               // ...by more than this many grey levels
    public const int MotionWidth = 480;
    public const double MotionPreSeconds = 0.2;
    public const double MotionPostSeconds = 0.5;
    public const double MotionStepSeconds = 0.1;
    public const double MinHoleSeconds = 0.1;

    // trims
    public const double EndPadSeconds = 0.5;

    // declick.py
    public const double ClickEnvelopeSeconds = 0.002; // 88 samples at 44.1 kHz
    public const double ClickQuietDb = -64;
    public const int ClickSeparationBlocks = 8;       // >= 16 ms of quiet separates two islands
    public const double ClickMaxMs = 150;
    public const double ClickShortMs = 30;
    public const double ClickSpikyMaxMs = 120;
    public const double ClickMaxVoicedMs = 12;
    public const double ClickVoiceDb = -42;
    public const double ClickMaxPeakDb = -30;
    public const double ClickSpikyDb = 6;
    public const double ClickFadeSeconds = 0.003;
    public const double ClickVoiceLowHz = 100, ClickVoiceHighHz = 1000, ClickHighHz = 2000;

    // Swallows and other quiet mouth noise in the gaps. NOT in the reference: it only handled clicks (<= 150 ms) and
    // events that were clear of speech by a whole frame. Chosen from a real clip where the cleaned file still held
    // 100-400 ms bumps at -50..-67 dB between words (see docs/deviations.md).
    public const double SwallowGuardSeconds = 0.04;       // stay this far from any speech event (plus its 30 ms window)
    public const double SwallowFloorDb = -75;             // sound below this is room tone, not a bump
    public const double SwallowAboveFloorDb = 9;          // ...or this far above the gap's own median, if that is higher
    public const double SwallowDefaultPeakDb = -68;       // default of the user's sensitivity setting: quieter bumps are left alone
    public const double EdgeDefaultDropDb = 18;           // default of the word-edge setting: bump at least this far below the word
    public const double EdgeReviewExtraDropDb = 6;        // a possible smack must be this much further below the word than a swallow
    // The microphone hearing the played file (see BleedDetector). NOT in the reference.
    public const double BleedSystemAudibleDb = -50;       // the played file counts as audible above this (a silent stream is digital zero)
    public const int BleedRunGapSteps = 50;               // 10 ms steps: gaps up to 0.5 s do not end a stretch of played sound
    public const int BleedMinRunSteps = 100;              // a stretch of played sound at least 1 s long
    public const double BleedMinCorrelation = 0.3;        // loudness envelopes this alike within +-1 s: a copy, not a coincidence
    public const double BleedBelowDb = 10;                // narration at least this far below the played file; louder means the narrator is speaking over it
    public const int BleedJoinSteps = 30;                 // blocks closer than 0.3 s are one stretch
    public const int BleedMinSpanSteps = 50;              // ignore a stretch shorter than 0.5 s

    // A word's own final "ch" / "sh" / "s" that the reference's declicker calls a click (see WordTailDetector.MarkWordEndClicks). NOT in the reference.
    public const double WordEndClickMinMs = 60;           // a click is shorter (declick.py: short = 30 ms); the 106 ms "ch" of "speech" is not one
    public const double WordEndClickWithinSeconds = 0.15; // it starts inside the word's event, within this long of the event's end
    public const double WordEndClickHiLowDb = 10;         // clearly hissy: more energy above 2 kHz than in 100-1000 Hz by this much (the "ch" was +27 dB)

    // A word's own final "s" / "ks" after a closure (see WordTailDetector). NOT in the reference.
    public const double WordTailMinSeconds = 0.08;        // shorter is a click (every other quiet event after a word in the user's clips is 10-40 ms)
    public const double WordTailMaxSeconds = 0.30;
    public const double WordTailMaxGapSeconds = 0.20;     // from the end of the word's event to the start of the hiss
    public const double EdgeWordTailSeconds = 0.02;      // a high-frequency bump starting more than this far inside a word's event is the end of the word (a final "ks", "t", "s"), not a smack
    public const double EdgeLoosestDropDb = 10;         // the detector keeps candidates down to this; the setting chooses among them
    public const double SwallowMinSeconds = 0.05;        // shorter than this is the declicker's business
    public const double SwallowMaxSeconds = 2.0;          // longer is a room change (fan, music bed), not a mouth noise
    public const int SwallowJoinFrames = 3;               // dips shorter than 30 ms do not split a bump

    // Mouse clicks and keyboard taps (see TapDetector). NOT in the reference: it left these in, because anything louder than
    // -30 dB or longer than 150 ms counted as speech. Chosen from a real clip where mouse clicks (-19 dB) and a run of
    // mechanical-keyboard keystrokes survived in the cleaned file.
    public const double TapMinPeakDb = -45;               // quieter sounds are the mouth-click rules' business
    public const double TapMinRiseDb = 20;                // jump from the quiet before it (2 ms blocks, within 10 ms)
    public const double TapDecayDb = 20;                  // ...and fall back by this much
    public const double TapDecaySeconds = 0.08;           // ...within this long (a vowel stays up longer)
    public const double TapGroupGapSeconds = 0.25;        // keystrokes closer than this are tried as one group (typing is 150-250 ms per key)
    public const double TapTightGapSeconds = 0.15;        // ...and, if that group is not isolated, as tighter groups this close
    public const double TapQuietGiveDb = 3;               // the quiet either side may wobble this far above its threshold
    public const double TapMaxGroupSeconds = 1.0;         // a longer run is not treated as a tap
    public const double TapQuietSeconds = 0.08;           // quiet needed on both sides of the group
    public const double TapQuietFloorDb = -58;            // quiet never has to be lower than this (room noise sits near -60)
    public const double TapMaxVoicing = 0.45;             // at or above this the sound is pitched, i.e. a word
    public const double TapMaxVoicingTyping = 0.55;       // allowed for a run of three or more separate hits

    // Inhales (see BreathDetector). NOT in the reference. The reference left them to chance: a very quiet one was muted as
    // noise, a louder one was kept as speech, and a long one in a gap was removed as a "swallow". They are now found on
    // purpose and listed as CHECK rows, never removed unless ticked. Chosen from one real slide-deck clip: an inhale of
    // 390 ms at -62 dB sat 80 ms after one word and 80 ms before the next and was being removed as a swallow. No spectral
    // or pitch measure told it from the other quiet sounds in the gaps (a "voicing" test rejected it: faint steady sounds
    // score 0.5-0.9), but it sat right up against the next word, as an inhale does, while 120-160 ms bumps and sounds far
    // from any word look like lip smacks and room noise.
    public const double BreathFloorDb = -72;              // a breath is any gap sound above this (the swallow detector's floor is -75)
    public const double BreathMinSeconds = 0.2;           // shorter is a click or a lip smack
    public const double BreathMaxSeconds = 1.2;           // longer is a room change, not a breath
    public const double BreathMaxPeakDb = -40;            // louder is a cough or a word (the CHECK rule above looks at those)
    public const double BreathMaxLeadSeconds = 0.25;      // it ends within this long of the next word: people breathe in just before speaking
    public const double BreathSlopSeconds = 0.03;         // a click, mute or swallow this close to a breath belongs to it

    // Silencing long quiet gaps between words (see GapDetector). NOT in the reference. Learned from the user's own manual edits of one
    // slide-deck clip: they muted every gap of 0.7 s or longer the tool left in (26 of 26), starting about 50 ms after a
    // word and ending about 20 ms before the next. Off by default, because an IDE recording has long gaps full of typing and clicking.
    public const double GapMinSeconds = 0.7;              // only gaps at least this long (of audio still kept) are silenced
    public const double GapMaxPeakDb = -55;               // ...and only if the middle never rises above this: louder is typing, a click or a quiet word
    public const double GapAfterWordSeconds = 0.05;       // silence starts this long after the previous word
    public const double GapBeforeWordSeconds = 0.02;      // ...and ends this long before the next
    public const double GapMeasureMarginSeconds = 0.07;   // the level is measured this far clear of each word, so a word's tail does not count

    // CHECK mechanism (replaces the reference's hand-written MANUAL_REMOVE / FLAG_ONLY lists)
    public const double CheckMinGapSeconds = 1.0;     // pauses on both sides must be longer than this
    public const double CheckMaxLengthSeconds = 1.5;
    public const double CheckMinPeakDb = -30;
}
