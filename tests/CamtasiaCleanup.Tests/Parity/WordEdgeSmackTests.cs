using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Planning;
using CamtasiaCleanup.Engine.Session;

namespace CamtasiaCleanup.Tests.Parity;

/// <summary>
/// A lip smack sits at about 12.81 s of samples/Sample-2, right after a word ends, at about -50 dB and mostly above 2 kHz.
/// The user heard it in the cleaned file even though the gap rule, the declicker and the swallow rule all missed it.
/// </summary>
public sealed class WordEdgeSmackFixture : IAsyncLifetime
{
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "cc-smack-" + Guid.NewGuid().ToString("N"));
    public CleanupSession Session { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        if (ParityEnvironment.WhyUnavailable is not null || !File.Exists(Clip2)) return;
        Directory.CreateDirectory(Folder);
        Session = CleanupSession.Open(SampleClips.WriteFirstClipOnly(Clip2, Path.Combine(Folder, "Sample-2.tscproj")), new AnalysisCache(Folder));
        if (!Session.RecordingFound) Session.LocateRecording(ParityEnvironment.RecordingPath()!);
        await Session.AnalyzeAsync(useCache: false);
    }

    public static string Clip2 => Path.Combine(TestPaths.Samples, "Sample-2.tscproj");

    public Task DisposeAsync()
    {
        try { Directory.Delete(Folder, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }
}

public class WordEdgeSmackTests(WordEdgeSmackFixture fx) : IClassFixture<WordEdgeSmackFixture>
{
    private static double LevelDb(double[] x, int sr, double from, double to)
    {
        int a = (int)(from * sr), b = (int)(to * sr);
        double acc = 0;
        for (int i = a; i < b; i++) acc += x[i] * x[i];
        return 20 * Math.Log10(Math.Sqrt(acc / (b - a)) + 1e-9);
    }

    private bool Available => ParityEnvironment.WhyUnavailable is null && File.Exists(WordEdgeSmackFixture.Clip2);

    [ParityFact]
    public void The_smack_after_the_word_at_12_81_s_is_listed_and_removed_by_default()
    {
        if (!Available) return;
        var plan = fx.Session.Plan(PlanSettings.Default);
        var row = Assert.Single(plan.Actions, a => a.Key.StartsWith("swallow:") && Math.Abs(a.Start - 12.83) < 0.08);
        Assert.True(row.Included);

        var heard = fx.Session.Heard!;
        var original = heard.Audio.MonoMix();
        var cleaned = CleanedAudio.Build(heard, plan).MonoMix();
        int sr = heard.Audio.SampleRate;

        Assert.True(LevelDb(original, sr, 12.805, 12.84) > -60, "set-up: the smack is audible in the original");
        Assert.True(LevelDb(cleaned, sr, 12.805, 12.84) < -90, $"smack still there: {LevelDb(cleaned, sr, 12.805, 12.84):0} dB");

        // the words either side are untouched
        Assert.Equal(LevelDb(original, sr, 12.60, 12.78), LevelDb(cleaned, sr, 12.60, 12.78), 6);
        Assert.Equal(LevelDb(original, sr, 13.00, 13.20), LevelDb(cleaned, sr, 13.00, 13.20), 6);
    }

    [ParityFact]
    public void Unticking_the_row_puts_the_sound_back_and_turning_the_setting_off_removes_the_row()
    {
        if (!Available) return;
        var on = fx.Session.Plan(PlanSettings.Default);
        var row = on.Actions.Single(a => a.Key.StartsWith("swallow:") && Math.Abs(a.Start - 12.83) < 0.08);

        var overrides = new PlanOverrides();
        overrides.Set(row.Key, false);
        var kept = fx.Session.Plan(PlanSettings.Default, overrides);
        var heard = fx.Session.Heard!;
        Assert.True(LevelDb(CleanedAudio.Build(heard, kept).MonoMix(), heard.Audio.SampleRate, 12.805, 12.84) > -60);

        var off = fx.Session.Plan(PlanSettings.Default with { RemoveSwallows = false });
        Assert.DoesNotContain(off.Actions, a => a.Key.StartsWith("swallow:"));
    }
}
