using System;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.Abstractions;

namespace VsAgentic.UI.ViewModels;

/// <summary>
/// Remote control: this chat continued from the Claude app on a phone or
/// from claude.ai. The switch, the session's address and its QR code are in
/// a panel under the input; messages sent from there show in the transcript
/// marked "Remote".
///
/// Offered only when the user allowed it in Options, because whoever is
/// signed in to the Claude account can then send messages that run in this
/// Visual Studio with the chat's permissions.
/// </summary>
public partial class ChatSessionViewModel
{
    /// <summary>Title of a message typed in this chat.</summary>
    public const string UserMessageTitle = "You";

    /// <summary>Title of a message sent from another device through remote control.</summary>
    public const string RemoteMessageTitle = "Remote";

    private IRemoteControl? _remote;

    private void InitializeRemoteControl(IChatService chatService, bool allowed)
    {
        _remote = chatService as IRemoteControl;
        RemoteControlAllowed = allowed;
        if (_remote is null) return;

        _remote.RemoteControlChanged += OnRemoteControlChanged;
        _remote.RemoteMessageReceived += OnRemoteMessageReceived;
        RemoteControlStatus = _remote.RemoteControl;
    }

    private void DetachRemoteControl()
    {
        if (_remote is null) return;
        _remote.RemoteControlChanged -= OnRemoteControlChanged;
        _remote.RemoteMessageReceived -= OnRemoteMessageReceived;
    }

    private void OnRemoteControlChanged(RemoteControlStatus status) => Dispatch(() => RemoteControlStatus = status);

    private void OnRemoteMessageReceived(string text) => Dispatch(() =>
    {
        _ = ShowUserMessageAsync(text, sentImages: null, RemoteMessageTitle);
    });

    /// <summary>
    /// The Options setting. Turning it off also ends remote control in this
    /// chat; the package sets it on every open chat when Options change.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRemoteControl))]
    private bool _remoteControlAllowed;

    partial void OnRemoteControlAllowedChanged(bool value)
    {
        if (!value && IsRemoteControlOn) IsRemoteControlOn = false;
    }

    /// <summary>What the service last reported.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoteControlStateText))]
    [NotifyPropertyChangedFor(nameof(RemoteControlUrl))]
    [NotifyPropertyChangedFor(nameof(HasRemoteControlUrl))]
    [NotifyPropertyChangedFor(nameof(IsRemoteControlConnected))]
    [NotifyPropertyChangedFor(nameof(RemoteControlError))]
    [NotifyPropertyChangedFor(nameof(HasRemoteControlError))]
    [NotifyPropertyChangedFor(nameof(RemoteControlButtonLabel))]
    private RemoteControlStatus _remoteControlStatus = RemoteControlStatus.Off;

    partial void OnRemoteControlStatusChanged(RemoteControlStatus value)
    {
        // A failure turns the switch off; the error stays in the panel.
        _syncingRemoteSwitch = true;
        try { IsRemoteControlOn = value.Requested; }
        finally { _syncingRemoteSwitch = false; }
    }

    private bool _syncingRemoteSwitch;

    /// <summary>The switch in the panel.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRemoteControl))]
    [NotifyPropertyChangedFor(nameof(RemoteControlButtonLabel))]
    private bool _isRemoteControlOn;

    partial void OnIsRemoteControlOnChanged(bool value)
    {
        if (_syncingRemoteSwitch || _remote is null) return;
        if (value && !RemoteControlAllowed)
        {
            IsRemoteControlOn = false;
            return;
        }

        // The chat's title names the session on the phone. Before the chat
        // has one, the CLI picks the name.
        var name = string.IsNullOrWhiteSpace(SessionTitle) || SessionTitle == "New Session" ? null : SessionTitle;
        try { _remote.SetRemoteControl(value, name); }
        catch (Exception ex) { _logger.LogError(ex, "[VM] Could not change remote control"); }
    }

    /// <summary>
    /// The button under the input: when allowed, and while on, so it can be
    /// turned off after Options no longer allow it.
    /// </summary>
    public bool ShowRemoteControl => _remote is not null && (RemoteControlAllowed || IsRemoteControlOn);

    public bool IsRemoteControlConnected => RemoteControlStatus.State == RemoteControlState.Connected;

    public string RemoteControlButtonLabel => RemoteControlStatus.State switch
    {
        RemoteControlState.Connected => "Remote ●",
        RemoteControlState.Ready => "Remote ○",
        RemoteControlState.Starting or RemoteControlState.Paused => "Remote …",
        _ => "Remote",
    };

    public string RemoteControlStateText => RemoteControlStatus.State switch
    {
        RemoteControlState.Off => "Off. Turn it on to continue this chat from the Claude app or claude.ai.",
        RemoteControlState.Starting => "Opening the remote session…",
        // Scanning the code opens the Claude app, but not the session
        // (measured 1. 12. 2026): the session is listed under Code.
        RemoteControlState.Ready =>
            "Open. In the Claude app, open Code and pick this session.",
        RemoteControlState.Connected =>
            "Connected. In the Claude app, open Code and pick this session. Messages sent from there run in this chat.",
        RemoteControlState.Paused => "Claude Code stopped. The session opens again with the next message.",
        RemoteControlState.Failed => "Could not open the remote session.",
        _ => "",
    };

    public string? RemoteControlUrl => RemoteControlStatus.Requested ? RemoteControlStatus.SessionUrl : null;

    public bool HasRemoteControlUrl => !string.IsNullOrEmpty(RemoteControlUrl);

    public string? RemoteControlError => RemoteControlStatus.Error;

    public bool HasRemoteControlError => !string.IsNullOrEmpty(RemoteControlStatus.Error);

    [RelayCommand]
    private void CopyRemoteControlUrl()
    {
        if (RemoteControlUrl is not { Length: > 0 } url) return;
        try { Clipboard.SetText(url); }
        catch (Exception ex) { _logger.LogWarning(ex, "[VM] Could not copy the remote session address"); }
    }

    [RelayCommand]
    private void OpenRemoteControlUrl()
    {
        if (RemoteControlUrl is not { Length: > 0 } url) return;
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { _logger.LogWarning(ex, "[VM] Could not open the remote session address"); }
    }
}
