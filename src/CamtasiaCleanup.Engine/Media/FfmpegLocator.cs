namespace CamtasiaCleanup.Engine.Media;

public sealed record FfmpegTools(string FfmpegPath, string FfprobePath);

/// <summary>ffmpeg could not be found. The message is written for the person using the app.</summary>
public sealed class FfmpegMissingException(string message) : Exception(message);

/// <summary>
/// Finds ffmpeg and ffprobe. Order: an explicit path, the CAMTASIA_CLEANUP_FFMPEG folder, next to the app (the published
/// layout), a tools/ffmpeg folder found by walking up from the app (a development checkout), then PATH.
/// </summary>
public static class FfmpegLocator
{
    public const string EnvironmentVariable = "CAMTASIA_CLEANUP_FFMPEG";

    public static FfmpegTools Locate(string? explicitFolder = null)
    {
        foreach (var folder in CandidateFolders(explicitFolder))
            if (TryFrom(folder) is { } tools) return tools;

        throw new FfmpegMissingException(
            "ffmpeg was not found. Camtasia Cleanup needs ffmpeg and ffprobe to read your recording.\n\n" +
            "Fix it by either:\n" +
            "  • putting ffmpeg.exe and ffprobe.exe in the same folder as this app, or\n" +
            "  • installing ffmpeg and adding it to your PATH (for example:  winget install Gyan.FFmpeg ), then restarting the app.");
    }

    public static FfmpegTools? TryLocate(string? explicitFolder = null)
    {
        try { return Locate(explicitFolder); }
        catch (FfmpegMissingException) { return null; }
    }

    private static IEnumerable<string> CandidateFolders(string? explicitFolder)
    {
        if (!string.IsNullOrWhiteSpace(explicitFolder)) yield return explicitFolder;
        var env = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(env)) yield return env;

        yield return AppContext.BaseDirectory;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            yield return Path.Combine(dir.FullName, "tools", "ffmpeg");
            dir = dir.Parent;
        }

        // PATH as this process was started with...
        foreach (var p in SplitPath(Environment.GetEnvironmentVariable("PATH")))
            yield return p;

        // ...and as Windows has it NOW. A program started before ffmpeg was installed (Visual Studio, an open terminal)
        // keeps the old PATH until it is restarted, which would make a perfectly good install look missing.
        if (OperatingSystem.IsWindows())
        {
            foreach (var target in new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
                foreach (var p in SplitPath(Environment.GetEnvironmentVariable("PATH", target)))
                    yield return Environment.ExpandEnvironmentVariables(p);

            // Where winget puts it: a Links folder of shims, and the package folder itself.
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            yield return Path.Combine(local, "Microsoft", "WinGet", "Links");
            foreach (var package in SafeEnumerate(Path.Combine(local, "Microsoft", "WinGet", "Packages"), "*FFmpeg*"))
                foreach (var bin in SafeEnumerate(package, "*", SearchOption.AllDirectories).Where(d => Path.GetFileName(d) == "bin"))
                    yield return bin;
        }
    }

    private static IEnumerable<string> SplitPath(string? path) =>
        (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim().Trim('"'));

    private static IEnumerable<string> SafeEnumerate(string root, string pattern, SearchOption option = SearchOption.TopDirectoryOnly)
    {
        try { return Directory.Exists(root) ? Directory.EnumerateDirectories(root, pattern, option).ToList() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static FfmpegTools? TryFrom(string folder)
    {
        try
        {
            string exeSuffix = OperatingSystem.IsWindows() ? ".exe" : "";
            string ffmpeg = Path.Combine(folder, "ffmpeg" + exeSuffix), ffprobe = Path.Combine(folder, "ffprobe" + exeSuffix);
            return File.Exists(ffmpeg) && File.Exists(ffprobe) ? new FfmpegTools(ffmpeg, ffprobe) : null;
        }
        catch (ArgumentException) { return null; }          // a malformed PATH entry
    }
}
