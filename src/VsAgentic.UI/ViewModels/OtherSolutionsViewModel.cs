using System.Collections.ObjectModel;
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
    private readonly bool _includeIdle;

    /// <param name="includeIdle">Whether the idle sessions show too, after the others.</param>
    public OtherSolutionsViewModel(bool includeIdle = false) => _includeIdle = includeIdle;

    /// <summary>The sessions, most urgent first.</summary>
    public ObservableCollection<OtherSessionViewModel> Rows { get; } = new();

    /// <summary>Raised when the user picks a session to show in its own instance.</summary>
    public event Action<LiveSessionRow>? OpenRequested;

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

    /// <summary>Brings the section up to date with a new read of the other instances.</summary>
    public void Update(IReadOnlyList<LiveInstanceState> instances, DateTime nowUtc)
    {
        var rows = LiveSessionOverview.BuildRows(instances, nowUtc, _includeIdle);
        UpdateRows(rows);
        OnPropertyChanged(nameof(HasRows));
        Summary = LiveSessionOverview.Summarize(rows);
        InstanceCount = instances.Count;
    }

    // A session that is still there keeps its row. A working session changes
    // its step several times a second, and a row replaced between the press and
    // the release of the mouse would lose the click, and the keyboard focus.
    private void UpdateRows(IReadOnlyList<LiveSessionRow> rows)
    {
        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            if (!rows.Any(Rows[i].IsSameSession)) Rows.RemoveAt(i);
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var at = i;
            while (at < Rows.Count && !Rows[at].IsSameSession(rows[i])) at++;

            if (at == Rows.Count)
            {
                Rows.Insert(i, new OtherSessionViewModel(rows[i]));
                continue;
            }

            if (at != i) Rows.Move(at, i);
            Rows[i].Row = rows[i];
        }
    }

    [RelayCommand]
    private void OpenSession(OtherSessionViewModel? session)
    {
        if (session is not null) OpenRequested?.Invoke(session.Row);
    }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}

/// <summary>The row of one session; it stays the same while the session's state changes.</summary>
public partial class OtherSessionViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private LiveSessionRow _row;

    public OtherSessionViewModel(LiveSessionRow row) => _row = row;

    /// <summary>What a screen reader says for the row.</summary>
    public string AccessibleName => $"{Row.Title}, {Row.Detail}, {Row.Duration}";

    public bool IsSameSession(LiveSessionRow row) =>
        row.ProcessId == Row.ProcessId && row.SessionId == Row.SessionId;
}
