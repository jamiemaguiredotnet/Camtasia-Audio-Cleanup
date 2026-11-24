using System.Windows;

namespace CamtasiaCleanup.App.Services;

/// <summary>Plain-language notices and yes/no questions in the app's own window style.</summary>
public static class MessageDialog
{
    public static void Notice(Window? owner, string title, string message) => Show(owner, title, message, "OK", null);

    /// <summary>True if the user picked <paramref name="yes"/>; false for <paramref name="no"/>, Escape or closing the window.</summary>
    public static bool Confirm(Window? owner, string title, string message, string yes, string no) => Show(owner, title, message, yes, no);

    private static bool Show(Window? owner, string title, string message, string primary, string? secondary)
    {
        var window = new MessageWindow(title, message, primary, secondary)
        {
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = owner is { IsLoaded: true } ? owner : null,
        };
        return window.ShowDialog() == true;
    }
}
