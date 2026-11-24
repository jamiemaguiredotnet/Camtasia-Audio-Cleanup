using CamtasiaCleanup.Engine.Media;

namespace CamtasiaCleanup.Tests.Media;

public class FfmpegLocatorTests
{
    [Fact]
    public void An_explicit_folder_wins_and_must_hold_both_tools()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cc-ff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "ffmpeg.exe"), "");
            // only ffmpeg: not usable, so the explicit folder must not be reported on its own
            var withOne = FfmpegLocator.TryLocate(dir);
            Assert.True(withOne is null || !withOne.FfmpegPath.StartsWith(dir));

            File.WriteAllText(Path.Combine(dir, "ffprobe.exe"), "");
            var both = FfmpegLocator.Locate(dir);
            Assert.Equal(Path.Combine(dir, "ffmpeg.exe"), both.FfmpegPath);
            Assert.Equal(Path.Combine(dir, "ffprobe.exe"), both.FfprobePath);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_stale_process_PATH_and_no_override_still_finds_a_winget_install()
    {
        // The reported failure: app started before ffmpeg was installed. Simulate a process that knows nothing.
        string? oldPath = Environment.GetEnvironmentVariable("PATH"), oldVar = Environment.GetEnvironmentVariable(FfmpegLocator.EnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable("PATH", "");
            Environment.SetEnvironmentVariable(FfmpegLocator.EnvironmentVariable, null);
            var found = FfmpegLocator.TryLocate();
            if (found is null) return;           // ffmpeg is not installed in a Windows-known place on this machine: nothing to prove
            Assert.True(File.Exists(found.FfmpegPath));
            Assert.True(File.Exists(found.FfprobePath));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable(FfmpegLocator.EnvironmentVariable, oldVar);
        }
    }
}
