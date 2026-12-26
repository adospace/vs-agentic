using System;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace VsAgentic.UI.ViewModels;

/// <summary>
/// The order of the events a chat service posts to the UI thread and the code
/// that awaits the end of its turn.
/// </summary>
internal static class DispatcherOrder
{
    /// <summary>
    /// Completes once everything posted to the dispatcher before the call has
    /// run. An await started by a key press or a click resumes at Send
    /// priority, because WPF runs input at that priority. It therefore passes
    /// events that <see cref="Dispatcher.BeginInvoke(Delegate, object[])"/>
    /// posted earlier at Normal.
    /// </summary>
    public static async Task PostedEventsAsync(Dispatcher dispatcher)
    {
        try
        {
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Normal);
        }
        catch (OperationCanceledException)
        {
            // The dispatcher is shutting down; the events will not run.
        }
    }
}
