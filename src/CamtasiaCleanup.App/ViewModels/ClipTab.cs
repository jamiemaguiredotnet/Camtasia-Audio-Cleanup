using CommunityToolkit.Mvvm.ComponentModel;

namespace CamtasiaCleanup.App.ViewModels;

/// <summary>One button in the clip picker, shown when the project has several clips on its first track.</summary>
public sealed partial class ClipTab(int index, string label, Action<ClipTab> chosen) : ObservableObject
{
    public int Index { get; } = index;
    public string Label { get; } = label;

    [ObservableProperty] private bool _isActive;

    partial void OnIsActiveChanged(bool value)
    {
        if (value) chosen(this);
    }
}
