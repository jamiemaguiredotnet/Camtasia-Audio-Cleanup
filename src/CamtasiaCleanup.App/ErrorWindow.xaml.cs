using System.Windows;

namespace CamtasiaCleanup.App;

public partial class ErrorWindow : Window
{
    private readonly string _details;

    public ErrorWindow(string title, string message, string details)
    {
        InitializeComponent();
        Title = title;
        Message.Text = message;
        Details.Text = _details = details;
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(_details); CopyButton.Content = "Copied"; }
        catch (System.Runtime.InteropServices.COMException) { CopyButton.Content = "Clipboard busy, try again"; }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
