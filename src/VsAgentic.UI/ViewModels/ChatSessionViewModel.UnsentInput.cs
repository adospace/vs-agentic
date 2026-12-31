using System.Collections.Generic;
using System.Linq;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Configuration;
using VsAgentic.Services.Models;

namespace VsAgentic.UI.ViewModels;

/// <summary>
/// What the user set up in a chat before the first message: the text in the
/// input box, the attachments and the permission mode.
/// </summary>
public sealed class UnsentInput
{
    internal UnsentInput(
        string text, IReadOnlyList<IChatAttachment> attachments, CliPermissionMode permissionMode, bool denyPermissionPrompts)
    {
        Text = text;
        Attachments = attachments;
        PermissionMode = permissionMode;
        DenyPermissionPrompts = denyPermissionPrompts;
    }

    internal string Text { get; }
    internal IReadOnlyList<IChatAttachment> Attachments { get; }
    internal CliPermissionMode PermissionMode { get; }
    internal bool DenyPermissionPrompts { get; }
}

public partial class ChatSessionViewModel
{
    /// <summary>
    /// The unsent input of a chat in which nothing was sent yet; null when the
    /// chat has a message or works.
    /// </summary>
    public UnsentInput? GetUnsentInputOfNewChat()
    {
        if (IsBusy || QueuedMessages.Count > 0 || Items.Any(i => i.Type == ChatItemType.User)) return null;

        return new UnsentInput(
            InputText,
            PendingAttachments.ToList(),
            SelectedPermissionMode?.Mode ?? CliPermissionMode.CliSetting,
            DenyPermissionPrompts);
    }

    /// <summary>Puts the input of another chat into this one, which has just been opened.</summary>
    public void SetUnsentInput(UnsentInput input)
    {
        if (string.IsNullOrEmpty(InputText)) InputText = input.Text;
        foreach (var attachment in input.Attachments) Attach(attachment);

        if (PermissionModeOptions.FirstOrDefault(o => o.Mode == input.PermissionMode) is { } mode)
            SelectedPermissionMode = mode;
        DenyPermissionPrompts = input.DenyPermissionPrompts;
    }
}