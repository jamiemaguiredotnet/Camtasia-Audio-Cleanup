using System.Diagnostics;
using System.Text;

namespace CamtasiaCleanup.Engine.Media;

/// <summary>ffmpeg/ffprobe exited with an error. <see cref="StderrTail"/> is what the user can copy into a bug report.</summary>
public sealed class FfmpegException(string message, string stderrTail, int exitCode) : Exception(message)
{
    public string StderrTail { get; } = stderrTail;
    public int ExitCode { get; } = exitCode;
}

/// <summary>Runs ffmpeg/ffprobe as plain processes, streaming binary output through the stdout pipe.</summary>
public static class FfmpegRunner
{
    private const int StderrLinesKept = 60;

    /// <summary>
    /// Runs <paramref name="exe"/>. If <paramref name="consumeStdout"/> is given it reads the process's stdout (raw frames,
    /// PCM...) as it is produced, so no temporary file is ever written. Throws <see cref="FfmpegException"/> on a non-zero exit.
    /// </summary>
    public static async Task RunAsync(
        string exe, IEnumerable<string> args, Func<Stream, Task>? consumeStdout = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi };
        var tail = new Queue<string>();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (tail)
            {
                tail.Enqueue(e.Data);
                while (tail.Count > StderrLinesKept) tail.Dequeue();
            }
        };

        try { process.Start(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        { throw new FfmpegMissingException($"Could not start '{exe}': {ex.Message}"); }

        process.StandardInput.Close();
        process.BeginErrorReadLine();

        using var killOnCancel = ct.Register(() => TryKill(process));
        try
        {
            if (consumeStdout is not null) await consumeStdout(process.StandardOutput.BaseStream);
            else await process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, ct);
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        catch
        {
            TryKill(process);            // the consumer failed: do not leave ffmpeg writing into a closed pipe
            throw;
        }
        ct.ThrowIfCancellationRequested();

        if (process.ExitCode != 0)
        {
            string stderr;
            lock (tail) stderr = string.Join(Environment.NewLine, tail);
            throw new FfmpegException($"{Path.GetFileName(exe)} failed (exit code {process.ExitCode}).", stderr, process.ExitCode);
        }
    }

    /// <summary>Runs a tool and returns everything it wrote to stdout as text (for ffprobe's JSON).</summary>
    public static async Task<string> RunForTextAsync(string exe, IEnumerable<string> args, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        await RunAsync(exe, args, async stdout =>
        {
            using var reader = new StreamReader(stdout, Encoding.UTF8);
            sb.Append(await reader.ReadToEndAsync(ct));
        }, ct);
        return sb.ToString();
    }

    private static void TryKill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
