using System.Security.Cryptography;
using System.Text.Json;
using CamtasiaCleanup.Engine.Analysis;
using CamtasiaCleanup.Engine.Audio;

namespace CamtasiaCleanup.Engine.Session;

/// <summary>Everything the analysis produced that does not depend on the user's settings.</summary>
public sealed class AnalysisData
{
    public required AudioAnalysis Audio { get; init; }
    public required MotionAnalysis Motion { get; init; }
    public required WaveformPeaks Peaks { get; init; }
    public bool FromCache { get; init; }
}

/// <summary>
/// Per-project cache of the analysis, under %LOCALAPPDATA%\CamtasiaCleanup\cache. The key is a hash of the project file
/// and the recording, so editing either invalidates it. Changing a setting never needs a new analysis.
/// </summary>
public sealed class AnalysisCache
{
    /// <summary>Bump when detection changes in a way that makes old results wrong.</summary>
    public const int AnalysisVersion = 13;                  // 13: long gaps measured; 12: inhales found as CHECK rows; 2: swallow detection added; 3: swallows stuck to words; 4: high-frequency ones flagged; 5: mouse clicks and keyboard taps; 6: relaxed-pace typing; 7: narration on separate audio clips is heard at its own timing; 8: a high-frequency bump inside a word's event (a final "ks", "t", "s") is no longer a lip smack; 9: a word's own final "s"/"ks" hiss after a closure joins the word instead of being muted and cut; 10: the microphone's copy of a played file is found (BleedDetector); 11: a final "ch"/"sh"/"s" in the reference's click list is flagged as a word end

    private readonly string _folder;

    public AnalysisCache(string? folder = null)
    {
        _folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CamtasiaCleanup", "cache");
    }

    public string Folder => _folder;

    public static string ComputeKey(string projectPath, string recordingPath)
    {
        using var sha = SHA256.Create();
        void Feed(ReadOnlySpan<byte> b) => sha.TransformBlock(b.ToArray(), 0, b.Length, null, 0);
        Feed(BitConverter.GetBytes(AnalysisVersion));
        Feed(File.ReadAllBytes(projectPath));
        FeedRecording(sha, recordingPath);
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha.Hash!)[..32].ToLowerInvariant();
    }

    /// <summary>Key for what depends on the recording alone (the screen-movement strip), so it is shared by every project that uses it.</summary>
    public static string ComputeRecordingKey(string recordingPath)
    {
        using var sha = SHA256.Create();
        sha.TransformBlock(BitConverter.GetBytes(AnalysisVersion), 0, 4, null, 0);
        FeedRecording(sha, recordingPath);
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha.Hash!)[..32].ToLowerInvariant();
    }

    private static void FeedRecording(SHA256 sha, string recordingPath)
    {
        void Feed(ReadOnlySpan<byte> b) => sha.TransformBlock(b.ToArray(), 0, b.Length, null, 0);
        var info = new FileInfo(recordingPath);
        Feed(BitConverter.GetBytes(info.Length));
        Feed(BitConverter.GetBytes(info.LastWriteTimeUtc.Ticks));
        // Hashing a multi-gigabyte recording would take longer than the analysis; sample the start, middle and end.
        using var fs = info.OpenRead();
        var chunk = new byte[1 << 20];
        foreach (long pos in new[] { 0L, Math.Max(0, info.Length / 2 - chunk.Length / 2), Math.Max(0, info.Length - chunk.Length) })
        {
            fs.Position = pos;
            int n = fs.Read(chunk, 0, chunk.Length);
            Feed(chunk.AsSpan(0, n));
        }
    }

    public MotionAnalysis? TryLoadMotion(string recordingKey)
    {
        try
        {
            string path = Path.Combine(_folder, recordingKey + ".motion.json");
            if (!File.Exists(path)) return null;
            var doc = JsonSerializer.Deserialize<MotionFile>(File.ReadAllText(path));
            return doc is { Version: AnalysisVersion, Motion: not null } ? new MotionAnalysis { Percent = doc.Motion } : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void SaveMotion(string recordingKey, MotionAnalysis motion)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(Path.Combine(_folder, recordingKey + ".motion.json"), JsonSerializer.Serialize(new MotionFile { Version = AnalysisVersion, Motion = motion.Percent }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // an optimisation only
        }
    }

    private sealed class MotionFile
    {
        public int Version { get; set; }
        public float[]? Motion { get; set; }
    }

    public AnalysisData? TryLoad(string key)
    {
        try
        {
            string json = Path.Combine(_folder, key + ".json"), peaks = Path.Combine(_folder, key + ".peaks");
            if (!File.Exists(json) || !File.Exists(peaks)) return null;
            var doc = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(json));
            if (doc is null || doc.Version != AnalysisVersion || doc.Audio is null || doc.Motion is null) return null;
            using var ps = File.OpenRead(peaks);
            return new AnalysisData { Audio = doc.Audio, Motion = new MotionAnalysis { Percent = doc.Motion }, Peaks = WaveformPeaks.Read(ps), FromCache = true };
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException)
        {
            return null;                    // a damaged cache is just a miss
        }
    }

    public void Save(string key, AnalysisData data)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            var doc = new CacheFile { Version = AnalysisVersion, Audio = data.Audio, Motion = data.Motion.Percent };
            File.WriteAllText(Path.Combine(_folder, key + ".json"), JsonSerializer.Serialize(doc));
            using var ps = File.Create(Path.Combine(_folder, key + ".peaks"));
            data.Peaks.Write(ps);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cache is an optimisation; failing to write it must never fail the analysis.
        }
    }

    private sealed class CacheFile
    {
        public int Version { get; set; }
        public AudioAnalysis? Audio { get; set; }
        public float[]? Motion { get; set; }
    }
}
