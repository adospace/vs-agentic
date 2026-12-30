using System;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Wpf;

namespace VsAgentic.UI.Controls;

/// <summary>
/// The WebView2 control with WS_CLIPSIBLINGS on its host window, so that a
/// sibling window above it in the z-order stays visible.
/// </summary>
/// <remarks>
/// The control's host is a child "static" window created without
/// WS_CLIPSIBLINGS. Visual Studio shows an auto-hide tool window that slides
/// out over the chat (Solution Explorer, VsAgentic Sessions) in a sibling child
/// window and puts that window on top of the z-order. Without the style the
/// chat still paints over the overlap whenever the page redraws, for example
/// while a turn streams, so the slid-out window appears behind the chat.
/// </remarks>
public class ClippedWebView2 : WebView2
{
    private const int GWL_STYLE = -16;
    private const int WS_CLIPSIBLINGS = 0x04000000;

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        var handle = base.BuildWindowCore(hwndParent);
        var style = GetWindowLong(handle.Handle, GWL_STYLE);
        if (style != 0 && (style & WS_CLIPSIBLINGS) == 0)
        {
            SetWindowLong(handle.Handle, GWL_STYLE, style | WS_CLIPSIBLINGS);
        }

        return handle;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
