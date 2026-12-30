using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Configuration;

namespace VsAgentic.UI.ViewModels;

// ── Advisor ───────────────────────────────────────────────────────────────
// A stronger model Claude may consult at key moments of a turn. Picked in the
// model panel for this chat only, like Fast mode. The models come from the
// CLI's own /advisor command, so the section is there only when the CLI
// offers the advisor.

public partial class ChatSessionViewModel
{
    private IReadOnlyList<AdvisorOption> _advisorOptions = Array.Empty<AdvisorOption>();

    /// <summary>Default, Off and the models the CLI offers as advisor.</summary>
    public IReadOnlyList<AdvisorOption> AdvisorOptions => _advisorOptions;

    /// <summary>
    /// What the user picked: null for Default (the Claude Code settings
    /// decide), <see cref="ClaudeAdvisor.Off"/>, or a model alias.
    /// </summary>
    [ObservableProperty]
    private string? _selectedAdvisor;

    /// <summary>What the CLI reports, which can differ from the pick.</summary>
    [ObservableProperty]
    private AdvisorStatus _advisorStatus = AdvisorStatus.Unknown;

    /// <summary>
    /// Shown when the CLI offers the advisor, and while one is on or picked,
    /// so it can be turned off when the CLI stops offering it.
    /// </summary>
    public bool ShowAdvisor => _advisorOptions.Count > 2 || SelectedAdvisor is not null || AdvisorStatus.IsOn;

    /// <summary>The advisor's name, for the status bar; null while it is off or not known.</summary>
    public string? AdvisorName =>
        AdvisorStatus.Model is { } model ? ClaudeAdvisor.DisplayName(model, ClaudeModelCatalog.Reported) : null;

    public bool IsAdvisorOn => AdvisorStatus.IsOn;

    /// <summary>Under the buttons: what Default stands for, or why a picked advisor is not on.</summary>
    public string AdvisorHint
    {
        get
        {
            if (SelectedAdvisor is null)
            {
                if (!AdvisorStatus.Known) return "Default leaves it to your Claude Code settings.";
                return AdvisorName is { } name
                    ? $"Default = {name}, from your Claude Code settings."
                    : "Default = off, as in your Claude Code settings.";
            }

            if (string.Equals(SelectedAdvisor, ClaudeAdvisor.Off, StringComparison.OrdinalIgnoreCase))
                return "";

            // The CLI answers success for a model it does not take; only the
            // read-back shows it stayed off.
            return AdvisorStatus is { Known: true, IsOn: false }
                ? "Claude Code did not turn this advisor on. It may not be able to advise the selected model."
                : "";
        }
    }

    partial void OnSelectedAdvisorChanged(string? value)
    {
        RefreshAdvisorPicker();
        try { _chatService?.SetAdvisor(value); }
        catch (Exception ex) { _logger.LogError(ex, "[VM] Could not change the advisor"); }
    }

    partial void OnAdvisorStatusChanged(AdvisorStatus value) => RefreshAdvisorPicker();

    [RelayCommand]
    private void PickAdvisor(AdvisorOption? option)
    {
        if (option is not null) SelectedAdvisor = option.Value;
    }

    private void InitializeAdvisor(IChatService chatService)
    {
        chatService.AdvisorChanged += OnChatServiceAdvisorChanged;
        AdvisorStatus = chatService.Advisor;
        // The service already holds this value, so setting it sends nothing.
        SelectedAdvisor = chatService.AdvisorRequested;
        RebuildAdvisorOptions();
    }

    private void OnChatServiceAdvisorChanged(AdvisorStatus status) => Dispatch(() => AdvisorStatus = status);

    /// <summary>
    /// Builds the buttons from the CLI's command list for this folder. Called
    /// with the slash command menu, which reads the same list.
    /// </summary>
    private void RebuildAdvisorOptions()
    {
        var choices = ClaudeAdvisor.Choices(ClaudeCommandCatalog.Reported(WorkingDirectory)) ?? Array.Empty<string>();
        var models = ClaudeModelCatalog.Reported;

        var values = new List<string?> { null, ClaudeAdvisor.Off };
        values.AddRange(choices);
        // A pick the CLI no longer lists stays visible, so it can be changed.
        if (SelectedAdvisor is { } picked && !values.Any(v => string.Equals(v, picked, StringComparison.OrdinalIgnoreCase)))
            values.Add(picked);

        var options = values.Select(v => new AdvisorOption(v, NameOf(v, models))).ToList();
        if (!options.Select(o => (o.Value, o.ShortName)).SequenceEqual(_advisorOptions.Select(o => (o.Value, o.ShortName))))
        {
            _advisorOptions = options;
            OnPropertyChanged(nameof(AdvisorOptions));
        }
        RefreshAdvisorPicker();
    }

    private static string NameOf(string? value, IReadOnlyList<ClaudeModelInfo>? models) =>
        value is null ? AdvisorOption.DefaultLabel
        : string.Equals(value, ClaudeAdvisor.Off, StringComparison.OrdinalIgnoreCase) ? AdvisorOption.OffLabel
        : ClaudeAdvisor.DisplayName(value, models);

    private void RefreshAdvisorPicker()
    {
        foreach (var option in _advisorOptions)
            option.IsSelected = string.Equals(option.Value, SelectedAdvisor, StringComparison.OrdinalIgnoreCase);

        OnPropertyChanged(nameof(ShowAdvisor));
        OnPropertyChanged(nameof(AdvisorName));
        OnPropertyChanged(nameof(IsAdvisorOn));
        OnPropertyChanged(nameof(AdvisorHint));
        OnPropertyChanged(nameof(ModelPickerTooltip));
    }

    /// <summary>
    /// "/advisor opus" or "/advisor off" typed in full. Sent to the CLI, it
    /// would change the advisor in the user's settings file for every
    /// session; here it changes this chat only, as the panel does. False for
    /// a model the CLI does not offer: the message then goes to the CLI, which
    /// answers it.
    /// </summary>
    private bool TrySetAdvisorFromCommand(string arg)
    {
        if (string.Equals(arg, "default", StringComparison.OrdinalIgnoreCase))
        {
            SelectedAdvisor = null;
            return true;
        }

        var option = _advisorOptions.FirstOrDefault(o =>
            o.Value is not null && string.Equals(o.Value, arg, StringComparison.OrdinalIgnoreCase));
        if (option is null) return false;
        SelectedAdvisor = option.Value;
        return true;
    }
}

/// <summary>One button of the advisor row in the model panel.</summary>
public partial class AdvisorOption : ObservableObject
{
    public const string DefaultLabel = "Default";
    public const string OffLabel = "Off";

    public AdvisorOption(string? value, string shortName)
    {
        Value = value;
        ShortName = shortName;
    }

    /// <summary>Null for Default, "off", or the model alias sent to the CLI.</summary>
    public string? Value { get; }

    public string ShortName { get; }

    [ObservableProperty]
    private bool _isSelected;

    public override string ToString() => ShortName;
}
