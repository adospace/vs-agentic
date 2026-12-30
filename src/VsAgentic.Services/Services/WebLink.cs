using System;

namespace VsAgentic.Services.Services;

/// <summary>
/// Decides which links from the chat may go to the user's default browser.
/// The chat shows text Claude wrote, and Claude can be steered by what it
/// reads, so a link is handed to the shell only when the shell would open a
/// web page or a new mail with it, never a file or a program.
/// </summary>
public static class WebLink
{
    /// <summary>
    /// The absolute http, https or mailto address in <paramref name="url"/>,
    /// or null for anything else (file:, a relative path, javascript:, a
    /// custom protocol handler).
    /// </summary>
    public static Uri? ToOpenableUri(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url!.Trim(), UriKind.Absolute, out var uri)) return null;
        return uri.Scheme == Uri.UriSchemeHttp
            || uri.Scheme == Uri.UriSchemeHttps
            || uri.Scheme == Uri.UriSchemeMailto
            ? uri
            : null;
    }
}
