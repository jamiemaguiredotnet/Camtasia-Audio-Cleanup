using System.Windows;
using System.Windows.Threading;
using CamtasiaCleanup.App.Services;

namespace CamtasiaCleanup.App;

public partial class App : Application
{
    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ErrorDialog.Show(MainWindow, "Something went wrong", e.Exception);
        e.Handled = true;
    }
}
