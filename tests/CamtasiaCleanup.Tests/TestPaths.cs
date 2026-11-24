namespace CamtasiaCleanup.Tests;

/// <summary>Finds the repository root from the test binary's location so fixtures can be located without copying.</summary>
internal static class TestPaths
{
    public static string Root { get; } = FindRoot();
    public static string Samples => Path.Combine(Root, "samples");
    public static string Golden => Path.Combine(Root, "tests", "golden");
    public static string SampleProject => Path.Combine(Samples, "M1-Clip-1.tscproj");
    public static string CleanedV2Sample => Path.Combine(Samples, "M1-Clip-1-cleaned-v2.tscproj");

    /// <summary>
    /// The samples/ folder holds real course projects and recordings. It is not part of the repository (it is git-ignored): tests that need it
    /// are skipped when it is absent, and run when it is there. Null means everything needed is present.
    /// </summary>
    public static string? WhySamplesUnavailable =>
        File.Exists(SampleProject) && File.Exists(CleanedV2Sample)
            ? null
            : "The samples/ folder (real projects and recordings, not in the repository) is not present.";

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CamtasiaCleanup.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not find CamtasiaCleanup.sln above " + AppContext.BaseDirectory);
    }
}

/// <summary>A [Fact] that needs the git-ignored samples/ folder, and is skipped without it.</summary>
public sealed class SampleFactAttribute : FactAttribute
{
    public SampleFactAttribute() => Skip = TestPaths.WhySamplesUnavailable;
}

/// <summary>A [Theory] that needs the git-ignored samples/ folder, and is skipped without it.</summary>
public sealed class SampleTheoryAttribute : TheoryAttribute
{
    public SampleTheoryAttribute() => Skip = TestPaths.WhySamplesUnavailable;
}

internal static class SampleClips
{
    /// <summary>
    /// samples/Sample-2.tscproj is a whole real project (nine clips on track 1 from several recordings, seven on track 2).
    /// Its first clip is the 18 s clip the detection tests were written against; this returns the project reduced to just that clip.
    /// </summary>
    public static System.Text.Json.Nodes.JsonObject FirstClipOnly(string projectPath)
    {
        var root = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(projectPath))!;
        var tracks = (System.Text.Json.Nodes.JsonArray)root["timeline"]!["sceneTrack"]!["scenes"]![0]!["csml"]!["tracks"]!;
        var first = (System.Text.Json.Nodes.JsonArray)tracks[0]!["medias"]!;
        while (first.Count > 1) first.RemoveAt(first.Count - 1);
        for (int i = 1; i < tracks.Count; i++) ((System.Text.Json.Nodes.JsonArray)tracks[i]!["medias"]!).Clear();
        return root;
    }

    public static string WriteFirstClipOnly(string projectPath, string toPath)
    {
        File.WriteAllText(toPath, FirstClipOnly(projectPath).ToJsonString());
        return toPath;
    }
}
