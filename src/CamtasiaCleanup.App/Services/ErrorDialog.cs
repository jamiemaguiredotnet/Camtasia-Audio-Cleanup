using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CamtasiaCleanup.Engine.Media;

namespace CamtasiaCleanup.App.Services;

/// <summary>A modal error window with the plain-language message on top and a "Copy details" button for bug reports.</summary>
public static class ErrorDialog
{
    public static string BuildDetails(Exception ex)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Camtasia Cleanup {typeof(ErrorDialog).Assembly.GetName().Version}   {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"OS: {Environment.OSVersion}   .NET: {Environment.Version}");
        sb.AppendLine();
        sb.AppendLine(ex.ToString());
        for (var inner = ex; inner is not null; inner = inner.InnerException)
            if (inner is FfmpegException ff && !string.IsNullOrWhiteSpace(ff.StderrTail))
            {
                sb.AppendLine();
                sb.AppendLine("--- ffmpeg stderr (last lines) ---");
                sb.AppendLine(ff.StderrTail);
            }
        return sb.ToString();
    }

    public static void Show(Window? owner, string title, Exception ex)
    {
        var window = new ErrorWindow(title, ex.Message, BuildDetails(ex))
        {
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = owner is { IsLoaded: true } ? owner : null,
        };
        window.ShowDialog();
    }
}