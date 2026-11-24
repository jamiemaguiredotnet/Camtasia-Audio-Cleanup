using CamtasiaCleanup.Engine.Export;
using CamtasiaCleanup.Engine.Planning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CamtasiaCleanup.App.ViewModels;

public enum RowFilter { All, Cuts, Clicks, Checks }

/// <summary>One line of the Actions list. Colours come from the theme (the tag pill is styled by <see cref="Tag"/>).</summary>
public sealed partial class ActionRow : ObservableObject
{
    private readonly Action<ActionRow> _onToggled;
    private bool _suppress;

    public ActionRow(EditAction action, Action<ActionRow> onToggled)
    {
        _onToggled = onToggled;
        Key = action.Key;
        Update(action);
    }

    public string Key { get; }
    public ActionKind Kind { get; private set; }
    public double Start { get; private set; }
    public double End { get; private set; }
    public string TimeText { get; private set; } = "";
    public string LengthText { get; private set; } = "";
    /// <summary>Lower-case key the theme matches on: cut, trim, click or CHECK.</summary>
    public string Tag { get; private set; } = "";
    /// <summary>What the pill shows: Cut, Trim, Click, Check.</summary>
    public string TagLabel { get; private set; } = "";
    public string Reason { get; private set; } = "";

    [ObservableProperty] private bool _included;

    partial void OnIncludedChanged(bool value)
    {
        if (!_suppress) _onToggled(this);
    }

    /// <summary>Refreshes the row from a re-plan without raising the toggle callback.</summary>
    public void Update(EditAction a)
    {
        _suppress = true;
        Kind = a.Kind; Start = a.Start; End = a.End;
        TimeText = CutListCsv.Mmss(a.Start);
        LengthText = $"{a.Length:0.00} s";
        Tag = a.KindLabel;
        TagLabel = char.ToUpper(a.KindLabel[0]) + a.KindLabel[1..].ToLower();
        Reason = char.ToUpper(a.Reason[0]) + a.Reason[1..];
        Included = a.Included;
        OnPropertyChanged(string.Empty);
        _suppress = false;
    }
}
