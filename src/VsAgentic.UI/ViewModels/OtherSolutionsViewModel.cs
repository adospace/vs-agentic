using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VsAgentic.Services.LiveSessions;

namespace VsAgentic.UI.ViewModels;

/// <summary>
/// The "Other solutions" section under the session list: the sessions of the
/// other Visual Studio instances that work, wait or have finished.
/// </summary>
public partial class OtherSolutionsViewModel : ObservableObject
{
    /// <summary>The sessions that do something, most urgent first.</summary>
    [ObservableProperty]
    private IReadOnlyList<LiveSessionRow> _rows = Array.Empty<LiveSessionRow>();

    /// <summary>The counts for the header, e.g. "1 waiting · 2 working".</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>How many other instances run, with or without active sessions.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOtherInstances))]
    [NotifyPropertyChangedFor(nameof(Header))]
    private int _instanceCount;

    /// <summary>Whether the rows show. The header stays, with the counts.</summary>
    [ObservableProperty]
    private bool _isExpanded = true;

    /// <summary>The section is hidden while no other instance runs.</summary>
    public bool HasOtherInstances => InstanceCount > 0;

    public string Header => $"Other solutions ({InstanceCount})";

    /// <summary>True when at least one row shows; the list is hidden otherwise.</summary>
    public bool HasRows => Rows.Count > 0;

    partial void OnRowsChanged(IReadOnlyList<LiveSessionRow> value) => OnPropertyChanged(nameof(HasRows));

    /// <summary>Replaces the whole section with a new read of the other instances.</summary>
    public void Update(IReadOnlyList<LiveInstanceState> instances, DateTime nowUtc)
    {
        var rows = LiveSessionOverview.BuildRows(instances, nowUtc);
        Rows = rows;
        Summary = LiveSessionOverview.Summarize(rows);
        InstanceCount = instances.Count;
    }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}
