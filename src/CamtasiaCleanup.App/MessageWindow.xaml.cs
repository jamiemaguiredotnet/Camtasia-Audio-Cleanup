using System.Windows;

namespace CamtasiaCleanup.App;

/// <summary>A small themed message box: a message and one button, or two when there is a question to answer.</summary>
public partial class MessageWindow : Window
{
    public MessageWindow(string title, string message, string primary, string? secondary)
    {
        InitializeComponent();
        Title = title;
        Message.Text = message;
        PrimaryButton.Content = primary;
        if (secondary is null) { SecondaryButton.Visibility = Visibility.Collapsed; PrimaryButton.IsCancel = true; }
        else SecondaryButton.Content = secondary;
    }

    private void OnPrimary(object sender, RoutedEventArgs e) { DialogResult = true; }
    private void OnSecondary(object sender, RoutedEventArgs e) { DialogResult = false; }
}
